using static SoundscapeTool.Audio.Effects.DspMath;

namespace SoundscapeTool.Audio.Effects;

/// <summary>
/// Every effect of the Effects Studio. Each one is real sample processing; effects with a tail (echo, delay, reverb) are cut at
/// the end of the processed range, as the length of the sound does not change.
/// </summary>
public static class EffectCatalog
{
    private static readonly Lazy<IReadOnlyList<AudioEffect>> Effects = new(Build);

    public static IReadOnlyList<AudioEffect> All => Effects.Value;

    public static AudioEffect Get(string id) => All.FirstOrDefault(e => e.Id == id) ?? throw new KeyNotFoundException(id);

    private static EffectParameter Par(string id, string label, double min, double max, double def, string unit = "", int decimals = 1, bool log = false, string help = "") =>
        new(id, label, min, max, def, unit, help, decimals, log);

    private static AudioEffect E(string id, string name, EffectCategory category, EffectVisual visual, string description,
        EffectParameter[] parameters, EffectProcess process, params (string Name, double[] Values)[] presets)
    {
        var list = new List<EffectPreset> { new("Default", parameters.ToDictionary(p => p.Id, p => p.Default)) };
        foreach (var (presetName, values) in presets)
        {
            if (values.Length != parameters.Length)
            {
                throw new InvalidOperationException($"Preset {presetName} of {name} has {values.Length} values for {parameters.Length} parameters.");
            }

            list.Add(new EffectPreset(presetName, parameters.Select((p, i) => (p.Id, values[i])).ToDictionary(t => t.Id, t => t.Item2)));
        }

        return new AudioEffect(id, name, category, visual, description, parameters, process, list);
    }

    private static List<AudioEffect> Build() => new()
    {
        // ---------------------------------------------------------------- volume
        E("amplify", "Amplify", EffectCategory.Volume, EffectVisual.Transfer, "Changes the level by a fixed amount.",
            new EffectParameter[] { Par("gain", "Gain", -48, 24, 3, "dB") },
            (s, ch, rate, p) => Scale(s, DbToGain(p("gain"))),
            ("Half (−6 dB)", new[] { -6.0 }), ("Double (+6 dB)", new[] { 6.0 })),
        E("normalize", "Normalize", EffectCategory.Volume, EffectVisual.Waveform, "Scales the audio so its loudest sample reaches the target peak.",
            new EffectParameter[] { Par("peak", "Target peak", -24, 0, -1, "dB") },
            (s, ch, rate, p) =>
            {
                float peak = s.Length == 0 ? 0 : s.Max(MathF.Abs);
                if (peak > 1e-6f)
                {
                    Scale(s, DbToGain(p("peak")) / peak);
                }
            },
            ("Broadcast (−3 dB)", new[] { -3.0 }), ("Full scale (−0.1 dB)", new[] { -0.1 })),
        E("balance", "Channel Balance", EffectCategory.Volume, EffectVisual.Stereo, "Turns one side down to move a stereo sound left or right. Mono sounds are unchanged.",
            new EffectParameter[] { Par("balance", "Balance", -100, 100, 0, "% (−left / +right)", 0) },
            (s, ch, rate, p) =>
            {
                if (ch != 2)
                {
                    return;
                }

                double b = p("balance") / 100;
                float l = (float)Math.Min(1, 1 - b), r = (float)Math.Min(1, 1 + b);
                for (int i = 0; i + 1 < s.Length; i += 2)
                {
                    s[i] *= l;
                    s[i + 1] *= r;
                }
            },
            ("Left", new[] { -60.0 }), ("Right", new[] { 60.0 })),

        // ---------------------------------------------------------------- dynamics
        E("compressor", "Compressor", EffectCategory.Dynamics, EffectVisual.Transfer,
            "Reduces the level above the threshold by the ratio, so loud and quiet parts get closer. Stereo-linked peak detection.",
            new EffectParameter[]
            {
                Par("threshold", "Threshold", -60, 0, -18, "dB"), Par("ratio", "Ratio", 1, 20, 4, ": 1"), Par("attack", "Attack", 0.1, 200, 10, "ms", log: true),
                Par("release", "Release", 5, 2000, 150, "ms", log: true), Par("knee", "Knee", 0, 24, 6, "dB"), Par("makeup", "Make-up gain", 0, 24, 4, "dB"),
            },
            (s, ch, rate, p) => Dynamics(s, ch, rate, p("attack"), p("release"), p("makeup"), (lvl, _) => CompressorCurve(lvl, p("threshold"), p("ratio"), p("knee"))),
            ("Gentle", new[] { -20.0, 2, 20, 250, 10, 3 }), ("Voice", new[] { -18.0, 4, 5, 120, 6, 5 }), ("Heavy", new[] { -30.0, 10, 2, 80, 3, 10 })),
        E("limiter", "Limiter", EffectCategory.Dynamics, EffectVisual.Transfer,
            "Keeps every sample under the ceiling: looks ahead 5 ms so the gain is already down when a peak arrives.",
            new EffectParameter[] { Par("ceiling", "Ceiling", -24, 0, -1, "dB"), Par("input", "Input gain", 0, 24, 0, "dB"), Par("release", "Release", 5, 1000, 80, "ms", log: true) },
            (s, ch, rate, p) => Limiter(s, ch, rate, DbToGain(p("ceiling")), DbToGain(p("input")), p("release")),
            ("Safety", new[] { -0.3, 0.0, 50 }), ("Loud", new[] { -1.0, 9.0, 60 })),
        E("gate", "Gate", EffectCategory.Dynamics, EffectVisual.Transfer, "Turns the audio down by the range while it stays below the threshold.",
            GateParams(-40, 1, 50, 100, 60),
            (s, ch, rate, p) => Gate(s, ch, rate, p),
            ("Tight", new[] { -35.0, 0.5, 10, 40, 80 }), ("Soft", new[] { -45.0, 5, 100, 300, 20 })),
        E("expander", "Expander", EffectCategory.Dynamics, EffectVisual.Transfer,
            "Pushes quiet audio further down: below the threshold every dB becomes ratio dB (gentler than a gate).",
            new EffectParameter[]
            {
                Par("threshold", "Threshold", -80, 0, -40, "dB"), Par("ratio", "Ratio", 1, 10, 2, ": 1"),
                Par("attack", "Attack", 0.1, 100, 2, "ms", log: true), Par("release", "Release", 5, 2000, 150, "ms", log: true),
            },
            (s, ch, rate, p) => Dynamics(s, ch, rate, p("attack"), p("release"), 0, (lvl, _) => lvl >= p("threshold") ? 0 : Math.Max(-80, (lvl - p("threshold")) * (p("ratio") - 1)), opens: true),
            ("Light", new[] { -45.0, 1.5, 5, 200 }), ("Strong", new[] { -35.0, 4, 1, 100 })),

        // ---------------------------------------------------------------- time based
        E("echo", "Echo", EffectCategory.TimeBased, EffectVisual.Impulse,
            "Distinct repeats, each one quieter than the last by the feedback. Spread throws alternate repeats left and right.",
            new EffectParameter[]
            {
                Par("delay", "Delay time", 20, 2000, 350, "ms", 0, true), Par("feedback", "Feedback", 0, 0.95, 0.5, "× per repeat", 2),
                Par("gain", "Echo gain", 0, 1, 0.6, "", 2), Par("repeats", "Repeats", 1, 20, 5, "", 0), Par("spread", "Stereo spread", 0, 100, 0, "%", 0),
                Par("mix", "Wet / dry", 0, 100, 50, "%", 0),
            },
            Echo,
            ("Canyon", new[] { 650.0, 0.55, 0.6, 8, 30, 50 }), ("Slapback", new[] { 90.0, 0.2, 0.5, 1, 0, 45 }), ("Stadium", new[] { 400.0, 0.4, 0.45, 6, 60, 45 })),
        E("delay", "Delay", EffectCategory.TimeBased, EffectVisual.Impulse,
            "A feedback delay line. Ping-pong bounces the repeats between the sides; a BPM above 0 sets the time from the tempo.",
            new EffectParameter[]
            {
                Par("time", "Delay time", 1, 2000, 300, "ms", 0, true), Par("feedback", "Feedback", 0, 0.95, 0.4, "", 2),
                Par("wet", "Wet level", 0, 1, 0.5, "", 2), Par("dry", "Dry level", 0, 1, 1, "", 2),
                Par("pingpong", "Ping-pong (0 off, 1 on)", 0, 1, 0, "", 0), Par("offset", "Right channel offset", 0, 100, 0, "ms", 0),
                Par("bpm", "Tempo sync BPM (0 = off)", 0, 240, 0, "BPM", 0), Par("beats", "Note length", 0.125, 4, 0.5, "beats", 3),
            },
            Delay,
            ("Ping-pong 1/8", new[] { 300.0, 0.5, 0.5, 1, 1, 0, 120, 0.5 }), ("Wide stereo", new[] { 250.0, 0.35, 0.45, 1, 0, 23, 0, 0.5 }), ("Dub", new[] { 450.0, 0.75, 0.6, 1, 1, 0, 0, 0.5 })),
        E("reverb", "Reverb", EffectCategory.TimeBased, EffectVisual.Room,
            "A Freeverb-style network of 8 damped combs and 4 all-passes per side. Decay is the RT60: the time the tail takes to fall 60 dB.",
            ReverbParams(),
            (s, ch, rate, p) => Reverb(s, ch, rate, p("size"), p("decay"), p("damping"), p("predelay"), p("mix") / 100, p("width") / 100),
            ("Small Room", new[] { 25.0, 0.5, 60, 4, 25, 80 }), ("Large Room", new[] { 60.0, 1.4, 45, 15, 30, 90 }), ("Hall", new[] { 85.0, 2.8, 35, 25, 35, 100 }),
            ("Corridor", new[] { 40.0, 1.6, 25, 8, 35, 40 }), ("Tunnel", new[] { 90.0, 4.5, 20, 30, 45, 60 }), ("Industrial Space", new[] { 100.0, 3.5, 8, 20, 40, 100 }),
            ("Underground Chamber", new[] { 70.0, 5.0, 70, 35, 45, 70 })),

        // ---------------------------------------------------------------- modulation
        E("chorus", "Chorus", EffectCategory.Modulation, EffectVisual.Stereo, "Several copies on slowly moving delays thicken the sound; on stereo the sides move out of step.",
            new EffectParameter[]
            {
                Par("rate", "Rate", 0.05, 5, 0.8, "Hz", 2, true), Par("depth", "Depth", 0.1, 10, 3, "ms"), Par("delay", "Base delay", 5, 40, 15, "ms", 0),
                Par("voices", "Voices", 1, 4, 2, "", 0), Par("mix", "Wet / dry", 0, 100, 50, "%", 0),
            },
            (s, ch, rate, p) => Modulated(s, ch, rate, p("rate"), p("depth"), p("delay"), (int)p("voices"), 0, p("mix") / 100),
            ("Subtle", new[] { 0.4, 1.5, 12, 2, 35 }), ("Lush", new[] { 0.9, 5, 20, 4, 55 })),
        E("flanger", "Flanger", EffectCategory.Modulation, EffectVisual.FrequencyResponse, "A very short swept delay with feedback: the moving comb filter of a jet sweep.",
            new EffectParameter[]
            {
                Par("rate", "Rate", 0.02, 5, 0.25, "Hz", 2, true), Par("depth", "Depth", 0.1, 8, 2, "ms"), Par("delay", "Base delay", 0.1, 10, 1, "ms"),
                Par("feedback", "Feedback", -0.95, 0.95, 0.5, "", 2), Par("mix", "Wet / dry", 0, 100, 50, "%", 0),
            },
            (s, ch, rate, p) => Modulated(s, ch, rate, p("rate"), p("depth"), p("delay"), 1, p("feedback"), p("mix") / 100),
            ("Jet", new[] { 0.1, 4, 0.5, 0.8, 50 }), ("Metal sweep", new[] { 0.5, 1.5, 0.3, -0.85, 50 })),
        E("phaser", "Phaser", EffectCategory.Modulation, EffectVisual.FrequencyResponse, "A chain of swept all-pass filters mixed with the dry sound, giving moving notches.",
            new EffectParameter[]
            {
                Par("stages", "Stages", 2, 12, 6, "", 0), Par("rate", "Rate", 0.02, 5, 0.4, "Hz", 2, true), Par("depth", "Sweep", 0, 100, 70, "%", 0),
                Par("base", "Lowest frequency", 50, 2000, 300, "Hz", 0, true), Par("feedback", "Feedback", 0, 0.9, 0.4, "", 2), Par("mix", "Wet / dry", 0, 100, 50, "%", 0),
            },
            Phaser,
            ("Slow", new[] { 4.0, 0.15, 80, 200, 0.5, 50 }), ("Deep", new[] { 12.0, 0.5, 90, 150, 0.7, 50 })),
        E("tremolo", "Tremolo", EffectCategory.Modulation, EffectVisual.Waveform, "Moves the level up and down periodically.",
            new EffectParameter[] { Par("rate", "Rate", 0.1, 20, 5, "Hz", 2, true), Par("depth", "Depth", 0, 100, 60, "%", 0), Par("shape", "Shape (0 sine, 1 triangle, 2 square)", 0, 2, 0, "", 0) },
            Tremolo,
            ("Pulse", new[] { 8.0, 100, 2 }), ("Flicker light", new[] { 14.0, 45, 1 })),
        E("vibrato", "Vibrato", EffectCategory.Modulation, EffectVisual.Spectrum, "Moves the pitch up and down periodically (a delay swept by an LFO, no dry sound).",
            new EffectParameter[] { Par("rate", "Rate", 0.1, 14, 5, "Hz", 2, true), Par("depth", "Depth", 0.05, 5, 0.6, "ms", 2) },
            (s, ch, rate, p) => Modulated(s, ch, rate, p("rate"), p("depth"), 0.05, 1, 0, 1, sameSides: true),
            ("Tape wobble", new[] { 0.8, 1.5 }), ("Singer", new[] { 5.5, 0.4 })),

        // ---------------------------------------------------------------- filters
        E("lowpass", "Low-pass", EffectCategory.Filters, EffectVisual.FrequencyResponse, "Keeps the frequencies below the cutoff. Each stage adds 12 dB per octave.",
            FilterParams(1000),
            (s, ch, rate, p) => Cascade(s, ch, rate, BiquadKind.LowPass, p("freq"), p("q"), (int)p("stages")),
            ("Muffled (behind a wall)", new[] { 600.0, 0.707, 2 }), ("Soft top", new[] { 8000.0, 0.707, 1 })),
        E("highpass", "High-pass", EffectCategory.Filters, EffectVisual.FrequencyResponse, "Keeps the frequencies above the cutoff. Each stage adds 12 dB per octave.",
            FilterParams(120),
            (s, ch, rate, p) => Cascade(s, ch, rate, BiquadKind.HighPass, p("freq"), p("q"), (int)p("stages")),
            ("Remove rumble", new[] { 60.0, 0.707, 2 }), ("Thin", new[] { 800.0, 0.707, 2 })),
        E("bandpass", "Band-pass", EffectCategory.Filters, EffectVisual.FrequencyResponse, "Keeps a band around the centre frequency; Q sets how narrow it is.",
            new EffectParameter[] { Par("freq", "Centre", 20, 20000, 1000, "Hz", 0, true), Par("q", "Q", 0.1, 20, 1, "", 2, true), Par("stages", "Stages", 1, 4, 1, "", 0) },
            (s, ch, rate, p) => Cascade(s, ch, rate, BiquadKind.BandPass, p("freq"), p("q"), (int)p("stages")),
            ("Walkie-talkie", new[] { 1500.0, 1.2, 2 })),
        E("notch", "Notch", EffectCategory.Filters, EffectVisual.FrequencyResponse, "Removes a narrow band around one frequency.",
            new EffectParameter[] { Par("freq", "Frequency", 20, 20000, 1000, "Hz", 0, true), Par("q", "Q", 0.5, 50, 8, "", 1, true) },
            (s, ch, rate, p) => Cascade(s, ch, rate, BiquadKind.Notch, p("freq"), p("q"), 1)),
        E("parametric", "Parametric EQ", EffectCategory.Filters, EffectVisual.FrequencyResponse, "Four bands: a low shelf, two bell bands and a high shelf.",
            new EffectParameter[]
            {
                Par("lf", "Low shelf", 20, 1000, 100, "Hz", 0, true), Par("lg", "Low gain", -24, 24, 0, "dB"),
                Par("m1f", "Mid 1", 50, 10000, 500, "Hz", 0, true), Par("m1g", "Mid 1 gain", -24, 24, 0, "dB"), Par("m1q", "Mid 1 Q", 0.1, 10, 1, "", 2, true),
                Par("m2f", "Mid 2", 200, 16000, 3000, "Hz", 0, true), Par("m2g", "Mid 2 gain", -24, 24, 0, "dB"), Par("m2q", "Mid 2 Q", 0.1, 10, 1, "", 2, true),
                Par("hf", "High shelf", 1000, 20000, 8000, "Hz", 0, true), Par("hg", "High gain", -24, 24, 0, "dB"), Par("out", "Output", -24, 12, 0, "dB"),
            },
            (s, ch, rate, p) => PerChannel(s, ch, _ =>
            {
                var a = new Biquad(BiquadKind.LowShelf, p("lf"), 0.707, p("lg"), rate);
                var b = new Biquad(BiquadKind.Peak, p("m1f"), p("m1q"), p("m1g"), rate);
                var c = new Biquad(BiquadKind.Peak, p("m2f"), p("m2q"), p("m2g"), rate);
                var d = new Biquad(BiquadKind.HighShelf, p("hf"), 0.707, p("hg"), rate);
                float g = (float)DbToGain(p("out"));
                return x => d.Process(c.Process(b.Process(a.Process(x)))) * g;
            }),
            ("Bass boost", new[] { 120.0, 6, 500, 0, 1, 3000, 0, 1, 8000, 0, -3 }), ("Presence", new[] { 100.0, -2, 500, -1, 1, 3500, 4, 1.2, 10000, 2, -2 }),
            ("Distant", new[] { 200.0, -8, 800, -3, 0.8, 3000, -4, 1, 6000, -12, 0 })),
        E("graphic", "Graphic EQ", EffectCategory.Filters, EffectVisual.FrequencyResponse, "Ten octave bands from 31 Hz to 16 kHz.",
            GraphicBands.Select(f => Par("g" + f, f >= 1000 ? $"{f / 1000.0:0.#} kHz" : $"{f} Hz", -12, 12, 0, "dB")).ToArray(),
            (s, ch, rate, p) => PerChannel(s, ch, _ =>
            {
                var bands = GraphicBands.Where(f => f < rate / 2).Select(f => new Biquad(BiquadKind.Peak, f, 1.41, p("g" + f), rate)).ToArray();
                return x =>
                {
                    foreach (var b in bands)
                    {
                        x = b.Process(x);
                    }

                    return x;
                };
            }),
            ("Smile", new[] { 6.0, 4, 2, 0, -2, -2, 0, 2, 4, 6 }), ("Radio voice", new[] { -12.0, -12, -6, 0, 3, 4, 3, 0, -6, -12 })),

        // ---------------------------------------------------------------- distortion
        E("distortion", "Distortion", EffectCategory.Distortion, EffectVisual.Shape, "Drives the signal into a hard clip, then a tone filter softens the harsh top.",
            new EffectParameter[] { Par("drive", "Drive", 0, 48, 20, "dB"), Par("tone", "Tone", 500, 16000, 5000, "Hz", 0, true), Par("mix", "Wet / dry", 0, 100, 100, "%", 0), Par("out", "Output", -36, 0, -10, "dB") },
            (s, ch, rate, p) => Shaper(s, ch, rate, p("drive"), p("tone"), p("mix") / 100, p("out"), x => Math.Clamp(x, -1f, 1f)),
            ("Fuzz", new[] { 40.0, 3000, 100, -14 }), ("Crunch", new[] { 14.0, 7000, 100, -8 })),
        E("saturation", "Saturation", EffectCategory.Distortion, EffectVisual.Shape, "Soft tanh saturation: rounds peaks off smoothly and adds warm harmonics.",
            new EffectParameter[] { Par("drive", "Drive", 0, 24, 8, "dB"), Par("mix", "Wet / dry", 0, 100, 100, "%", 0), Par("out", "Output", -24, 6, 0, "dB") },
            (s, ch, rate, p) =>
            {
                float g = (float)DbToGain(p("drive")), norm = MathF.Tanh(g);
                Shaper(s, ch, rate, 0, 0, p("mix") / 100, p("out"), x => MathF.Tanh(g * x) / norm);
            },
            ("Tape", new[] { 6.0, 100, 0 }), ("Hot", new[] { 16.0, 100, -2 })),
        E("overdrive", "Overdrive", EffectCategory.Distortion, EffectVisual.Shape, "Asymmetric soft clipping after a 150 Hz high-pass, like a driven amplifier.",
            new EffectParameter[] { Par("drive", "Drive", 0, 36, 15, "dB"), Par("tone", "Tone", 800, 12000, 4000, "Hz", 0, true), Par("out", "Output", -36, 0, -6, "dB") },
            (s, ch, rate, p) =>
            {
                PerChannel(s, ch, _ =>
                {
                    var hp = new Biquad(BiquadKind.HighPass, 150, 0.707, 0, rate);
                    return hp.Process;
                });
                Shaper(s, ch, rate, p("drive"), p("tone"), 1, p("out"), x => x >= 0 ? 1 - MathF.Exp(-x) : -0.8f * (1 - MathF.Exp(x / 0.8f)));
            },
            ("Warm", new[] { 9.0, 5000, -4 }), ("Screaming", new[] { 30.0, 3000, -10 })),
        E("bitcrusher", "Bitcrusher", EffectCategory.Distortion, EffectVisual.Shape, "Fewer bits make the level steps coarse; downsampling holds each sample for several, adding aliasing.",
            new EffectParameter[] { Par("bits", "Bits", 1, 16, 6, "", 0), Par("down", "Downsample", 1, 32, 4, "×", 0), Par("mix", "Wet / dry", 0, 100, 100, "%", 0) },
            (s, ch, rate, p) => Crush(s, ch, (int)p("bits"), (int)p("down"), p("mix") / 100),
            ("8-bit console", new[] { 8.0, 3, 100 }), ("Broken", new[] { 3.0, 12, 100 })),

        // ---------------------------------------------------------------- restoration
        E("noisereduction", "Noise Reduction", EffectCategory.Restoration, EffectVisual.Spectrum,
            "Spectral gating. The noise profile (per-frequency mean and spread) is taken automatically from the quietest tenth of the processed audio, so include some noise-only audio in the selection.",
            new EffectParameter[] { Par("reduction", "Reduction", 0, 48, 12, "dB"), Par("sensitivity", "Threshold", 0, 6, 3, "σ above noise", 1), Par("smoothing", "Smoothing", 0, 0.95, 0.6, "", 2) },
            NoiseReduction,
            ("Light", new[] { 6.0, 2, 0.7 }), ("Strong", new[] { 24.0, 4, 0.5 })),
        E("noisegate", "Noise Gate", EffectCategory.Restoration, EffectVisual.Transfer, "Silences the hiss between sounds: closes below the threshold, opens quickly on sound.",
            GateParams(-50, 0.5, 80, 150, 80),
            (s, ch, rate, p) => Gate(s, ch, rate, p),
            ("Hiss between sounds", new[] { -55.0, 0.5, 100, 200, 90 })),
        E("declick", "Click Removal", EffectCategory.Restoration, EffectVisual.Waveform,
            "Finds short spikes far above the local level and redraws them by interpolating across them.",
            new EffectParameter[] { Par("threshold", "Threshold", 3, 30, 8, "× local level"), Par("width", "Max click width", 0.1, 5, 1, "ms", 2) },
            Declick,
            ("Vinyl", new[] { 6.0, 2.0 })),
        E("hum", "Hum Reduction", EffectCategory.Restoration, EffectVisual.FrequencyResponse, "Notches out mains hum (50 or 60 Hz) and its harmonics.",
            new EffectParameter[] { Par("freq", "Mains frequency", 40, 70, 50, "Hz", 1), Par("harmonics", "Harmonics", 1, 10, 4, "", 0), Par("q", "Q", 5, 60, 25, "", 0) },
            (s, ch, rate, p) => PerChannel(s, ch, _ =>
            {
                var notches = Enumerable.Range(1, (int)p("harmonics")).Select(h => h * p("freq")).Where(f => f < rate / 2.0)
                    .Select(f => new Biquad(BiquadKind.Notch, f, p("q"), 0, rate)).ToArray();
                return x =>
                {
                    foreach (var n in notches)
                    {
                        x = n.Process(x);
                    }

                    return x;
                };
            }),
            ("Europe (50 Hz)", new[] { 50.0, 5, 25 }), ("America (60 Hz)", new[] { 60.0, 5, 25 })),

        // ---------------------------------------------------------------- creative
        E("widen", "Stereo Widening", EffectCategory.Creative, EffectVisual.Stereo, "Raises the difference between the sides (mid/side). Mono sounds have no sides and are unchanged.",
            new EffectParameter[] { Par("width", "Width", 100, 250, 150, "%", 0) },
            (s, ch, rate, p) => Width(s, ch, p("width") / 100),
            ("Wide", new[] { 180.0 })),
        E("narrow", "Stereo Narrowing", EffectCategory.Creative, EffectVisual.Stereo, "Lowers the difference between the sides; 100 % makes it mono on both sides.",
            new EffectParameter[] { Par("amount", "Narrowing", 0, 100, 50, "%", 0) },
            (s, ch, rate, p) => Width(s, ch, 1 - (p("amount") / 100)),
            ("Almost mono", new[] { 85.0 })),
        E("reversereverb", "Reverse Reverb", EffectCategory.Creative, EffectVisual.Waveform, "The reverb tail swells in before the sound: reverse, reverb, reverse back.",
            new EffectParameter[] { Par("size", "Room size", 0, 100, 70, "%", 0), Par("decay", "Decay (RT60)", 0.2, 10, 2.5, "s", 1, true), Par("mix", "Wet / dry", 0, 100, 50, "%", 0) },
            (s, ch, rate, p) =>
            {
                var wet = (float[])s.Clone();
                ReverseFrames(wet, ch);
                Reverb(wet, ch, rate, p("size"), p("decay"), 30, 0, 1, 1);
                ReverseFrames(wet, ch);
                double mix = p("mix") / 100;
                for (int i = 0; i < s.Length; i++)
                {
                    s[i] = Mix(s[i], wet[i], mix);
                }
            },
            ("Ghostly", new[] { 90.0, 5.0, 60 })),
        E("pitch", "Pitch Shifting", EffectCategory.Creative, EffectVisual.Spectrum, "Changes the pitch and keeps the length (time stretch, then resample).",
            new EffectParameter[] { Par("semitones", "Pitch", -24, 24, -5, "semitones", 1) },
            (s, ch, rate, p) =>
            {
                var shifted = TimePitch.PitchShift(s, ch, rate, p("semitones"));
                Array.Copy(shifted, s, s.Length);
            },
            ("Octave down", new[] { -12.0 }), ("Octave up", new[] { 12.0 }), ("Monster", new[] { -7.0 })),
        E("freqshift", "Frequency Shifting", EffectCategory.Creative, EffectVisual.Spectrum,
            "Moves every frequency by the same number of Hz (single sideband), which breaks the harmonic relationships: metallic, robotic.",
            new EffectParameter[] { Par("shift", "Shift", -1000, 1000, 120, "Hz", 0), Par("mix", "Wet / dry", 0, 100, 100, "%", 0) },
            FrequencyShift,
            ("Robot", new[] { 60.0, 100 }), ("Alien", new[] { -300.0, 70 })),
        E("radio", "Radio", EffectCategory.Creative, EffectVisual.FrequencyResponse, "A small loudspeaker: band-limited and slightly overdriven.",
            new EffectParameter[] { Par("low", "Low cut", 100, 1500, 400, "Hz", 0, true), Par("high", "High cut", 1500, 8000, 3500, "Hz", 0, true), Par("drive", "Drive", 0, 24, 6, "dB"), Par("out", "Output", -24, 6, -2, "dB") },
            (s, ch, rate, p) => BandShaper(s, ch, rate, p("low"), p("high"), 2, p("drive"), p("out"), mulaw: false),
            ("AM radio", new[] { 500.0, 3000, 8, -3 }), ("Intercom", new[] { 700.0, 2500, 12, -5 })),
        E("telephone", "Telephone", EffectCategory.Creative, EffectVisual.FrequencyResponse, "The 300–3400 Hz telephone band with steep filters and G.711 μ-law 8-bit coding.",
            new EffectParameter[] { Par("low", "Low cut", 100, 1000, 300, "Hz", 0, true), Par("high", "High cut", 2000, 5000, 3400, "Hz", 0, true), Par("drive", "Drive", 0, 18, 3, "dB"), Par("mulaw", "μ-law coding (0 off, 1 on)", 0, 1, 1, "", 0) },
            (s, ch, rate, p) => BandShaper(s, ch, rate, p("low"), p("high"), 4, p("drive"), 0, p("mulaw") > 0.5),
            ("Old line", new[] { 400.0, 2800, 8, 1 })),
        E("lofi", "Lo-Fi", EffectCategory.Creative, EffectVisual.Spectrum, "Fewer bits, a low sample rate, a dull top and tape wow.",
            new EffectParameter[] { Par("bits", "Bits", 4, 16, 10, "", 0), Par("rate", "Sample rate", 2000, 22050, 11025, "Hz", 0, true), Par("tone", "Tone", 1000, 12000, 5000, "Hz", 0, true), Par("wow", "Wow", 0, 3, 0.6, "ms", 2) },
            (s, ch, rate, p) =>
            {
                if (p("wow") > 0)
                {
                    Modulated(s, ch, rate, 0.5, p("wow"), 0.05, 1, 0, 1, sameSides: true);
                }

                Crush(s, ch, (int)p("bits"), Math.Max(1, (int)Math.Round(rate / p("rate"))), 1);
                Cascade(s, ch, rate, BiquadKind.LowPass, p("tone"), 0.707, 2);
            },
            ("Cassette", new[] { 12.0, 16000, 7000, 1.2 }), ("Old sampler", new[] { 8.0, 8000, 3500, 0 })),
        E("underwater", "Underwater", EffectCategory.Creative, EffectVisual.FrequencyResponse, "Steep low-pass with a slow pitch wobble, like hearing through water.",
            new EffectParameter[] { Par("cutoff", "Cutoff", 150, 3000, 500, "Hz", 0, true), Par("wobble", "Wobble", 0, 3, 1, "ms", 2), Par("rate", "Wobble rate", 0.1, 3, 0.5, "Hz", 2) },
            (s, ch, rate, p) =>
            {
                Cascade(s, ch, rate, BiquadKind.LowPass, p("cutoff"), 0.9, 3);
                if (p("wobble") > 0)
                {
                    Modulated(s, ch, rate, p("rate"), p("wobble"), 0.05, 1, 0, 1, sameSides: true);
                }
            },
            ("Deep", new[] { 300.0, 2.0, 0.3 })),
        E("metallic", "Metallic Resonance", EffectCategory.Creative, EffectVisual.FrequencyResponse, "Two tuned feedback combs ring at a frequency and an inharmonic partial, like a pipe or a metal tank.",
            new EffectParameter[]
            {
                Par("freq", "Resonance", 40, 2000, 220, "Hz", 0, true), Par("feedback", "Ring", 0, 0.98, 0.9, "", 2), Par("damping", "Damping", 0, 0.9, 0.2, "", 2),
                Par("ratio", "Second partial", 1, 4, 1.414, "×", 3), Par("mix", "Wet / dry", 0, 100, 40, "%", 0),
            },
            Metallic,
            ("Pipe", new[] { 180.0, 0.93, 0.25, 2.76, 45 }), ("Tank", new[] { 90.0, 0.96, 0.4, 1.414, 50 })),
    };

    // ======================================================================== parameter groups

    private static readonly int[] GraphicBands = { 31, 63, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    private static EffectParameter[] FilterParams(double freq) => new EffectParameter[]
    {
        Par("freq", "Cutoff", 20, 20000, freq, "Hz", 0, true), Par("q", "Resonance (Q)", 0.3, 10, 0.707, "", 3, true), Par("stages", "Steepness", 1, 4, 1, "× 12 dB/oct", 0),
    };

    private static EffectParameter[] GateParams(double threshold, double attack, double hold, double release, double range) => new EffectParameter[]
    {
        Par("threshold", "Threshold", -90, 0, threshold, "dB"), Par("attack", "Attack", 0.1, 100, attack, "ms", 1, true), Par("hold", "Hold", 0, 1000, hold, "ms", 0),
        Par("release", "Release", 5, 2000, release, "ms", 0, true), Par("range", "Range", 0, 100, range, "dB", 0),
    };

    private static EffectParameter[] ReverbParams() => new EffectParameter[]
    {
        Par("size", "Room size", 0, 100, 50, "%", 0), Par("decay", "Decay (RT60)", 0.1, 10, 1.5, "s", 2, true), Par("damping", "Damping", 0, 100, 40, "%", 0),
        Par("predelay", "Pre-delay", 0, 200, 10, "ms", 0), Par("mix", "Wet / dry", 0, 100, 30, "%", 0), Par("width", "Stereo width", 0, 100, 100, "%", 0),
    };

    // ======================================================================== processing

    private static void Scale(float[] s, double gain)
    {
        float g = (float)gain;
        for (int i = 0; i < s.Length; i++)
        {
            s[i] *= g;
        }
    }

    private static void ReverseFrames(float[] s, int ch)
    {
        int frames = s.Length / ch;
        for (int a = 0, b = frames - 1; a < b; a++, b--)
        {
            for (int c = 0; c < ch; c++)
            {
                (s[(a * ch) + c], s[(b * ch) + c]) = (s[(b * ch) + c], s[(a * ch) + c]);
            }
        }
    }

    /// <summary>Static compressor curve with a soft knee: the gain change in dB for an input level in dB.</summary>
    public static double CompressorCurve(double level, double threshold, double ratio, double knee)
    {
        double over = level - threshold;
        if (knee > 0 && Math.Abs(over) * 2 <= knee)
        {
            double t = over + (knee / 2);
            return ((1 / ratio) - 1) * t * t / (2 * knee);
        }

        return over > 0 ? over * ((1 / ratio) - 1) : 0;
    }

    /// <summary>
    /// Feed-forward dynamics: stereo-linked peak level → <paramref name="curve"/> (gain change in dB) → smoothed with attack
    /// and release. Attack applies when the gain falls (compressor) or, with <paramref name="opens"/>, when it rises (expander).
    /// </summary>
    private static void Dynamics(float[] s, int ch, int rate, double attackMs, double releaseMs, double makeupDb, Func<double, double, double> curve, bool opens = false)
    {
        double ac = Math.Exp(-1 / Math.Max(1, attackMs * rate / 1000));
        double rc = Math.Exp(-1 / Math.Max(1, releaseMs * rate / 1000));
        double gr = 0;
        int frames = s.Length / ch;
        for (int f = 0; f < frames; f++)
        {
            float peak = 0;
            for (int c = 0; c < ch; c++)
            {
                peak = Math.Max(peak, Math.Abs(s[(f * ch) + c]));
            }

            double target = curve(GainToDb(peak), gr);
            bool attack = opens ? target > gr : target < gr;
            double k = attack ? ac : rc;
            gr = (k * gr) + ((1 - k) * target);
            float g = (float)DbToGain(gr + makeupDb);
            for (int c = 0; c < ch; c++)
            {
                s[(f * ch) + c] *= g;
            }
        }
    }

    private static void Gate(float[] s, int ch, int rate, Func<string, double> p)
    {
        double threshold = DbToGain(p("threshold"));
        double floorDb = -p("range");
        int hold = (int)(p("hold") * rate / 1000);
        double ac = Math.Exp(-1 / Math.Max(1, p("attack") * rate / 1000));
        double rc = Math.Exp(-1 / Math.Max(1, p("release") * rate / 1000));
        double envDecay = Math.Exp(-1 / (0.01 * rate));
        double env = 0, gr = floorDb;
        int held = 0;
        int frames = s.Length / ch;
        for (int f = 0; f < frames; f++)
        {
            float peak = 0;
            for (int c = 0; c < ch; c++)
            {
                peak = Math.Max(peak, Math.Abs(s[(f * ch) + c]));
            }

            env = Math.Max(peak, env * envDecay);
            if (env >= threshold)
            {
                held = hold;
            }
            else if (held > 0)
            {
                held--;
            }

            double target = env >= threshold || held > 0 ? 0 : floorDb;
            double k = target > gr ? ac : rc;
            gr = (k * gr) + ((1 - k) * target);
            float g = (float)DbToGain(gr);
            for (int c = 0; c < ch; c++)
            {
                s[(f * ch) + c] *= g;
            }
        }
    }

    /// <summary>Look-ahead brick-wall limiter: no output sample exceeds <paramref name="ceiling"/>.</summary>
    private static void Limiter(float[] s, int ch, int rate, double ceiling, double inputGain, double releaseMs)
    {
        int frames = s.Length / ch;
        int look = Math.Max(1, rate / 200); // 5 ms
        var need = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            double peak = 0;
            for (int c = 0; c < ch; c++)
            {
                peak = Math.Max(peak, Math.Abs(s[(f * ch) + c] * inputGain));
            }

            need[f] = peak > ceiling ? ceiling / peak : 1;
        }

        // Minimum over the next `look` frames (monotonic deque), so the gain is down before the peak.
        var gain = new double[frames];
        var deque = new LinkedList<int>();
        for (int f = frames - 1; f >= 0; f--)
        {
            while (deque.Count > 0 && need[deque.Last!.Value] >= need[f])
            {
                deque.RemoveLast();
            }

            deque.AddLast(f);
            while (deque.First!.Value > f + look)
            {
                deque.RemoveFirst();
            }

            gain[f] = need[deque.First.Value];
        }

        // Release: rise slowly; attack: a backward pass ramps down ahead of each dip. Both only ever lower the gain.
        double rc = Math.Exp(-1 / Math.Max(1, releaseMs * rate / 1000));
        for (int f = 1; f < frames; f++)
        {
            if (gain[f] > gain[f - 1])
            {
                gain[f] = Math.Min(gain[f], gain[f - 1] + ((1 - rc) * (gain[f] - gain[f - 1])));
            }
        }

        double step = 1.0 / look;
        for (int f = frames - 2; f >= 0; f--)
        {
            gain[f] = Math.Min(gain[f], gain[f + 1] + step);
        }

        for (int f = 0; f < frames; f++)
        {
            for (int c = 0; c < ch; c++)
            {
                int i = (f * ch) + c;
                s[i] = (float)Math.Clamp(s[i] * inputGain * gain[f], -ceiling, ceiling);
            }
        }
    }

    private static void Echo(float[] s, int ch, int rate, Func<string, double> p)
    {
        var dry = (float[])s.Clone();
        int frames = s.Length / ch;
        int d = Math.Max(1, (int)(p("delay") * rate / 1000));
        int repeats = (int)p("repeats");
        double spread = p("spread") / 100, mix = p("mix") / 100;
        var wet = new float[s.Length];
        for (int k = 1; k <= repeats; k++)
        {
            int offset = k * d;
            if (offset >= frames)
            {
                break;
            }

            double g = p("gain") * Math.Pow(p("feedback"), k - 1);
            double pan = ch == 2 ? (k % 2 == 1 ? -spread : spread) : 0;
            double gl = g * Math.Min(1, 1 - pan), gr = g * Math.Min(1, 1 + pan);
            for (int f = offset; f < frames; f++)
            {
                for (int c = 0; c < ch; c++)
                {
                    wet[(f * ch) + c] += (float)(dry[((f - offset) * ch) + c] * (c == 0 ? gl : gr));
                }
            }
        }

        for (int i = 0; i < s.Length; i++)
        {
            s[i] = Mix(dry[i], wet[i], mix);
        }
    }

    private static void Delay(float[] s, int ch, int rate, Func<string, double> p)
    {
        double ms = p("bpm") > 0 ? 60000 / p("bpm") * p("beats") : p("time");
        int dl = Math.Max(1, (int)(ms * rate / 1000));
        int dr = Math.Max(1, (int)((ms + p("offset")) * rate / 1000));
        float fb = (float)p("feedback"), wet = (float)p("wet"), dry = (float)p("dry");
        bool ping = p("pingpong") > 0.5 && ch == 2;
        var left = new DelayLine(dl);
        var right = new DelayLine(dr);
        int frames = s.Length / ch;
        for (int f = 0; f < frames; f++)
        {
            if (ch == 1)
            {
                float x = s[f];
                float y = left.Read(dl);
                left.Write(x + (y * fb));
                s[f] = (x * dry) + (y * wet);
                continue;
            }

            float xl = s[f * 2], xr = s[(f * 2) + 1];
            float yl = left.Read(dl), yr = right.Read(dr);
            if (ping)
            {
                left.Write(((xl + xr) * 0.5f) + (yr * fb)); // input enters left, then bounces
                right.Write(yl * fb);
            }
            else
            {
                left.Write(xl + (yl * fb));
                right.Write(xr + (yr * fb));
            }

            s[f * 2] = (xl * dry) + (yl * wet);
            s[(f * 2) + 1] = (xr * dry) + (yr * wet);
        }
    }

    private static readonly int[] CombTuning = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 };
    private static readonly int[] AllpassTuning = { 556, 441, 341, 225 };

    /// <summary>
    /// Freeverb topology (Jezar's public-domain design) with comb feedback set from the RT60: g = 10^(−3·delay/RT60).
    /// <paramref name="size"/> 0–100 scales the delay lengths 0.4×–2×.
    /// </summary>
    public static void Reverb(float[] s, int ch, int rate, double size, double decay, double damping, double predelayMs, double mix, double width)
    {
        int frames = s.Length / ch;
        double scale = rate / 44100.0 * (0.4 + (1.6 * size / 100));
        double damp = Math.Clamp(damping / 100, 0, 1) * 0.6;
        var sides = new ReverbSide[2];
        for (int side = 0; side < 2; side++)
        {
            int spread = side * 23;
            sides[side] = new ReverbSide(
                CombTuning.Select(t => Math.Max(2, (int)((t + spread) * scale))).ToArray(),
                AllpassTuning.Select(t => Math.Max(2, (int)((t + spread) * rate / 44100.0))).ToArray(),
                rate, decay, damp);
        }

        int pre = (int)(predelayMs * rate / 1000);
        var preLine = new DelayLine(pre + 1);
        float w1 = (float)((width / 2) + 0.5), w2 = (float)((1 - width) / 2);
        for (int f = 0; f < frames; f++)
        {
            float input = 0;
            for (int c = 0; c < ch; c++)
            {
                input += s[(f * ch) + c];
            }

            input /= ch;
            if (pre > 0)
            {
                preLine.Write(input);
                input = preLine.Read(pre);
            }

            input *= 0.045f;
            float l = sides[0].Process(input), r = sides[1].Process(input);
            float wl = (l * w1) + (r * w2), wr = (r * w1) + (l * w2);
            if (ch == 1)
            {
                s[f] = Mix(s[f], (wl + wr) * 0.5f, mix);
            }
            else
            {
                s[f * 2] = Mix(s[f * 2], wl, mix);
                s[(f * 2) + 1] = Mix(s[(f * 2) + 1], wr, mix);
            }
        }
    }

    private sealed class ReverbSide
    {
        private readonly float[][] _combs;
        private readonly int[] _combIndex;
        private readonly float[] _combFeedback;
        private readonly float[] _combStore;
        private readonly float[][] _allpasses;
        private readonly int[] _allpassIndex;
        private readonly float _damp;

        public ReverbSide(int[] combs, int[] allpasses, int rate, double rt60, double damp)
        {
            _combs = combs.Select(n => new float[n]).ToArray();
            _combIndex = new int[combs.Length];
            _combStore = new float[combs.Length];
            _combFeedback = combs.Select(n => (float)Math.Min(0.995, Math.Pow(10, -3.0 * n / rate / Math.Max(0.05, rt60)))).ToArray();
            _allpasses = allpasses.Select(n => new float[n]).ToArray();
            _allpassIndex = new int[allpasses.Length];
            _damp = (float)damp;
        }

        public float Process(float input)
        {
            float output = 0;
            for (int i = 0; i < _combs.Length; i++)
            {
                var buf = _combs[i];
                float y = buf[_combIndex[i]];
                _combStore[i] = (y * (1 - _damp)) + (_combStore[i] * _damp);
                buf[_combIndex[i]] = input + (_combStore[i] * _combFeedback[i]);
                _combIndex[i] = (_combIndex[i] + 1) % buf.Length;
                output += y;
            }

            for (int i = 0; i < _allpasses.Length; i++)
            {
                var buf = _allpasses[i];
                float b = buf[_allpassIndex[i]];
                buf[_allpassIndex[i]] = output + (b * 0.5f);
                output = b - output;
                _allpassIndex[i] = (_allpassIndex[i] + 1) % buf.Length;
            }

            return output;
        }
    }

    /// <summary>Chorus, flanger and vibrato: delays swept by a sine LFO, read with interpolation.</summary>
    private static void Modulated(float[] s, int ch, int rate, double lfoHz, double depthMs, double baseMs, int voices, double feedback, double mix, bool sameSides = false)
    {
        int frames = s.Length / ch;
        double baseSamples = Math.Max(1, baseMs * rate / 1000);
        double depth = depthMs * rate / 1000;
        for (int c = 0; c < ch; c++)
        {
            var line = new DelayLine((int)(baseSamples + depth) + 4);
            double sidePhase = sameSides ? 0 : c * Math.PI / 2;
            float fb = (float)feedback;
            float last = 0;
            for (int f = 0; f < frames; f++)
            {
                int i = (f * ch) + c;
                float x = s[i];
                line.Write(x + (last * fb));
                float wet = 0;
                for (int v = 0; v < voices; v++)
                {
                    double phase = (2 * Math.PI * lfoHz * f / rate) + (v * 2 * Math.PI / voices) + sidePhase;
                    wet += line.Read(baseSamples + (depth * (1 + Math.Sin(phase)) / 2));
                }

                wet /= voices;
                last = wet;
                s[i] = Mix(x, wet, mix);
            }
        }
    }

    private static void Phaser(float[] s, int ch, int rate, Func<string, double> p)
    {
        int stages = (int)p("stages");
        double baseHz = p("base"), octaves = 4 * p("depth") / 100, lfo = p("rate"), mix = p("mix") / 100;
        float fb = (float)p("feedback");
        int frames = s.Length / ch;
        for (int c = 0; c < ch; c++)
        {
            var z = new float[stages];
            float last = 0;
            for (int f = 0; f < frames; f++)
            {
                int i = (f * ch) + c;
                double sweep = (1 + Math.Sin((2 * Math.PI * lfo * f / rate) + (c * Math.PI / 2))) / 2;
                double hz = Math.Min(baseHz * Math.Pow(2, octaves * sweep), rate * 0.45);
                double t = Math.Tan(Math.PI * hz / rate);
                float a = (float)((t - 1) / (t + 1));
                float y = s[i] + (last * fb);
                for (int k = 0; k < stages; k++)
                {
                    float o = (a * y) + z[k];
                    z[k] = y - (a * o);
                    y = o;
                }

                last = y;
                s[i] = Mix(s[i], y, mix);
            }
        }
    }

    private static void Tremolo(float[] s, int ch, int rate, Func<string, double> p)
    {
        double hz = p("rate"), depth = p("depth") / 100;
        int shape = (int)Math.Round(p("shape"));
        int frames = s.Length / ch;
        for (int f = 0; f < frames; f++)
        {
            double phase = (hz * f / rate) % 1;
            double lfo = shape switch
            {
                1 => 1 - Math.Abs((2 * phase) - 1),
                2 => Math.Clamp(0.5 + (4 * Math.Sin(2 * Math.PI * phase)), 0, 1), // a square with softened edges (no clicks)
                _ => (1 + Math.Sin(2 * Math.PI * phase)) / 2,
            };
            float g = (float)(1 - (depth * (1 - lfo)));
            for (int c = 0; c < ch; c++)
            {
                s[(f * ch) + c] *= g;
            }
        }
    }

    private static void Cascade(float[] s, int ch, int rate, BiquadKind kind, double freq, double q, int stages) =>
        PerChannel(s, ch, _ =>
        {
            var filters = Enumerable.Range(0, Math.Max(1, stages)).Select(_ => new Biquad(kind, freq, q, 0, rate)).ToArray();
            return x =>
            {
                foreach (var b in filters)
                {
                    x = b.Process(x);
                }

                return x;
            };
        });

    /// <summary>Gain, a waveshaper, an optional tone low-pass, output level and wet/dry.</summary>
    private static void Shaper(float[] s, int ch, int rate, double driveDb, double toneHz, double mix, double outDb, Func<float, float> shape)
    {
        float drive = (float)DbToGain(driveDb), output = (float)DbToGain(outDb);
        PerChannel(s, ch, _ =>
        {
            var tone = toneHz > 0 ? new Biquad(BiquadKind.LowPass, toneHz, 0.707, 0, rate) : null;
            return x =>
            {
                float y = shape(x * drive);
                if (tone is not null)
                {
                    y = tone.Process(y);
                }

                return Mix(x, y * output, mix);
            };
        });
    }

    private static void Crush(float[] s, int ch, int bits, int down, double mix)
    {
        double levels = Math.Pow(2, bits - 1);
        int frames = s.Length / ch;
        var held = new float[ch];
        for (int f = 0; f < frames; f++)
        {
            for (int c = 0; c < ch; c++)
            {
                int i = (f * ch) + c;
                if (f % down == 0)
                {
                    held[c] = (float)(Math.Round(s[i] * levels) / levels);
                }

                s[i] = Mix(s[i], held[c], mix);
            }
        }
    }

    private static void BandShaper(float[] s, int ch, int rate, double low, double high, int stages, double driveDb, double outDb, bool mulaw)
    {
        Cascade(s, ch, rate, BiquadKind.HighPass, low, 0.707, stages);
        Cascade(s, ch, rate, BiquadKind.LowPass, high, 0.707, stages);
        float drive = (float)DbToGain(driveDb), norm = MathF.Tanh(drive), output = (float)DbToGain(outDb);
        const double Mu = 255;
        for (int i = 0; i < s.Length; i++)
        {
            float y = MathF.Tanh(s[i] * drive) / norm;
            if (mulaw)
            {
                // G.711: compand, quantise to 8 bits, expand.
                double c = Math.Sign(y) * Math.Log(1 + (Mu * Math.Abs(y))) / Math.Log(1 + Mu);
                c = Math.Round(c * 127) / 127;
                y = (float)(Math.Sign(c) * (Math.Pow(1 + Mu, Math.Abs(c)) - 1) / Mu);
            }

            s[i] = y * output;
        }
    }

    private static void Width(float[] s, int ch, double width)
    {
        if (ch != 2)
        {
            return;
        }

        for (int i = 0; i + 1 < s.Length; i += 2)
        {
            float m = (s[i] + s[i + 1]) * 0.5f, d = (float)((s[i] - s[i + 1]) * 0.5f * width);
            s[i] = m + d;
            s[i + 1] = m - d;
        }
    }

    private static void NoiseReduction(float[] s, int ch, int rate, Func<string, double> p)
    {
        const int Size = 2048;
        double floor = DbToGain(-p("reduction")), sensitivity = p("sensitivity"), smoothing = p("smoothing");
        for (int c = 0; c < ch; c++)
        {
            var x = Channel(s, ch, c);

            // Pass 1: the noise profile is the per-bin mean and spread of the magnitude over the quietest 10 % of frames.
            var frames = new List<(double Energy, double[] Mag)>();
            Stft(x, Size, (re, im, _) =>
            {
                var mag = new double[(Size / 2) + 1];
                double e = 0;
                for (int k = 0; k < mag.Length; k++)
                {
                    mag[k] = Math.Sqrt((re[k] * re[k]) + (im[k] * im[k]));
                    e += mag[k] * mag[k];
                }

                frames.Add((e, mag));
            });
            var quiet = frames.OrderBy(t => t.Energy).Take(Math.Max(1, frames.Count / 10)).ToList();
            var threshold = new double[(Size / 2) + 1];
            for (int k = 0; k < threshold.Length; k++)
            {
                double mean = quiet.Average(q => q.Mag[k]);
                double spread = Math.Sqrt(quiet.Average(q => (q.Mag[k] - mean) * (q.Mag[k] - mean)));
                threshold[k] = mean + (sensitivity * spread);
            }

            // Pass 2: bins under the threshold are turned down to the floor; gains are smoothed over time and across
            // neighbouring bins so isolated noise peaks do not "twinkle" (musical noise).
            var gains = Enumerable.Repeat(1.0, threshold.Length).ToArray();
            var target = new double[threshold.Length];
            var y = Stft(x, Size, (re, im, _) =>
            {
                for (int k = 0; k < threshold.Length; k++)
                {
                    target[k] = Math.Sqrt((re[k] * re[k]) + (im[k] * im[k])) > threshold[k] ? 1 : floor;
                }

                for (int k = 0; k < threshold.Length; k++)
                {
                    double t = (target[Math.Max(0, k - 1)] + target[k] + target[Math.Min(threshold.Length - 1, k + 1)]) / 3;
                    gains[k] = t > gains[k] ? t : (gains[k] * smoothing) + (t * (1 - smoothing));
                    re[k] *= gains[k];
                    im[k] *= gains[k];
                    if (k > 0 && k < Size / 2)
                    {
                        re[Size - k] *= gains[k];
                        im[Size - k] *= gains[k];
                    }
                }
            });
            SetChannel(s, ch, c, y);
        }
    }

    private static void Declick(float[] s, int ch, int rate, Func<string, double> p)
    {
        double threshold = p("threshold");
        int maxWidth = Math.Max(1, (int)(p("width") * rate / 1000));
        int window = Math.Max(8, rate / 100);
        for (int c = 0; c < ch; c++)
        {
            var x = Channel(s, ch, c);
            int n = x.Length;
            var d = new double[n];
            for (int i = 1; i + 1 < n; i++)
            {
                d[i] = Math.Abs(x[i] - ((x[i - 1] + x[i + 1]) / 2));
            }

            // Running mean of |d| over ±window as the local level.
            var prefix = new double[n + 1];
            for (int i = 0; i < n; i++)
            {
                prefix[i + 1] = prefix[i] + d[i];
            }

            int idx = 1;
            while (idx + 1 < n)
            {
                int a = Math.Max(0, idx - window), b = Math.Min(n, idx + window);
                double local = (prefix[b] - prefix[a]) / (b - a);
                if (d[idx] > threshold * Math.Max(local, 1e-5))
                {
                    int start = idx, end = idx;
                    while (end + 1 < n - 1 && end - start < maxWidth && d[end + 1] > threshold * Math.Max(local, 1e-5) * 0.5)
                    {
                        end++;
                    }

                    if (end - start < maxWidth)
                    {
                        float left = x[Math.Max(0, start - 1)], right = x[Math.Min(n - 1, end + 1)];
                        int span = end - start + 2;
                        for (int k = start; k <= end; k++)
                        {
                            x[k] = left + ((right - left) * (k - start + 1) / span);
                        }
                    }

                    idx = end + 2;
                    continue;
                }

                idx++;
            }

            SetChannel(s, ch, c, x);
        }
    }

    private static void FrequencyShift(float[] s, int ch, int rate, Func<string, double> p)
    {
        const int Size = 2048;
        int hop = Size / 4;
        double shift = p("shift"), mix = p("mix") / 100;
        var window = new double[Size];
        for (int i = 0; i < Size; i++)
        {
            window[i] = 0.5 - (0.5 * Math.Cos(2 * Math.PI * i / Size));
        }

        for (int c = 0; c < ch; c++)
        {
            var x = Channel(s, ch, c);
            var output = new double[x.Length];
            var norm = new double[x.Length];
            var re = new double[Size];
            var im = new double[Size];
            for (int start = -Size + hop; start < x.Length; start += hop)
            {
                for (int i = 0; i < Size; i++)
                {
                    int n = start + i;
                    re[i] = n >= 0 && n < x.Length ? x[n] * window[i] : 0;
                    im[i] = 0;
                }

                // Analytic signal of the frame: drop the negative frequencies, double the positive ones.
                Fft.Transform(re, im, inverse: false);
                for (int k = 1; k < Size / 2; k++)
                {
                    re[k] *= 2;
                    im[k] *= 2;
                }

                for (int k = (Size / 2) + 1; k < Size; k++)
                {
                    re[k] = im[k] = 0;
                }

                Fft.Transform(re, im, inverse: true);
                for (int i = 0; i < Size; i++)
                {
                    int n = start + i;
                    if (n < 0 || n >= x.Length)
                    {
                        continue;
                    }

                    double phase = 2 * Math.PI * shift * n / rate;
                    output[n] += ((re[i] * Math.Cos(phase)) - (im[i] * Math.Sin(phase))) * window[i];
                    norm[n] += window[i] * window[i];
                }
            }

            for (int n = 0; n < x.Length; n++)
            {
                float y = norm[n] > 1e-6 ? (float)(output[n] / norm[n]) : 0;
                x[n] = Mix(x[n], y, mix);
            }

            SetChannel(s, ch, c, x);
        }
    }

    private static void Metallic(float[] s, int ch, int rate, Func<string, double> p)
    {
        double f1 = p("freq"), f2 = p("freq") * p("ratio");
        float fb = (float)p("feedback"), damp = (float)p("damping");
        double mix = p("mix") / 100;
        PerChannel(s, ch, _ =>
        {
            var combs = new[] { f1, f2 }.Select(f => (Line: new DelayLine((int)(rate / f) + 2), Delay: rate / f, Store: new float[1])).ToArray();
            return x =>
            {
                float wet = 0;
                foreach (var (line, delay, store) in combs)
                {
                    float y = line.Read(delay);
                    store[0] = (y * (1 - damp)) + (store[0] * damp);
                    line.Write((x * 0.2f) + (store[0] * fb));
                    wet += y;
                }

                return Mix(x, wet * 0.5f, mix);
            };
        });
    }
}
