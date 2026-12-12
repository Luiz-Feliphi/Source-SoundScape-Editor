using SoundscapeTool.Audio.Dsp;

namespace SoundscapeTool.Audio.Mixing;

/// <summary>A playing sound inside the <see cref="Mixer"/>. Only touched on the mixing thread.</summary>
public sealed class Voice
{
    internal Voice(int id, AudioClip clip, float gainLeft, float gainRight, double pitch, object? tag)
    {
        Id = id;
        Clip = clip;
        TargetLeft = CurrentLeft = gainLeft;
        TargetRight = CurrentRight = gainRight;
        Pitch = pitch;
        Tag = tag;
    }

    public int Id { get; }

    public AudioClip Clip { get; }

    /// <summary>Caller data (the preview uses it to know which rule started the voice).</summary>
    public object? Tag { get; }

    /// <summary>Pitch in percent (100 = original speed), applied by resampling like the engine: speed and pitch change together.</summary>
    public double Pitch { get; set; }

    /// <summary>The share of this sound the engine sends to the room effect (<c>ch-&gt;dspmix</c>, 0–1). Used only when a <see cref="DspBus"/> is active.</summary>
    public float DspMix { get; set; }

    /// <summary><c>ch-&gt;dspface</c>: 1 when the sound faces the listener (every non-directional sound), -1 when it faces away.</summary>
    public float DspFace { get; set; } = 1f;

    /// <summary>A <c>&lt;</c> (CHAR_DIRECTIONAL) wave: a stereo one is mixed as front (left) and rear (right) takes, crossfaded by <see cref="DspFace"/>.</summary>
    public bool Directional { get; set; }

    /// <summary>A file auditioned on its own: no room, underwater or player effect of the soundscape playing beside it.</summary>
    public bool Audition { get; internal init; }

    public float TargetLeft { get; set; }

    public float TargetRight { get; set; }

    public float CurrentLeft { get; internal set; }

    public float CurrentRight { get; internal set; }

    /// <summary>Playback position in source frames.</summary>
    public double Position { get; internal set; }

    public bool Finished { get; internal set; }

    /// <summary>Loops when the file has a loop point (cue/smpl), exactly like the engine; otherwise plays once.</summary>
    public bool Loops => Clip.HasLoopPoint;

    /// <summary>Peak level of the last mixed block (after gain), for meters.</summary>
    public float Peak { get; internal set; }

    public double PositionSeconds => Position / Clip.SampleRate;
}

/// <summary>
/// Stereo float mixer. <see cref="Read"/> is called by the audio device; before every block of at most
/// <see cref="BlockFrames"/> frames it raises <see cref="Tick"/> so a scheduler can start, stop and change voices
/// with block accuracy on the same thread.
/// </summary>
public sealed class Mixer
{
    public const int BlockFrames = 512;

    private readonly List<Voice> _voices = new();
    private readonly object _lock = new();
    private int _nextId = 1;
    private long _framesMixed;
    private float[] _wetBuffer = Array.Empty<float>();
    private float[] _awayBuffer = Array.Empty<float>();
    private readonly float[] _auditionBuffer = new float[BlockFrames * 2];

    public Mixer(int sampleRate = 44100)
    {
        SampleRate = sampleRate;
    }

    public int SampleRate { get; }

    /// <summary>The engine's DSP stage (room and player effects); null leaves the mix dry.</summary>
    public DspBus? Dsp { get; set; }

    /// <summary>Overall output gain.</summary>
    public float MasterGain { get; set; } = 1f;

    /// <summary>Seconds of audio produced so far.</summary>
    public double Time => (double)Interlocked.Read(ref _framesMixed) / SampleRate;

    /// <summary>Called on the mixing thread before each block with the block length in seconds.</summary>
    public event Action<double>? Tick;

    /// <summary>Raised on the mixing thread when a non-looping voice reaches its end and is removed.</summary>
    public event Action<Voice>? VoiceFinished;

    public int VoiceCount
    {
        get
        {
            lock (_lock)
            {
                return _voices.Count;
            }
        }
    }

    public IReadOnlyList<Voice> SnapshotVoices()
    {
        lock (_lock)
        {
            return _voices.ToArray();
        }
    }

    public Voice Play(AudioClip clip, float gainLeft, float gainRight, double pitch = 100, object? tag = null, bool audition = false)
    {
        lock (_lock)
        {
            var voice = new Voice(_nextId++, clip, gainLeft, gainRight, pitch, tag) { Audition = audition };
            _voices.Add(voice);
            return voice;
        }
    }

    public void Stop(Voice voice)
    {
        lock (_lock)
        {
            _voices.Remove(voice);
            voice.Finished = true;
        }
    }

    public void StopAll()
    {
        lock (_lock)
        {
            foreach (var v in _voices)
            {
                v.Finished = true;
            }

            _voices.Clear();
        }
    }

    /// <summary>Fills <paramref name="count"/> interleaved stereo samples.</summary>
    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        int done = 0;
        while (done < frames)
        {
            int block = Math.Min(BlockFrames, frames - done);
            Tick?.Invoke((double)block / SampleRate);
            MixBlock(buffer, offset + (done * 2), block);
            done += block;
            Interlocked.Add(ref _framesMixed, block);
        }

        return frames * 2;
    }

    private void MixBlock(float[] buffer, int offset, int frames)
    {
        // Not Array.Clear: NAudio passes a byte[] aliased as float[], where it would count bytes and leave old audio behind.
        buffer.AsSpan(offset, frames * 2).Clear();
        List<Voice>? finished = null;
        var dsp = Dsp;
        dsp?.BeginBlock();
        float[]? wet = null;
        bool wetUsed = false;
        float[]? away = null;
        bool awayUsed = false;
        if (dsp is { DirectionalActive: true })
        {
            if (_awayBuffer.Length < frames * 2)
            {
                _awayBuffer = new float[frames * 2];
            }

            away = _awayBuffer;
            away.AsSpan(0, frames * 2).Clear();
        }

        if (dsp is { RoomActive: true })
        {
            if (_wetBuffer.Length < frames * 2)
            {
                _wetBuffer = new float[frames * 2];
            }

            wet = _wetBuffer;
            wet.AsSpan(0, frames * 2).Clear();
        }

        _auditionBuffer.AsSpan(0, frames * 2).Clear();
        lock (_lock)
        {
            foreach (var voice in _voices)
            {
                if (voice.Audition
                    ? MixVoice(voice, _auditionBuffer, 0, frames, null, null, ref wetUsed, null, ref awayUsed)
                    : MixVoice(voice, buffer, offset, frames, dsp, wet, ref wetUsed, away, ref awayUsed))
                {
                    (finished ??= new List<Voice>()).Add(voice);
                }
            }

            if (finished is not null)
            {
                foreach (var v in finished)
                {
                    _voices.Remove(v);
                    v.Finished = true;
                }
            }
        }

        dsp?.Finish(buffer, offset, frames, wet, wetUsed, away, awayUsed);
        dsp?.FinishAudition(_auditionBuffer, frames);
        for (int i = 0; i < frames * 2; i++)
        {
            buffer[offset + i] += _auditionBuffer[i];
        }

        float master = MasterGain;
        if (master != 1f)
        {
            for (int i = 0; i < frames * 2; i++)
            {
                buffer[offset + i] *= master;
            }
        }

        if (finished is not null)
        {
            foreach (var v in finished)
            {
                VoiceFinished?.Invoke(v);
            }
        }
    }

    /// <summary>Mixes one voice into the block; returns true when it ended.</summary>
    private bool MixVoice(Voice v, float[] buffer, int offset, int frames, DspBus? dsp, float[]? wet, ref bool wetUsed, float[]? away, ref bool awayUsed)
    {
        var clip = v.Clip;
        int total = clip.FrameCount;
        if (total == 0 || v.Pitch <= 0)
        {
            return true;
        }

        double step = (double)clip.SampleRate / SampleRate * (v.Pitch / 100.0);
        float startL = v.CurrentLeft;
        float startR = v.CurrentRight;
        float deltaL = (v.TargetLeft - startL) / frames;
        float deltaR = (v.TargetRight - startR) / frames;
        double pos = v.Position;
        int loopStart = clip.LoopStart;
        int loopLength = total - Math.Max(loopStart, 0);
        float[] s = clip.Samples;
        bool stereo = clip.Channels == 2;
        bool directional = stereo && v.Directional;
        float frontMix = (1f + v.DspFace) / 2f;
        float peak = 0;
        bool ended = false;
        float dryScale = 1f;
        float wetScale = 0f;
        float awayScale = 0f;
        if ((wet is not null || away is not null) && dsp is not null)
        {
            var split = dsp.Split(v.DspMix, v.DspFace);
            dryScale = split.Dry;
            wetScale = wet is not null ? split.Wet : 0f;
            awayScale = away is not null ? split.Away : 0f;
            wetUsed |= wetScale > 0;
            awayUsed |= awayScale > 0;
        }

        for (int i = 0; i < frames; i++)
        {
            if (pos >= total)
            {
                if (loopStart >= 0 && loopLength > 0)
                {
                    pos = loopStart + ((pos - loopStart) % loopLength);
                }
                else
                {
                    ended = true;
                    break;
                }
            }

            int i0 = (int)pos;
            float frac = (float)(pos - i0);
            int i1 = i0 + 1;
            if (i1 >= total)
            {
                i1 = loopStart >= 0 ? loopStart : -1;
            }

            float l;
            float r;
            if (stereo)
            {
                float l0 = s[i0 * 2];
                float r0 = s[(i0 * 2) + 1];
                float l1 = i1 >= 0 ? s[i1 * 2] : 0f;
                float r1 = i1 >= 0 ? s[(i1 * 2) + 1] : 0f;
                l = l0 + ((l1 - l0) * frac);
                r = r0 + ((r1 - r0) * frac);
                if (directional)
                {
                    // SW_Mix16StereoDirectional: x = r + (l − r)·frontmix, the same sample on both sides.
                    l = r = r + ((l - r) * frontMix);
                }
            }
            else
            {
                float m0 = s[i0];
                float m1 = i1 >= 0 ? s[i1] : 0f;
                l = r = m0 + ((m1 - m0) * frac);
            }

            float gl = startL + (deltaL * i);
            float gr = startR + (deltaR * i);
            l *= gl;
            r *= gr;
            buffer[offset + (i * 2)] += l * dryScale;
            buffer[offset + (i * 2) + 1] += r * dryScale;
            if (wetScale > 0)
            {
                wet![i * 2] += l * wetScale;
                wet[(i * 2) + 1] += r * wetScale;
            }

            if (awayScale > 0)
            {
                away![i * 2] += l * awayScale;
                away[(i * 2) + 1] += r * awayScale;
            }

            peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
            pos += step;
        }

        v.Position = pos;
        v.CurrentLeft = v.TargetLeft;
        v.CurrentRight = v.TargetRight;
        v.Peak = peak;
        return ended;
    }
}
