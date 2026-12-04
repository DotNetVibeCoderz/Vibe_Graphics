using Blitz.Net.Mathematics;

namespace Blitz.Net.Audio;

/// <summary>Basic oscillator shapes for <see cref="ToneGenerator"/> and <see cref="StepSequencer"/>.</summary>
public enum Waveform { Sine, Square, Triangle, Sawtooth, Noise }

/// <summary>Simple tone synthesis helpers.</summary>
public static class ToneGenerator
{
    /// <summary>One sample of a band-unlimited oscillator at normalised phase <paramref name="phase"/> (0..1).</summary>
    public static float Oscillator(Waveform wave, float phase, float duty, ref FastRandom noise) => wave switch
    {
        Waveform.Sine => MathF.Sin(phase * 2f * MathF.PI),
        Waveform.Square => phase < duty ? 1f : -1f,
        Waveform.Triangle => phase < 0.5f ? 4f * phase - 1f : 3f - 4f * phase,
        Waveform.Sawtooth => 2f * phase - 1f,
        _ => noise.NextFloat() * 2f - 1f,
    };

    /// <summary>Generates a mono tone with a short attack/release envelope (avoids clicks).</summary>
    public static AudioClip Generate(Waveform wave, float frequency, float seconds, float volume = 0.5f, int sampleRate = 48000,
        float attackSeconds = 0.005f, float releaseSeconds = 0.02f, float duty = 0.5f)
    {
        int frames = Math.Max(1, (int)(seconds * sampleRate));
        var data = new float[frames];
        var rng = new FastRandom(0xB17);
        float phase = 0, inc = frequency / sampleRate;
        int attack = (int)(attackSeconds * sampleRate), release = (int)(releaseSeconds * sampleRate);
        for (int i = 0; i < frames; i++)
        {
            float env = 1f;
            if (attack > 0 && i < attack) env = (float)i / attack;
            int remaining = frames - i;
            if (release > 0 && remaining < release) env = MathF.Min(env, (float)remaining / release);
            data[i] = Oscillator(wave, phase, duty, ref rng) * env * volume;
            phase += inc;
            if (phase >= 1f) phase -= MathF.Floor(phase);
        }
        return new AudioClip(data, 1, sampleRate, $"{wave} {frequency:0.#}Hz");
    }

    /// <summary>Parses a note name such as "C4", "F#3", "Bb5" to a MIDI number; returns -1 when invalid.</summary>
    public static int ParseNote(ReadOnlySpan<char> name)
    {
        if (name.Length < 2) return -1;
        int semitone = char.ToUpperInvariant(name[0]) switch
        {
            'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, 'B' => 11, _ => -100,
        };
        if (semitone < 0) return -1;
        int i = 1;
        if (name[i] == '#') { semitone++; i++; }
        else if (name[i] == 'b') { semitone--; i++; }
        if (!int.TryParse(name[i..], out int octave)) return -1;
        return (octave + 1) * 12 + semitone;
    }
}

/// <summary>One step of a sequencer track.</summary>
public readonly record struct SequencerStep(int Note, bool Tie, float Velocity)
{
    /// <summary>A silent step.</summary>
    public static SequencerStep Rest => new(-1, false, 0);
    /// <summary>True when the step starts a note.</summary>
    public bool IsNote => Note >= 0 && !Tie;
}

/// <summary>A monophonic voice of a <see cref="StepSequencer"/>.</summary>
public sealed class SequencerTrack
{
    internal SequencerStep[] Steps = [];

    public SequencerTrack(Waveform wave, float volume = 0.4f, float pan = 0f)
    {
        Wave = wave; Volume = volume; Pan = pan;
    }

    public Waveform Wave { get; set; }
    public float Volume { get; set; }
    /// <summary>-1..1.</summary>
    public float Pan { get; set; }
    /// <summary>Square-wave duty cycle.</summary>
    public float Duty { get; set; } = 0.5f;
    /// <summary>Exponential decay time constant in seconds (0 = sustain for the whole step).</summary>
    public float Decay { get; set; } = 0.25f;
    /// <summary>Transposition in semitones.</summary>
    public int Transpose { get; set; }

    /// <summary>Number of steps in the pattern.</summary>
    public int Length => Steps.Length;

    /// <summary>
    /// Sets the pattern from text. Tokens are separated by spaces: a note ("C4", "F#3", "Bb2"), a MIDI number ("60"),
    /// "x" (a hit at C4 — handy for noise drums), "." or "-" for a rest, and "_" to hold the previous note.
    /// </summary>
    public SequencerTrack SetPattern(string pattern)
    {
        var steps = new List<SequencerStep>();
        foreach (var token in pattern.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token is "." or "-") steps.Add(SequencerStep.Rest);
            else if (token == "_") steps.Add(new SequencerStep(steps.Count > 0 ? steps[^1].Note : -1, true, 1));
            else if (token is "x" or "X") steps.Add(new SequencerStep(60, false, token == "X" ? 1f : 0.7f));
            else if (int.TryParse(token, out int midi)) steps.Add(new SequencerStep(midi, false, 1));
            else
            {
                int n = ToneGenerator.ParseNote(token);
                if (n < 0) throw new FormatException($"Invalid note token '{token}'.");
                steps.Add(new SequencerStep(n, false, 1));
            }
        }
        Steps = steps.ToArray();
        return this;
    }

    /// <summary>Sets the pattern from explicit steps.</summary>
    public SequencerTrack SetSteps(ReadOnlySpan<SequencerStep> steps) { Steps = steps.ToArray(); return this; }
}

/// <summary>
/// Tiny chiptune step sequencer: several monophonic tracks on a step grid, rendered offline to a loopable stereo
/// <see cref="AudioClip"/> — background music for demos with zero asset files.
/// </summary>
/// <example>
/// <code>
/// var seq = new StepSequencer(bpm: 120);
/// seq.AddTrack(Waveform.Square, 0.25f).SetPattern("C4 . E4 . G4 . E4 . F4 . A4 . G4 _ . .");
/// seq.AddTrack(Waveform.Triangle, 0.4f).SetPattern("C2 _ _ _ C2 _ _ _ F2 _ _ _ G2 _ _ _");
/// seq.AddTrack(Waveform.Noise, 0.15f).SetPattern("x . . . x . . . x . . . x . x .");
/// mixer.PlayMusic(seq.Render(mixer.SampleRate));
/// </code>
/// </example>
public sealed class StepSequencer
{
    private readonly List<SequencerTrack> _tracks = [];

    public StepSequencer(float bpm = 120f, int stepsPerBeat = 4)
    {
        Bpm = bpm; StepsPerBeat = stepsPerBeat;
    }

    /// <summary>Tempo in beats per minute.</summary>
    public float Bpm { get; set; }
    /// <summary>Grid resolution (4 = sixteenth notes in 4/4).</summary>
    public int StepsPerBeat { get; set; }
    /// <summary>Tracks.</summary>
    public IReadOnlyList<SequencerTrack> Tracks => _tracks;
    /// <summary>Seconds per step.</summary>
    public double StepSeconds => 60.0 / Bpm / StepsPerBeat;
    /// <summary>Pattern length in steps (longest track).</summary>
    public int Length { get { int n = 0; foreach (var t in _tracks) n = Math.Max(n, t.Length); return n; } }

    /// <summary>Adds a track.</summary>
    public SequencerTrack AddTrack(Waveform wave, float volume = 0.4f, float pan = 0f)
    {
        var t = new SequencerTrack(wave, volume, pan);
        _tracks.Add(t);
        return t;
    }

    /// <summary>Renders the pattern <paramref name="repeats"/> times to a seamless stereo clip.</summary>
    public AudioClip Render(int sampleRate = 48000, int repeats = 1)
    {
        int steps = Length;
        if (steps == 0) return new AudioClip(new float[2], 2, sampleRate, "Sequence");
        int stepFrames = Math.Max(1, (int)Math.Round(StepSeconds * sampleRate));
        int totalFrames = stepFrames * steps * Math.Max(1, repeats);
        var output = new float[totalFrames * 2];
        var rng = new FastRandom(0x5E9);
        int declick = Math.Max(1, sampleRate / 500); // 2 ms ramps

        foreach (var track in _tracks)
        {
            if (track.Length == 0) continue;
            AudioMath.ConstantPowerPan(track.Pan, out float pl, out float pr);
            float phase = 0;
            for (int s = 0; s < steps * Math.Max(1, repeats); s++)
            {
                var step = track.Steps[s % track.Length];
                if (!step.IsNote) continue;
                // Note length = this step plus following ties.
                int len = 1;
                while (len < track.Length && track.Steps[(s + len) % track.Length].Tie) len++;
                int startFrame = s * stepFrames;
                int noteFrames = len * stepFrames;
                float freq = AudioMath.MidiToFrequency(step.Note + track.Transpose);
                float inc = freq / sampleRate;
                float decayK = track.Decay > 0 ? 1f / (track.Decay * sampleRate) : 0f;
                float amp = track.Volume * step.Velocity;
                for (int f = 0; f < noteFrames; f++)
                {
                    // Wrap around so the last note's tail continues into the loop start: seamless looping.
                    int frame = (startFrame + f) % totalFrames;
                    float env = decayK > 0 ? MathF.Exp(-f * decayK) : 1f;
                    if (f < declick) env *= (float)f / declick;
                    int rem = noteFrames - f;
                    if (rem < declick) env *= (float)rem / declick;
                    float v = ToneGenerator.Oscillator(track.Wave, phase, track.Duty, ref rng) * env * amp;
                    output[frame * 2] += v * pl;
                    output[frame * 2 + 1] += v * pr;
                    phase += inc;
                    if (phase >= 1f) phase -= MathF.Floor(phase);
                }
            }
        }
        return new AudioClip(output, 2, sampleRate, "Sequence");
    }
}
