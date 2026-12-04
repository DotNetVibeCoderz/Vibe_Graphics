using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blitz.Net.Networking;

/// <summary>Configuration of a <see cref="RollbackSession{TInput}"/>. All peers must use the same values.</summary>
public sealed class RollbackOptions
{
    /// <summary>Total players (2–4). Each peer owns exactly one player.</summary>
    public int PlayerCount { get; init; } = 2;

    /// <summary>The player index controlled by this peer.</summary>
    public int LocalPlayer { get; init; }

    /// <summary>
    /// Frames between pressing a button and it taking effect. A little delay (1–3 frames) hides most latency without
    /// rollbacks; the rest is covered by prediction.
    /// </summary>
    public int InputDelay { get; init; } = 2;

    /// <summary>
    /// How many frames the simulation may run ahead of the last confirmed remote input. Beyond this the session stalls
    /// instead of predicting further, bounding rollback cost.
    /// </summary>
    public int MaxPredictionFrames { get; init; } = 8;

    /// <summary>Cap on redundant (unacknowledged) inputs re-sent in every packet.</summary>
    public int MaxInputsPerPacket { get; init; } = 32;

    /// <summary>Exchange a state checksum every N frames to detect desyncs (0 disables).</summary>
    public int ChecksumInterval { get; init; } = 30;

    /// <summary>Ticks without hearing from a peer before <see cref="RollbackSession{TInput}.PeerTimedOut"/> fires (0 disables).</summary>
    public int PeerTimeoutTicks { get; init; } = 300;
}

/// <summary>
/// GGPO-style peer-to-peer rollback session. Every peer simulates every frame immediately, predicting missing remote
/// inputs (repeat the last known input); when the real input arrives and differs, the session restores the saved state
/// of the first wrong frame and resimulates up to the present in the same tick.
/// </summary>
/// <remarks>
/// <para>Each packet carries all of the local inputs the peer has not acknowledged yet (up to
/// <see cref="RollbackOptions.MaxInputsPerPacket"/>), so a lost packet is repaired by the next one without any resend
/// timers. Packets also carry the sender's frame (for time sync) and periodically a confirmed-state checksum.</para>
/// <para>Usage per fixed update:</para>
/// <code>
/// var result = session.Tick(ReadLocalInput());
/// if (session.RecommendedWaitFrames > 0) { /* optionally skip a frame now and then to let the peer catch up */ }
/// </code>
/// </remarks>
public sealed class RollbackSession<TInput> where TInput : unmanaged
{
    private const int Ring = 128;
    private const int Mask = Ring - 1;
    private const int ChecksumSlots = 16;
    private const byte Magic = 0xB1;
    private const byte PacketInputs = 1;

    private readonly IRollbackGame<TInput> _game;
    private readonly ITransport _transport;
    private readonly RollbackOptions _o;
    private readonly int _players, _local, _inputSize;
    private readonly TInput[][] _inputs, _used;
    private readonly int[] _lastConfirmed;
    private readonly NetAddress[] _address;
    private readonly int[] _peerAcked, _remoteFrame, _remoteAdvantage, _lastHeard;
    private readonly bool[] _timedOut;
    private readonly StateBuffer[] _states;
    private readonly int[] _stateFrame;
    private readonly TInput[] _frameInputs;
    private readonly byte[] _sendBuffer, _receiveBuffer;
    private readonly int[] _csFrame = new int[ChecksumSlots];
    private readonly ulong[] _csLocal = new ulong[ChecksumSlots];
    private readonly bool[] _csFinal = new bool[ChecksumSlots];
    private readonly ulong[] _csRemote;
    private readonly bool[] _csHasRemote, _csCompared;
    private int _lastFinalChecksumFrame = -1;
    private int _frame;
    private int _firstIncorrect = int.MaxValue;
    private long _ticks;
    private float _advantage;
    private bool _validated;

    /// <summary>Creates a session. Register every remote player with <see cref="AddRemotePlayer"/> before ticking.</summary>
    public RollbackSession(IRollbackGame<TInput> game, ITransport transport, RollbackOptions? options = null)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _o = options ?? new RollbackOptions();
        _players = _o.PlayerCount;
        _local = _o.LocalPlayer;
        if (_players is < 2 or > 4) throw new ArgumentOutOfRangeException(nameof(options), "PlayerCount must be 2..4.");
        if ((uint)_local >= (uint)_players) throw new ArgumentOutOfRangeException(nameof(options), "LocalPlayer out of range.");
        if (_o.InputDelay < 0 || _o.MaxPredictionFrames < 1 || _o.MaxPredictionFrames * 2 + _o.InputDelay + 8 > Ring)
            throw new ArgumentOutOfRangeException(nameof(options), "InputDelay/MaxPredictionFrames out of range.");
        _inputSize = Unsafe.SizeOf<TInput>();

        _inputs = new TInput[_players][];
        _used = new TInput[_players][];
        for (int p = 0; p < _players; p++) { _inputs[p] = new TInput[Ring]; _used[p] = new TInput[Ring]; }
        _lastConfirmed = new int[_players];
        Array.Fill(_lastConfirmed, -1);
        _lastConfirmed[_local] = _o.InputDelay - 1; // the first InputDelay local frames are neutral input
        _address = new NetAddress[_players];
        _peerAcked = new int[_players];
        Array.Fill(_peerAcked, -1);
        _remoteFrame = new int[_players];
        _remoteAdvantage = new int[_players];
        _lastHeard = new int[_players];
        _timedOut = new bool[_players];
        _states = new StateBuffer[_o.MaxPredictionFrames + 2];
        for (int i = 0; i < _states.Length; i++) _states[i] = new StateBuffer();
        _stateFrame = new int[_states.Length];
        Array.Fill(_stateFrame, -1);
        _frameInputs = new TInput[_players];
        _sendBuffer = new byte[transport.MaxPacketSize];
        _receiveBuffer = new byte[Math.Max(2048, transport.MaxPacketSize)];
        Array.Fill(_csFrame, -1);
        _csRemote = new ulong[ChecksumSlots * _players];
        _csHasRemote = new bool[ChecksumSlots * _players];
        _csCompared = new bool[ChecksumSlots * _players];
    }

    /// <summary>Raised after a rollback and resimulation.</summary>
    public event Action<RollbackInfo>? RolledBack;

    /// <summary>Raised when a peer's checksum for a confirmed frame differs from ours.</summary>
    public event Action<DesyncInfo>? DesyncDetected;

    /// <summary>Raised once when a peer has been silent for <see cref="RollbackOptions.PeerTimeoutTicks"/> ticks.</summary>
    public event Action<int>? PeerTimedOut;

    /// <summary>Options in use.</summary>
    public RollbackOptions Options => _o;

    /// <summary>The next frame to simulate (= frames simulated so far).</summary>
    public int CurrentFrame => _frame;

    /// <summary>Last frame for which every player's input is known (the simulation is final up to here).</summary>
    public int ConfirmedFrame
    {
        get
        {
            int min = int.MaxValue;
            for (int p = 0; p < _players; p++) min = Math.Min(min, _lastConfirmed[p]);
            return min;
        }
    }

    /// <summary>Number of rollbacks performed.</summary>
    public int RollbackCount { get; private set; }

    /// <summary>Total frames resimulated by rollbacks.</summary>
    public long ResimulatedFrames { get; private set; }

    /// <summary>Longest rollback so far, in frames.</summary>
    public int MaxRollbackLength { get; private set; }

    /// <summary>Ticks that stalled because the prediction window was full.</summary>
    public int StallCount { get; private set; }

    /// <summary>Desyncs detected.</summary>
    public int DesyncCount { get; private set; }

    /// <summary>Packets sent / received.</summary>
    public long PacketsSent { get; private set; }
    /// <summary>Packets received from known peers.</summary>
    public long PacketsReceived { get; private set; }

    /// <summary>
    /// Smoothed time-sync estimate: how many frames this peer runs ahead of the others, halved (GGPO convention).
    /// Positive means we are ahead and should occasionally wait.
    /// </summary>
    public float FrameAdvantage => _advantage;

    /// <summary>Frames this peer should idle (not tick) to let slower peers catch up. 0 when in sync.</summary>
    public int RecommendedWaitFrames => _advantage >= 1f ? (int)MathF.Min(_advantage, _o.MaxPredictionFrames / 2) : 0;

    /// <summary>Registers the network address of a remote player.</summary>
    public void AddRemotePlayer(int player, NetAddress address)
    {
        if ((uint)player >= (uint)_players || player == _local) throw new ArgumentOutOfRangeException(nameof(player));
        _address[player] = address;
    }

    /// <summary>Last confirmed input frame of one player.</summary>
    public int GetConfirmedFrame(int player) => _lastConfirmed[player];

    /// <summary>True until a peer times out.</summary>
    public bool IsPeerResponsive(int player) => !_timedOut[player];

    /// <summary>
    /// Runs one fixed frame: receives packets, rolls back if needed, then (unless stalled) records the local input
    /// (applied <see cref="RollbackOptions.InputDelay"/> frames later), sends inputs and simulates one frame.
    /// </summary>
    public RollbackTickResult Tick(in TInput localInput)
    {
        Validate();
        _ticks++;
        Poll();
        CheckTimeouts();

        int minRemote = int.MaxValue;
        for (int p = 0; p < _players; p++) if (p != _local) minRemote = Math.Min(minRemote, _lastConfirmed[p]);
        if (_frame - minRemote > _o.MaxPredictionFrames)
        {
            StallCount++;
            SendInputs();
            return RollbackTickResult.Stalled;
        }

        int target = _frame + _o.InputDelay;
        _inputs[_local][target & Mask] = localInput;
        _lastConfirmed[_local] = target;
        SendInputs();

        Simulate(_frame);
        _frame++;
        FinalizeChecksums();
        return RollbackTickResult.Advanced;
    }

    /// <summary>
    /// Receives packets and applies any needed rollback without advancing. Call while idle (e.g. when waiting for time
    /// sync or after the match ends) so confirmations keep flowing.
    /// </summary>
    public void Poll()
    {
        while (_transport.TryReceive(_receiveBuffer, out int len, out var from))
            HandlePacket(_receiveBuffer.AsSpan(0, len), from);
        if (_firstIncorrect < _frame) Rollback();
        _firstIncorrect = int.MaxValue;
        FinalizeChecksums();
    }

    /// <summary>Sends a packet to every peer without simulating (keeps acks flowing while idle).</summary>
    public void SendKeepAlive() => SendInputs();

    private void Validate()
    {
        if (_validated) return;
        for (int p = 0; p < _players; p++)
            if (p != _local && !_address[p].IsValid) throw new InvalidOperationException($"Remote player {p} has no address; call AddRemotePlayer.");
        _validated = true;
    }

    private void CheckTimeouts()
    {
        if (_o.PeerTimeoutTicks <= 0) return;
        for (int p = 0; p < _players; p++)
        {
            if (p == _local || _timedOut[p]) continue;
            if (_ticks - _lastHeard[p] > _o.PeerTimeoutTicks)
            {
                _timedOut[p] = true;
                PeerTimedOut?.Invoke(p);
            }
        }
    }

    private void Simulate(int frame)
    {
        int slot = frame % _states.Length;
        var state = _states[slot];
        state.Clear();
        _game.SaveState(state);
        _stateFrame[slot] = frame;
        RecordChecksum(frame);

        for (int p = 0; p < _players; p++)
        {
            TInput input;
            int confirmed = _lastConfirmed[p];
            if (frame <= confirmed) input = _inputs[p][frame & Mask];
            else input = confirmed >= 0 ? _inputs[p][confirmed & Mask] : default; // predict: repeat last input
            _used[p][frame & Mask] = input;
            _frameInputs[p] = input;
        }
        _game.AdvanceFrame(_frameInputs);
    }

    private void Rollback()
    {
        int from = _firstIncorrect;
        int slot = from % _states.Length;
        if (_stateFrame[slot] != from) throw new InvalidOperationException($"Rollback state for frame {from} is missing (prediction window exceeded).");
        var state = _states[slot];
        state.Rewind();
        _game.LoadState(state);
        int to = _frame;
        for (int f = from; f < to; f++) Simulate(f);
        int count = to - from;
        RollbackCount++;
        ResimulatedFrames += count;
        MaxRollbackLength = Math.Max(MaxRollbackLength, count);
        RolledBack?.Invoke(new RollbackInfo(from, to));
    }

    // ---------------- checksums ----------------

    private void RecordChecksum(int frame)
    {
        int interval = _o.ChecksumInterval;
        if (interval <= 0 || frame <= 0 || frame % interval != 0) return;
        int slot = (frame / interval) % ChecksumSlots;
        if (_csFrame[slot] != frame) ResetChecksumSlot(slot, frame);
        _csLocal[slot] = _game.Checksum();
    }

    private void ResetChecksumSlot(int slot, int frame)
    {
        _csFrame[slot] = frame;
        _csFinal[slot] = false;
        for (int p = 0; p < _players; p++)
        {
            _csHasRemote[slot * _players + p] = false;
            _csCompared[slot * _players + p] = false;
        }
    }

    private void FinalizeChecksums()
    {
        if (_o.ChecksumInterval <= 0) return;
        int confirmed = ConfirmedFrame;
        for (int s = 0; s < ChecksumSlots; s++)
        {
            int f = _csFrame[s];
            // The state saved before frame f is final once every input of frames < f is confirmed.
            if (f < 0 || _csFinal[s] || f - 1 > confirmed || f >= _frame) continue;
            _csFinal[s] = true;
            if (f > _lastFinalChecksumFrame) _lastFinalChecksumFrame = f;
            CompareChecksums(s);
        }
    }

    private void CompareChecksums(int slot)
    {
        if (!_csFinal[slot]) return;
        for (int p = 0; p < _players; p++)
        {
            int i = slot * _players + p;
            if (p == _local || !_csHasRemote[i] || _csCompared[i]) continue;
            _csCompared[i] = true;
            if (_csRemote[i] != _csLocal[slot])
            {
                DesyncCount++;
                DesyncDetected?.Invoke(new DesyncInfo(_csFrame[slot], p, _csLocal[slot], _csRemote[i]));
            }
        }
    }

    private void OnRemoteChecksum(int player, int frame, ulong value)
    {
        int interval = _o.ChecksumInterval;
        if (interval <= 0 || frame <= 0 || frame % interval != 0) return;
        int slot = (frame / interval) % ChecksumSlots;
        if (_csFrame[slot] != frame)
        {
            if (_csFrame[slot] > frame) return; // too old, slot reused
            ResetChecksumSlot(slot, frame);
        }
        int i = slot * _players + player;
        if (_csHasRemote[i]) return;
        _csHasRemote[i] = true;
        _csRemote[i] = value;
        CompareChecksums(slot);
    }

    // ---------------- networking ----------------

    private void SendInputs()
    {
        int maxBySize = (_sendBuffer.Length - 48) / Math.Max(1, _inputSize);
        int maxInputs = Math.Min(_o.MaxInputsPerPacket, maxBySize);
        int localConfirmed = _lastConfirmed[_local];
        for (int p = 0; p < _players; p++)
        {
            if (p == _local) continue;
            var w = new BitWriter(_sendBuffer);
            w.WriteByte(Magic);
            w.WriteByte(PacketInputs);
            w.WriteByte((byte)_local);
            w.WriteVarInt(_lastConfirmed[p]);          // ack: their inputs we have
            w.WriteVarInt(_frame);                      // for time sync
            w.WriteVarInt(_frame - _remoteFrame[p]);    // our advantage over them
            int start = Math.Max(_peerAcked[p] + 1, localConfirmed - Ring / 2 + 1);
            int count = Math.Clamp(localConfirmed - start + 1, 0, maxInputs);
            w.WriteVarInt(start);
            w.WriteVarUInt((ulong)count);
            w.Align();
            for (int i = 0; i < count; i++)
            {
                ref TInput input = ref _inputs[_local][(start + i) & Mask];
                w.WriteBytes(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref input, 1)));
            }
            bool hasChecksum = _lastFinalChecksumFrame > 0;
            w.WriteBool(hasChecksum);
            if (hasChecksum)
            {
                int slot = (_lastFinalChecksumFrame / _o.ChecksumInterval) % ChecksumSlots;
                w.WriteVarInt(_lastFinalChecksumFrame);
                w.WriteUInt64(_csLocal[slot]);
            }
            _transport.Send(_address[p], _sendBuffer.AsSpan(0, w.BytesWritten));
            PacketsSent++;
        }
    }

    private void HandlePacket(ReadOnlySpan<byte> data, NetAddress from)
    {
        var r = new BitReader(data);
        if (r.ReadByte() != Magic || r.ReadByte() != PacketInputs) return;
        int player = r.ReadByte();
        if ((uint)player >= (uint)_players || player == _local || _address[player] != from) return;
        int ack = (int)r.ReadVarInt();
        int remoteFrame = (int)r.ReadVarInt();
        int remoteAdv = (int)r.ReadVarInt();
        int start = (int)r.ReadVarInt();
        int count = (int)r.ReadVarUInt();
        r.Align();
        if (r.Overflowed || count < 0 || count > 1024 || count * _inputSize > r.BitsRemaining / 8) return;

        PacketsReceived++;
        _lastHeard[player] = (int)_ticks;
        if (_timedOut[player]) _timedOut[player] = false;
        if (ack > _peerAcked[player]) _peerAcked[player] = ack;
        if (remoteFrame > _remoteFrame[player]) _remoteFrame[player] = remoteFrame;
        _remoteAdvantage[player] = remoteAdv;
        UpdateTimeSync();

        Span<byte> tmp = stackalloc byte[_inputSize];
        for (int i = 0; i < count; i++)
        {
            r.ReadBytes(tmp);
            int f = start + i;
            int expected = _lastConfirmed[player] + 1;
            if (f < expected) continue;           // duplicate (redundant copy)
            if (f > expected) break;              // gap: wait for the missing ones
            if (f - _frame >= Ring - _o.MaxPredictionFrames - 2) break; // would overwrite data we still need
            TInput input = MemoryMarshal.Read<TInput>(tmp);
            _inputs[player][f & Mask] = input;
            _lastConfirmed[player] = f;
            if (f < _frame && f < _firstIncorrect)
            {
                // Already simulated with a prediction: was it right?
                ref TInput used = ref _used[player][f & Mask];
                if (!MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref used, 1))
                        .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref input, 1))))
                    _firstIncorrect = f;
            }
        }

        if (r.ReadBool())
        {
            int csFrame = (int)r.ReadVarInt();
            ulong cs = r.ReadUInt64();
            if (!r.Overflowed) OnRemoteChecksum(player, csFrame, cs);
        }
    }

    private void UpdateTimeSync()
    {
        float sum = 0;
        int n = 0;
        for (int p = 0; p < _players; p++)
        {
            if (p == _local) continue;
            int localAdv = _frame - _remoteFrame[p];
            sum += (localAdv - _remoteAdvantage[p]) / 2f;
            n++;
        }
        if (n > 0) _advantage += (sum / n - _advantage) * 0.1f;
    }
}
