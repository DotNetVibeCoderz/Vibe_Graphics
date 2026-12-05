using System.Numerics;
using System.Runtime.CompilerServices;

namespace Blitz.Net.Audio;

/// <summary>
/// Software mixer with a pull API. The host's audio callback (an OpenAL streaming thread, a WebAudio worklet via JS
/// interop, a test) calls <see cref="Render"/> to obtain interleaved stereo float samples at <see cref="SampleRate"/>.
/// </summary>
/// <remarks>
/// <para><b>Threading.</b> Game-thread calls (<see cref="Play(AudioClip, in PlayOptions)"/>, <see cref="VoiceHandle"/>
/// methods, bus volume) never touch voice state directly; they append small structs to a command queue protected by a
/// lock that is held only for a struct copy. <see cref="Render"/> swaps the queue out under the same lock (a pointer
/// swap) and applies the commands at the start of the block, so the audio thread is never blocked for more than a few
/// instructions and voices are only ever mutated by one thread.</para>
/// <para><b>Allocation.</b> Voices, bus buffers and the command arrays are preallocated; <see cref="Render"/> does not
/// allocate (verified by tests). The command queue only grows on the game thread if more than its capacity is queued
/// between two renders.</para>
/// </remarks>
public sealed class AudioMixer
{
    /// <summary>Largest block processed in one pass; longer Render requests are split into blocks of this size.</summary>
    public const int MaxBlockFrames = 512;

    private readonly Voice[] _voices;
    private volatile AudioBus[] _buses;
    private readonly object _busLock = new();
    private readonly object _cmdLock = new();
    private VoiceCommand[] _pending = new VoiceCommand[256];
    private VoiceCommand[] _processing = new VoiceCommand[256];
    private int _pendingCount;
    private long _nextId;
    private long _appliedId;
    private long _framesRendered;
    private int _activeVoices;
    private long _musicId;
    private readonly float _meterDecayPerBlock;
    private readonly float[] _sourceScratch = new float[MaxBlockFrames * 2];

    /// <summary>Creates a mixer.</summary>
    /// <param name="sampleRate">Output rate in Hz (48000 matches most hardware and WebAudio).</param>
    /// <param name="maxVoices">Simultaneous voices; beyond this, lower-priority/oldest voices are stolen.</param>
    /// <param name="masterLimiter">Adds a <see cref="Limiter"/> to the master bus so summed voices never clip.</param>
    public AudioMixer(int sampleRate = 48000, int maxVoices = 64, bool masterLimiter = true)
    {
        if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (maxVoices < 1) throw new ArgumentOutOfRangeException(nameof(maxVoices));
        SampleRate = sampleRate;
        _voices = new Voice[maxVoices];
        for (int i = 0; i < maxVoices; i++) _voices[i] = new Voice();
        Master = new AudioBus("Master", 0, sampleRate, MaxBlockFrames);
        _buses = [Master];
        Music = CreateBus("Music");
        Sfx = CreateBus("SFX");
        Ui = CreateBus("UI");
        if (masterLimiter) Master.AddEffect(new Limiter(sampleRate: sampleRate));
        // Peak meters fall ~20 dB per 300 ms, the usual PPM-ish ballistics.
        _meterDecayPerBlock = MathF.Pow(0.1f, MaxBlockFrames / (0.3f * sampleRate));
        Scope = new AudioScope(4096);
    }

    /// <summary>Output sample rate in Hz.</summary>
    public int SampleRate { get; }

    /// <summary>Maximum number of simultaneous voices.</summary>
    public int MaxVoices => _voices.Length;

    /// <summary>The master bus (every bus sums into it).</summary>
    public AudioBus Master { get; }

    /// <summary>Default music bus.</summary>
    public AudioBus Music { get; }

    /// <summary>Default sound-effect bus (the default target of Play).</summary>
    public AudioBus Sfx { get; }

    /// <summary>Default UI bus.</summary>
    public AudioBus Ui { get; }

    /// <summary>All buses, master first.</summary>
    public IReadOnlyList<AudioBus> Buses => _buses;

    /// <summary>The listener used by spatial voices.</summary>
    public AudioListener Listener { get; } = new();

    /// <summary>Ring buffer of the most recent master output (mono) for oscilloscope/spectrum displays.</summary>
    public AudioScope Scope { get; }

    /// <summary>When true Render outputs silence and voices do not advance.</summary>
    public bool Paused { get; set; }

    /// <summary>Total frames rendered so far (audio clock).</summary>
    public long FramesRendered => Interlocked.Read(ref _framesRendered);

    /// <summary>Audio clock in seconds.</summary>
    public double Time => (double)FramesRendered / SampleRate;

    /// <summary>Voices currently audible (as of the last render).</summary>
    public int ActiveVoiceCount => Volatile.Read(ref _activeVoices);

    /// <summary>Creates (or returns the existing) named bus.</summary>
    public AudioBus CreateBus(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_busLock)
        {
            var existing = GetBus(name);
            if (existing is not null) return existing;
            var current = _buses;
            var bus = new AudioBus(name, current.Length, SampleRate, MaxBlockFrames);
            var next = new AudioBus[current.Length + 1];
            current.CopyTo(next, 0);
            next[^1] = bus;
            _buses = next;
            return bus;
        }
    }

    /// <summary>Finds a bus by name (case-insensitive).</summary>
    public AudioBus? GetBus(string name)
    {
        foreach (var b in _buses) if (string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) return b;
        return null;
    }

    /// <summary>Returns the clip resampled to the mixer rate (no-op when it already matches).</summary>
    public AudioClip Prepare(AudioClip clip) => clip.Resample(SampleRate);

    /// <summary>Plays a clip on the SFX bus.</summary>
    public VoiceHandle Play(AudioClip clip, float volume = 1f, float pan = 0f, float pitch = 1f, bool loop = false, AudioBus? bus = null)
    {
        var o = new PlayOptions(volume, pan, pitch, loop) { Bus = bus };
        return Play(clip, o);
    }

    /// <summary>Plays a clip with full options.</summary>
    public VoiceHandle Play(AudioClip clip, in PlayOptions options) => PlayCore(clip, options, false, default, default);

    /// <summary>
    /// Plays a positional clip. Volume falls with distance from <see cref="Listener"/> and the sound is panned by its
    /// horizontal offset. Update the emitter with <see cref="VoiceHandle.SetPosition"/>.
    /// </summary>
    public VoiceHandle PlaySpatial(AudioClip clip, Vector2 position, in PlayOptions options, SpatialSettings? spatial = null)
        => PlayCore(clip, options, true, position, spatial ?? SpatialSettings.Default);

    /// <summary>Plays a positional clip with default options.</summary>
    public VoiceHandle PlaySpatial(AudioClip clip, Vector2 position, float volume = 1f, bool loop = false, SpatialSettings? spatial = null)
    {
        var o = new PlayOptions(volume, 0, 1, loop);
        return PlaySpatial(clip, position, o, spatial);
    }

    /// <summary>
    /// Starts looping background music on the Music bus, cross-fading from the previous track started this way.
    /// </summary>
    public VoiceHandle PlayMusic(AudioClip clip, float crossfadeSeconds = 1f, float volume = 1f, bool loop = true)
    {
        long previous = Interlocked.Read(ref _musicId);
        if (previous != 0) Enqueue(VoiceCommandType.Stop, previous, crossfadeSeconds);
        var o = new PlayOptions(volume, 0, 1, loop) { Bus = Music, FadeIn = crossfadeSeconds, Priority = 1000 };
        var h = Play(clip, o);
        Interlocked.Exchange(ref _musicId, h.Id);
        return h;
    }

    /// <summary>
    /// Plays a streaming <see cref="IAudioVoiceSource"/> (e.g. a <c>StreamingClip</c> from Blitz.Net.Audio.Codecs).
    /// Volume, pan, fades, buses, priority and stop work as for clips; pitch and loop are ignored.
    /// </summary>
    public VoiceHandle PlaySource(IAudioVoiceSource source, in PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Channels is not (1 or 2)) throw new ArgumentException("Sources must be mono or stereo.", nameof(source));
        long id;
        lock (_cmdLock)
        {
            id = ++_nextId;
            ref var c = ref Reserve();
            c = default;
            c.Type = VoiceCommandType.Play;
            c.Id = id;
            c.Source = source;
            c.Bus = options.Bus ?? Sfx;
            c.Volume = options.Volume;
            c.Pan = options.Pan;
            c.Pitch = 1f;
            c.A = options.FadeIn;
            c.Priority = options.Priority;
        }
        return new VoiceHandle(this, id);
    }

    /// <summary>Starts a streaming source as music on the Music bus, cross-fading like <see cref="PlayMusic(AudioClip, float, float, bool)"/>.</summary>
    public VoiceHandle PlayMusic(IAudioVoiceSource source, float crossfadeSeconds = 1f, float volume = 1f)
    {
        long previous = Interlocked.Read(ref _musicId);
        if (previous != 0) Enqueue(VoiceCommandType.Stop, previous, crossfadeSeconds);
        var o = new PlayOptions(volume) { Bus = Music, FadeIn = crossfadeSeconds, Priority = 1000 };
        var h = PlaySource(source, o);
        Interlocked.Exchange(ref _musicId, h.Id);
        return h;
    }

    /// <summary>Fades out the current music track.</summary>
    public void StopMusic(float fadeOutSeconds = 1f)
    {
        long id = Interlocked.Exchange(ref _musicId, 0);
        if (id != 0) Enqueue(VoiceCommandType.Stop, id, fadeOutSeconds);
    }

    /// <summary>Stops every voice (optionally restricted to one bus).</summary>
    public void StopAll(float fadeOutSeconds = 0f, AudioBus? bus = null)
    {
        lock (_cmdLock)
        {
            ref var c = ref Reserve();
            c = default;
            c.Type = VoiceCommandType.StopAll;
            c.A = fadeOutSeconds;
            c.Bus = bus;
        }
    }

    /// <summary>True when the voice is queued or still audible.</summary>
    public bool IsPlaying(long id)
    {
        if (id == 0) return false;
        if (id > Volatile.Read(ref _appliedId)) return true; // queued, not yet started
        foreach (var v in _voices) if (Volatile.Read(ref v.Id) == id) return true;
        return false;
    }

    private VoiceHandle PlayCore(AudioClip clip, in PlayOptions o, bool spatial, Vector2 position, SpatialSettings settings)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (clip.FrameCount == 0) return default;
        long id;
        lock (_cmdLock)
        {
            id = ++_nextId;
            ref var c = ref Reserve();
            c = default;
            c.Type = VoiceCommandType.Play;
            c.Id = id;
            c.Clip = clip;
            c.Bus = o.Bus ?? Sfx;
            c.Volume = o.Volume;
            c.Pan = o.Pan;
            c.Pitch = o.Pitch <= 0 ? 1f : o.Pitch;
            c.Loop = o.Loop;
            c.A = o.FadeIn;
            c.B = o.StartTime;
            c.Priority = o.Priority;
            c.Spatial = spatial;
            c.Position = position;
            c.Settings = settings;
        }
        return new VoiceHandle(this, id);
    }

    internal void Enqueue(VoiceCommandType type, long id, float a, float b = 0f)
    {
        if (id == 0) return;
        lock (_cmdLock)
        {
            ref var c = ref Reserve();
            c = default;
            c.Type = type; c.Id = id; c.A = a; c.B = b;
        }
    }

    // Must be called under _cmdLock.
    private ref VoiceCommand Reserve()
    {
        if (_pendingCount == _pending.Length) Array.Resize(ref _pending, _pending.Length * 2);
        return ref _pending[_pendingCount++];
    }

    /// <summary>
    /// Renders interleaved stereo float samples. Call from the audio thread only (one caller at a time).
    /// Allocation free and lock free apart from the brief command-queue swap.
    /// </summary>
    public void Render(Span<float> interleavedStereo)
    {
        int count;
        VoiceCommand[] cmds;
        lock (_cmdLock)
        {
            cmds = _pending;
            count = _pendingCount;
            _pending = _processing;
            _processing = cmds;
            _pendingCount = 0;
        }
        for (int i = 0; i < count; i++)
        {
            Apply(ref cmds[i]);
            cmds[i].Clip = null; cmds[i].Bus = null; cmds[i].Source = null; // do not keep clips alive
        }

        int totalFrames = interleavedStereo.Length / 2;
        if ((interleavedStereo.Length & 1) != 0) interleavedStereo[^1] = 0;
        if (Paused)
        {
            interleavedStereo.Clear();
            return;
        }
        int offset = 0;
        while (offset < totalFrames)
        {
            int n = Math.Min(MaxBlockFrames, totalFrames - offset);
            RenderBlock(interleavedStereo.Slice(offset * 2, n * 2), n);
            offset += n;
        }
        Interlocked.Add(ref _framesRendered, totalFrames);
    }

    /// <summary>Renders <paramref name="seconds"/> of audio into a new clip (offline bounce, tests, WAV export).</summary>
    public AudioClip RenderOffline(double seconds)
    {
        var buffer = new float[(int)(seconds * SampleRate) * 2];
        Render(buffer);
        return new AudioClip(buffer, 2, SampleRate, "Mixdown");
    }

    private void Apply(ref VoiceCommand c)
    {
        switch (c.Type)
        {
            case VoiceCommandType.Play:
                StartVoice(ref c);
                Volatile.Write(ref _appliedId, c.Id);
                return;
            case VoiceCommandType.StopAll:
                foreach (var v in _voices)
                    if (v.Id != 0 && (c.Bus is null || v.Bus == c.Bus)) v.BeginStop(c.A, SampleRate);
                return;
        }
        var voice = Find(c.Id);
        if (voice is null) return;
        switch (c.Type)
        {
            case VoiceCommandType.Stop: voice.BeginStop(c.A, SampleRate); break;
            case VoiceCommandType.Volume: voice.Volume = MathF.Max(0, c.A); break;
            case VoiceCommandType.Pan: voice.Pan = Math.Clamp(c.A, -1f, 1f); break;
            case VoiceCommandType.Pitch: voice.Pitch = Math.Clamp(c.A, 0.01f, 16f); break;
            case VoiceCommandType.Pause: voice.Paused = c.A != 0; break;
            case VoiceCommandType.Loop: voice.Loop = c.A != 0; break;
            case VoiceCommandType.Position: voice.Position = new Vector2(c.A, c.B); break;
            case VoiceCommandType.FadeTo:
                voice.FadeTarget = MathF.Max(0, c.A);
                voice.FadeStep = c.B <= 0 ? float.MaxValue : (voice.FadeTarget - voice.Fade) / (c.B * SampleRate);
                if (c.B <= 0) voice.Fade = voice.FadeTarget;
                voice.StopWhenFaded = false;
                break;
        }
    }

    private Voice? Find(long id)
    {
        foreach (var v in _voices) if (v.Id == id) return v;
        return null;
    }

    private void StartVoice(ref VoiceCommand c)
    {
        Voice? slot = null;
        foreach (var v in _voices)
        {
            if (v.Id == 0) { slot = v; break; }
        }
        if (slot is null)
        {
            // Steal: lowest priority first, then the oldest voice (smallest id) — the one listeners notice least.
            foreach (var v in _voices)
            {
                if (slot is null || v.Priority < slot.Priority || (v.Priority == slot.Priority && v.Id < slot.Id)) slot = v;
            }
            if (slot!.Priority > c.Priority) return; // everything playing is more important: drop the new sound
        }
        if (c.Source is { } source)
        {
            slot.Clip = null;
            slot.Source = source;
            slot.Data = [];
            slot.Channels = source.Channels;
            slot.Frames = int.MaxValue;
            slot.BaseStep = 1;
        }
        else
        {
            var clip = c.Clip!;
            slot.Source = null;
            slot.Clip = clip;
            slot.Data = clip.RawSamples;
            slot.Channels = clip.Channels;
            slot.Frames = clip.FrameCount;
            slot.BaseStep = (double)clip.SampleRate / SampleRate;
        }
        slot.Bus = c.Bus!;
        slot.Pitch = Math.Clamp(c.Pitch, 0.01f, 16f);
        slot.Volume = MathF.Max(0, c.Volume);
        slot.Pan = Math.Clamp(c.Pan, -1f, 1f);
        slot.Loop = c.Loop;
        slot.Paused = false;
        slot.Pos = slot.Source != null ? 0 : Math.Clamp(c.B * c.Clip!.SampleRate, 0, Math.Max(0, slot.Frames - 1));
        if (c.A > 0) { slot.Fade = 0; slot.FadeTarget = 1; slot.FadeStep = 1f / (c.A * SampleRate); }
        else { slot.Fade = 1; slot.FadeTarget = 1; slot.FadeStep = 0; }
        slot.StopWhenFaded = false;
        slot.Spatial = c.Spatial;
        slot.Position = c.Position;
        slot.Settings = c.Settings;
        slot.Priority = c.Priority;
        slot.FirstBlock = true;
        Volatile.Write(ref slot.Id, c.Id);
    }

    private void RenderBlock(Span<float> output, int frames)
    {
        var buses = _buses;
        int len = frames * 2;
        foreach (var b in buses)
        {
            b.Buffer.AsSpan(0, len).Clear();
            b.HasSignal = false;
        }

        Vector2 listener = Listener.Position;
        int active = 0;
        foreach (var v in _voices)
        {
            if (v.Id == 0) continue;
            active++;
            MixVoice(v, frames, listener);
        }
        Volatile.Write(ref _activeVoices, active);

        var master = buses[0];
        var masterBuf = master.Buffer.AsSpan(0, len);
        for (int i = 1; i < buses.Length; i++)
        {
            var bus = buses[i];
            var buf = bus.Buffer.AsSpan(0, len);
            bus.ApplyEffects(buf);
            ApplyGainRamp(buf, ref bus.AppliedVolume, bus.Muted ? 0f : bus.Volume);
            bus.Meter.Update(buf, _meterDecayPerBlock);
            for (int s = 0; s < len; s++) masterBuf[s] += buf[s];
        }
        ApplyGainRamp(masterBuf, ref master.AppliedVolume, master.Muted ? 0f : master.Volume);
        master.ApplyEffects(masterBuf);
        master.Meter.Update(masterBuf, _meterDecayPerBlock);
        masterBuf.CopyTo(output);
        Scope.Write(masterBuf);
    }

    private static void ApplyGainRamp(Span<float> buf, ref float current, float target)
    {
        if (current == target)
        {
            if (target == 1f) return;
            for (int i = 0; i < buf.Length; i++) buf[i] *= target;
            return;
        }
        int frames = buf.Length / 2;
        float step = (target - current) / frames;
        float g = current;
        for (int i = 0; i + 1 < buf.Length; i += 2)
        {
            g += step;
            buf[i] *= g; buf[i + 1] *= g;
        }
        current = target;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void MixVoice(Voice v, int frames, Vector2 listener)
    {
        if (v.Paused) return;
        float vol = v.Volume, pan = v.Pan;
        if (v.Spatial)
        {
            float dist = Vector2.Distance(listener, v.Position);
            vol *= v.Settings.Attenuation(dist);
            pan = SpatialMath.Pan(listener, v.Position, v.Settings.MinDistance, v.Settings.PanStrength);
        }
        float gl, gr;
        if (v.Channels == 1) AudioMath.ConstantPowerPan(pan, out gl, out gr);
        else { gl = pan > 0 ? 1f - pan : 1f; gr = pan < 0 ? 1f + pan : 1f; } // stereo clips: balance control
        float tl = gl * vol, tr = gr * vol;
        if (v.FirstBlock) { v.PrevL = tl; v.PrevR = tr; v.FirstBlock = false; }
        if (v.Source != null) { MixSourceVoice(v, frames, tl, tr); return; }

        double step = v.BaseStep * v.Pitch;
        int clipFrames = v.Frames;
        bool loop = v.Loop;

        // Fully inaudible (e.g. spatial voice out of range): advance the playhead without mixing ("virtual voice").
        if (tl == 0 && tr == 0 && v.PrevL == 0 && v.PrevR == 0)
        {
            v.Pos += step * frames;
            if (v.FadeStep != 0)
            {
                v.Fade = MoveTowards(v.Fade, v.FadeTarget, v.FadeStep * frames);
                if (v.Fade == v.FadeTarget) { v.FadeStep = 0; if (v.StopWhenFaded && v.Fade <= 0) { v.Finish(); return; } }
            }
            if (v.Pos >= clipFrames)
            {
                if (loop) v.Pos %= clipFrames; else v.Finish();
            }
            return;
        }

        float[] data = v.Data;
        Span<float> bus = v.Bus.Buffer.AsSpan(0, frames * 2);
        float dL = (tl - v.PrevL) / frames, dR = (tr - v.PrevR) / frames;
        float curL = v.PrevL, curR = v.PrevR;
        double pos = v.Pos;
        float fade = v.Fade, fadeTarget = v.FadeTarget, fadeStep = v.FadeStep;
        bool stereo = v.Channels == 2;
        bool finished = false;

        for (int f = 0; f < frames; f++)
        {
            curL += dL; curR += dR;
            if (fadeStep != 0)
            {
                fade = MoveTowards(fade, fadeTarget, fadeStep);
                if (fade == fadeTarget)
                {
                    fadeStep = 0;
                    if (v.StopWhenFaded && fade <= 0) { finished = true; break; }
                }
            }
            int i0 = (int)pos;
            float t = (float)(pos - i0);
            int i1 = i0 + 1;
            if (i1 >= clipFrames) i1 = loop ? 0 : i0;
            float sL, sR;
            if (stereo)
            {
                float a = data[i0 * 2], b = data[i1 * 2];
                sL = a + (b - a) * t;
                a = data[i0 * 2 + 1]; b = data[i1 * 2 + 1];
                sR = a + (b - a) * t;
            }
            else
            {
                float a = data[i0], b = data[i1];
                sL = sR = a + (b - a) * t;
            }
            bus[f * 2] += sL * curL * fade;
            bus[f * 2 + 1] += sR * curR * fade;

            pos += step;
            if (pos >= clipFrames)
            {
                if (loop) { pos -= clipFrames; if (pos >= clipFrames) pos %= clipFrames; }
                else { finished = true; break; }
            }
        }
        v.Bus.HasSignal = true;
        v.PrevL = tl; v.PrevR = tr;
        v.Pos = pos; v.Fade = fade; v.FadeStep = fadeStep;
        if (finished) v.Finish();
    }

    // Pulls one block from a streaming source into the scratch buffer, then mixes it with the same gain ramps and fades
    // as clip voices. Sources are always pulled, even when inaudible, so their stream position keeps advancing.
    private void MixSourceVoice(Voice v, int frames, float tl, float tr)
    {
        int ch = v.Channels;
        Span<float> scratch = _sourceScratch.AsSpan(0, frames * ch);
        int got = Math.Clamp(v.Source!.Read(scratch, frames), 0, frames);
        Span<float> bus = v.Bus.Buffer.AsSpan(0, frames * 2);
        float dL = (tl - v.PrevL) / frames, dR = (tr - v.PrevR) / frames;
        float curL = v.PrevL, curR = v.PrevR;
        float fade = v.Fade, fadeTarget = v.FadeTarget, fadeStep = v.FadeStep;
        bool finished = got < frames;
        for (int f = 0; f < got; f++)
        {
            curL += dL; curR += dR;
            if (fadeStep != 0)
            {
                fade = MoveTowards(fade, fadeTarget, fadeStep);
                if (fade == fadeTarget)
                {
                    fadeStep = 0;
                    if (v.StopWhenFaded && fade <= 0) { finished = true; break; }
                }
            }
            float sL, sR;
            if (ch == 2) { sL = scratch[f * 2]; sR = scratch[f * 2 + 1]; }
            else sL = sR = scratch[f];
            bus[f * 2] += sL * curL * fade;
            bus[f * 2 + 1] += sR * curR * fade;
        }
        v.Bus.HasSignal = true;
        v.PrevL = tl; v.PrevR = tr;
        v.Fade = fade; v.FadeStep = fadeStep;
        if (finished) v.Finish();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float MoveTowards(float value, float target, float step)
    {
        float next = value + step;
        return step > 0 ? MathF.Min(next, target) : MathF.Max(next, target);
    }

    private sealed class Voice
    {
        public long Id;
        public AudioClip? Clip;
        public IAudioVoiceSource? Source;
        public float[] Data = [];
        public int Channels, Frames, Priority;
        public AudioBus Bus = null!;
        public double Pos, BaseStep;
        public float Pitch, Volume, Pan, Fade, FadeTarget, FadeStep, PrevL, PrevR;
        public bool Loop, Paused, StopWhenFaded, Spatial, FirstBlock;
        public Vector2 Position;
        public SpatialSettings Settings;

        public void BeginStop(float seconds, int sampleRate)
        {
            if (seconds <= 0 || Paused) { Finish(); return; }
            FadeTarget = 0;
            FadeStep = -MathF.Max(Fade, 1e-6f) / (seconds * sampleRate);
            StopWhenFaded = true;
        }

        public void Finish()
        {
            Clip = null;
            Source = null;
            Data = [];
            Volatile.Write(ref Id, 0);
        }
    }

    private struct VoiceCommand
    {
        public VoiceCommandType Type;
        public long Id;
        public AudioClip? Clip;
        public IAudioVoiceSource? Source;
        public AudioBus? Bus;
        public float A, B, Volume, Pan, Pitch;
        public bool Loop, Spatial;
        public int Priority;
        public Vector2 Position;
        public SpatialSettings Settings;
    }
}
