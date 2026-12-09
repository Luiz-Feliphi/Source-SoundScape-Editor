using System.Globalization;

namespace SoundscapeTool.Audio.Dsp;

/// <summary>One processor of a preset: its type (<c>RVA</c>, <c>DLY</c>, …) and up to 16 parameters.</summary>
public sealed record DspProcessorSpec(string Type, IReadOnlyList<double> Params)
{
    public double Get(int index) => index < Params.Count ? Params[index] : 0;
}

/// <summary>A room preset of <c>scripts/dsp_presets.txt</c> (<c>pset_t</c> of the engine).</summary>
public sealed record DspPreset(
    int Id, string Config, double MixMin, double MixMax, double Duration, double Fade, double DbMin, double DbMixDrop,
    IReadOnlyList<DspProcessorSpec> Processors);

/// <summary>
/// The presets of a game's <c>scripts/dsp_presets.txt</c>, parsed like <c>DSP_LoadPresetFile</c>: <c>//</c> comments are
/// removed, each preset is <c>{ id config mixMin mixMax duration fade dbMin dbMixDrop { PROC p0 … p15 } … }</c>.
/// </summary>
public sealed class DspPresetFile
{
    private readonly Dictionary<int, DspPreset> _presets = new();

    /// <summary>The engine's <c>g_cpsettemplates</c>: the number of presets in the file; ids at or above it are ignored.</summary>
    public int Count { get; private set; }

    public IReadOnlyDictionary<int, DspPreset> Presets => _presets;

    public DspPreset? Find(int id)
    {
        lock (_presets)
        {
            return _presets.GetValueOrDefault(id);
        }
    }

    /// <summary>Replaces a template in place, as the automatic room detector does with slots 60–99 (<c>g_psettemplates[ipreset]</c>).</summary>
    public void Set(DspPreset preset)
    {
        lock (_presets)
        {
            if (!_presets.ContainsKey(preset.Id))
            {
                Count = Math.Max(Count, preset.Id + 1);
            }

            _presets[preset.Id] = preset;
        }
    }

    public static DspPresetFile Parse(string text)
    {
        var file = new DspPresetFile();
        var tokens = Tokenize(text);
        int i = 0;
        while (i < tokens.Count)
        {
            if (tokens[i] != "{")
            {
                i++;
                continue;
            }

            i++;
            int id = (int)Number(tokens, ref i);
            string config = tokens[i++];
            double mixMin = Number(tokens, ref i);
            double mixMax = Number(tokens, ref i);
            double duration = Number(tokens, ref i);
            double fade = Number(tokens, ref i);
            double dbMin = Number(tokens, ref i);
            double dbDrop = Number(tokens, ref i);

            var processors = new List<DspProcessorSpec>();
            while (i < tokens.Count && tokens[i] != "}")
            {
                if (tokens[i] != "{")
                {
                    i++;
                    continue;
                }

                i++;
                string type = tokens[i++];
                var values = new List<double>();
                while (i < tokens.Count && tokens[i] != "}")
                {
                    values.Add(Number(tokens, ref i));
                }

                i++; // the processor's "}"
                if (processors.Count < 5)
                {
                    processors.Add(new DspProcessorSpec(NormalizeType(type), values.Take(16).ToArray()));
                }
            }

            i++; // the preset's "}"
            file._presets[id] = new DspPreset(id, processors.Count == 1 ? "SIMPLE" : config.ToUpperInvariant(), mixMin, mixMax, duration, fade, dbMin, dbDrop, processors);
            file.Count++;
        }

        return file;
    }

    private static string NormalizeType(string type) => type switch
    {
        "0" => "NULL", "1" => "DLY", "2" => "RVA", "3" => "FLT", "4" => "CRS", "5" => "PTC", "6" => "ENV",
        "7" => "LFO", "8" => "EFO", "9" => "MDY", "10" => "DFR", "11" => "AMP",
        _ => type.ToUpperInvariant(),
    };

    /// <summary>Named values of <c>DSP_LookupStringToken</c> that appear in processor parameters.</summary>
    private static readonly Dictionary<string, double> Symbols = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LP"] = 0, ["HP"] = 1, ["BP"] = 2,
        ["LO"] = 0, ["MED"] = 1, ["HI"] = 2, ["VHI"] = 3,
        ["PLAIN"] = 0, ["ALLPASS"] = 1, ["LOWPASS"] = 2, ["DLINEAR"] = 3, ["FLINEAR"] = 4, ["LOWPASS_4TAP"] = 5, ["PLAIN_4TAP"] = 6,
        ["SIN"] = 0, ["TRI"] = 1, ["SQR"] = 2, ["SAW"] = 3, ["RND"] = 4, ["LOG_IN"] = 5, ["LOG_OUT"] = 6, ["LIN_IN"] = 7, ["LIN_OUT"] = 8,
        ["LIN"] = 0, ["EXP"] = 1,
        ["SIMPLE"] = 0, ["LINEAR"] = 1,
    };

    private static double Number(List<string> tokens, ref int i)
    {
        string token = tokens[i++];
        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            return value;
        }

        return Symbols.GetValueOrDefault(token);
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
            {
                line = line[..comment];
            }

            int start = -1;
            for (int k = 0; k <= line.Length; k++)
            {
                char c = k < line.Length ? line[k] : ' ';
                bool brace = c is '{' or '}';
                if (char.IsWhiteSpace(c) || brace)
                {
                    if (start >= 0)
                    {
                        tokens.Add(line[start..k]);
                        start = -1;
                    }

                    if (brace)
                    {
                        tokens.Add(c.ToString());
                    }
                }
                else if (start < 0)
                {
                    start = k;
                }
            }
        }

        return tokens;
    }
}
