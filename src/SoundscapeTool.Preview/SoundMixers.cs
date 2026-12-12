using System.Text;

namespace SoundscapeTool.Preview;

/// <summary>One row of <c>GROUPRULES</c>: every non-empty condition must match for a sound to join the group.</summary>
public sealed record MixGroupRule(
    string Group,
    int GroupId,
    string Directory,
    string? ClassName,
    int Channel,
    int SoundLevelMin,
    int SoundLevelMax,
    int Priority,
    bool IsDucked,
    bool CausesDucking,
    double DuckTargetPercent,
    double DuckerThreshold);

/// <summary>A named mixer: a volume for some of the mix groups (groups it does not list are "not set").</summary>
public sealed record SoundMixerDefinition(string Name, IReadOnlyDictionary<int, double> GroupVolumes);

/// <summary>
/// <c>scripts/soundmixers.txt</c> as the engine reads it (<c>MXR_LoadAllSoundMixers</c>, engine/audio/private/snd_dma.cpp of the
/// 2018 source): a <c>{ … }</c> block of group rules, eleven tokens each, then any number of <c>name { group value … }</c> mixers.
/// Tokens follow <c>COM_Parse</c>: <c>//</c> comments, quoted strings, and <c>{ } ( ) ' :</c> as one-character tokens.
/// </summary>
public sealed class SoundMixerFile
{
    /// <summary>CMXRGROUPRULESMAX, CMXRSOUNDMIXERSMAX, CMXRNAMEMAX − 1.</summary>
    public const int MaxRules = 80, MaxMixers = 32, MaxName = 31;

    public const int ChanStatic = 6;

    private SoundMixerFile(IReadOnlyList<MixGroupRule> rules, IReadOnlyList<SoundMixerDefinition> mixers, IReadOnlyList<string> warnings)
    {
        Rules = rules;
        Mixers = mixers;
        Warnings = warnings;
    }

    public IReadOnlyList<MixGroupRule> Rules { get; }

    public IReadOnlyList<SoundMixerDefinition> Mixers { get; }

    /// <summary>Entries the engine would mishandle (a mixer naming an unknown group writes outside its table there; skipped here).</summary>
    public IReadOnlyList<string> Warnings { get; }

    public string? GroupName(int id) => Rules.FirstOrDefault(r => r.GroupId == id)?.Group;

    public SoundMixerDefinition? Find(string? name) =>
        Mixers.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    public static SoundMixerFile Parse(string text)
    {
        var tokens = new Tokenizer(text);
        var rules = new List<MixGroupRule>();
        var mixers = new List<SoundMixerDefinition>();
        var warnings = new List<string>();
        var groupIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Skip to the first '{'.
        while (tokens.Next() is { } t && t != "{")
        {
        }

        while (tokens.Next() is { } first && first != "}" && rules.Count < MaxRules)
        {
            string group = Truncate(first);
            string dir = Truncate(tokens.Next() ?? string.Empty);
            string cls = tokens.Next() ?? string.Empty;
            int channel = ChannelFromName(tokens.Next());
            int slMin = IntOr(tokens.Next(), -1);
            int slMax = IntOr(tokens.Next(), -1);
            int priority = IntOr(tokens.Next(), 50);
            bool isDucked = IntOr(tokens.Next(), 0) != 0;
            bool causes = IntOr(tokens.Next(), 0) != 0;
            double duckPct = PercentOr(tokens.Next(), 0.5);
            double threshold = PercentOr(tokens.Next(), 0.5);

            // MXR_AssignGroupIds: one id per distinct group name, in order of first appearance.
            if (!groupIds.TryGetValue(group, out int id))
            {
                id = groupIds.Count;
                groupIds[group] = id;
            }

            rules.Add(new MixGroupRule(group, id, dir, cls.Length > 0 ? Truncate(cls) : null, channel, slMin, slMax, priority, isDucked, causes, duckPct, threshold));
        }

        while (mixers.Count < MaxMixers && tokens.Next() is { Length: > 0 } name)
        {
            var volumes = new Dictionary<int, double>();
            while (tokens.Next() is { } t && t != "}")
            {
                if (t == "{")
                {
                    continue;
                }

                string value = tokens.Next() ?? string.Empty;
                if (groupIds.TryGetValue(t, out int id))
                {
                    volumes[id] = EngineAtof(value);
                }
                else
                {
                    warnings.Add($"Mixer \"{name}\" sets unknown group \"{t}\".");
                }
            }

            mixers.Add(new SoundMixerDefinition(Truncate(name), volumes));
        }

        return new SoundMixerFile(rules, mixers, warnings);
    }

    /// <summary>
    /// <c>MXR_GetMixGroupFromSoundsource</c>: the ids of the first 8 rules the sound matches (a group can appear twice when two
    /// of its rows match). Name and class are case-insensitive substrings.
    /// </summary>
    public int[] Groups(string soundName, string? className, int channel, int soundLevel)
    {
        string name = soundName.Replace('\\', '/');
        var result = new List<int>(8);
        foreach (var rule in Rules)
        {
            bool match = (rule.Directory.Length == 0 || name.Contains(rule.Directory, StringComparison.OrdinalIgnoreCase)) &&
                (rule.ClassName is null || (className is not null && className.Contains(rule.ClassName, StringComparison.OrdinalIgnoreCase))) &&
                (rule.Channel < 0 || rule.Channel == channel) &&
                (rule.SoundLevelMin < 0 || soundLevel >= rule.SoundLevelMin) &&
                (rule.SoundLevelMax < 0 || soundLevel <= rule.SoundLevelMax);
            if (match)
            {
                result.Add(rule.GroupId);
                if (result.Count == 8)
                {
                    break;
                }
            }
        }

        return result.ToArray();
    }

    private static string Truncate(string s) => s.Length > MaxName ? s[..MaxName] : s;

    private static int ChannelFromName(string? token) => token?.ToUpperInvariant() switch
    {
        "CHAN_STATIC" => ChanStatic,
        "CHAN_WEAPON" => 1,
        "CHAN_VOICE" => 2,
        "CHAN_VOICE2" => 7,
        "CHAN_BODY" => 4,
        "CHAN_ITEM" => 3,
        null or "" => -1,
        _ => 0, // an unknown name leaves the field at 0 (CHAN_AUTO) in the engine's zeroed table
    };

    private static int IntOr(string? token, int fallback) => string.IsNullOrEmpty(token) ? fallback : EngineAtoi(token);

    private static double PercentOr(string? token, double fallback) => string.IsNullOrEmpty(token) ? fallback : EngineAtoi(token) / 100.0;

    /// <summary>C <c>atoi</c>: leading spaces, optional sign, digits; anything else stops it.</summary>
    private static int EngineAtoi(string s)
    {
        int i = 0, sign = 1;
        long value = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i]))
        {
            i++;
        }

        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
        {
            sign = s[i] == '-' ? -1 : 1;
            i++;
        }

        while (i < s.Length && s[i] is >= '0' and <= '9' && value < int.MaxValue)
        {
            value = (value * 10) + (s[i] - '0');
            i++;
        }

        return (int)(sign * value);
    }

    /// <summary>C <c>atof</c> on the longest numeric prefix.</summary>
    private static double EngineAtof(string s)
    {
        int end = 0;
        s = s.TrimStart();
        while (end < s.Length && (char.IsDigit(s[end]) || s[end] is '.' or '-' or '+' or 'e' or 'E'))
        {
            end++;
        }

        for (; end > 0; end--)
        {
            if (double.TryParse(s.AsSpan(0, end), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
            {
                return v;
            }
        }

        return 0;
    }

    private sealed class Tokenizer
    {
        private readonly string _text;
        private int _pos;

        public Tokenizer(string text) => _text = text;

        /// <summary>The next token, or null at the end of the text.</summary>
        public string? Next()
        {
            while (true)
            {
                while (_pos < _text.Length && _text[_pos] <= ' ')
                {
                    _pos++;
                }

                if (_pos >= _text.Length)
                {
                    return null;
                }

                if (_text[_pos] == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '/')
                {
                    while (_pos < _text.Length && _text[_pos] != '\n')
                    {
                        _pos++;
                    }

                    continue;
                }

                break;
            }

            char c = _text[_pos];
            if (c == '"')
            {
                int start = ++_pos;
                while (_pos < _text.Length && _text[_pos] != '"')
                {
                    _pos++;
                }

                string quoted = _text[start.._pos];
                _pos = Math.Min(_pos + 1, _text.Length);
                return quoted;
            }

            if (IsBreak(c))
            {
                _pos++;
                return c.ToString();
            }

            var sb = new StringBuilder();
            while (_pos < _text.Length && _text[_pos] > ' ' && !IsBreak(_text[_pos]))
            {
                sb.Append(_text[_pos++]);
            }

            return sb.ToString();
        }

        private static bool IsBreak(char c) => c is '{' or '}' or '(' or ')' or '\'' or ':';
    }
}

/// <summary>
/// The engine's current sound mixer and its ducker (<c>MXR_SetCurrentSoundMixer</c>, <c>MXR_GetVolFromMixGroup</c>,
/// <c>MXR_UpdateAllDuckerVolumes</c>). Not thread-safe: used from the preview's audio thread only.
/// </summary>
public sealed class SoundMixerState
{
    /// <summary>SND_DUCKER_UPDATETIME; snd_duckerattacktime and snd_duckerreleasetime defaults.</summary>
    public const double DuckerUpdateTime = 0.1, AttackTime = 0.5, ReleaseTime = 2.5;

    private readonly double[] _rampValue;
    private readonly double[] _targetValue;
    private readonly double[] _totalVolume;
    private double _lastDuckTime = double.NegativeInfinity;

    public SoundMixerState(SoundMixerFile file)
    {
        File = file;
        _rampValue = Enumerable.Repeat(1.0, file.Rules.Count).ToArray();
        _targetValue = Enumerable.Repeat(1.0, file.Rules.Count).ToArray();
        _totalVolume = new double[file.Rules.Count];
    }

    public SoundMixerFile File { get; }

    /// <summary>The mixer in use, or null when none was ever found (then every group plays at 1).</summary>
    public SoundMixerDefinition? Current { get; private set; }

    /// <summary>
    /// Run once per mix pass with <c>snd_soundmixer</c>. A name that matches no mixer leaves the previous one in place
    /// (the engine only switches when it finds the new name).
    /// </summary>
    /// <returns>False when <paramref name="name"/> is not a mixer of the file.</returns>
    public bool SetCurrent(string? name)
    {
        if (Current is not null && string.Equals(Current.Name, name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (File.Find(name) is { } mixer)
        {
            Current = mixer;
            return true;
        }

        return false;
    }

    /// <summary>The gain of a sound in <paramref name="groups"/>: the first group the current mixer sets, times the lowest duck gain
    /// of the groups checked up to it. <paramref name="groupUsed"/> is that group (or -1).</summary>
    public double Volume(int[] groups, out int groupUsed)
    {
        groupUsed = -1;
        if (Current is null)
        {
            return 1;
        }

        double duck = 1;
        foreach (int id in groups)
        {
            duck = Math.Min(duck, DuckVolume(id));
            if (Current.GroupVolumes.TryGetValue(id, out double gain) && gain >= 0)
            {
                groupUsed = id;
                return gain * duck;
            }
        }

        return duck;
    }

    /// <summary>
    /// <c>MXR_UpdateAllDuckerVolumes</c>, at most every 0.1 s: groups that cause ducking sum the volume of their playing sounds; a
    /// ducked group whose higher-priority ducker is above its threshold moves towards its duck percentage.
    /// </summary>
    /// <param name="sounds">Every playing sound: its groups and its last spatialized volume (<c>ch-&gt;last_vol</c>).</param>
    public void UpdateDucking(double time, IEnumerable<(int[] Groups, double LastVolume)> sounds)
    {
        if (Math.Abs(time - _lastDuckTime) < DuckerUpdateTime)
        {
            return;
        }

        _lastDuckTime = time;
        var rules = File.Rules;
        Array.Clear(_totalVolume);
        bool anyDucked = false;
        foreach (var (groups, last) in sounds)
        {
            if (last <= 0)
            {
                continue;
            }

            foreach (int id in groups)
            {
                int ruleIndex = FirstRule(id);
                if (ruleIndex < 0)
                {
                    continue;
                }

                if (rules[ruleIndex].CausesDucking)
                {
                    _totalVolume[ruleIndex] += last;
                }

                anyDucked |= rules[ruleIndex].IsDucked;
            }
        }

        if (!anyDucked)
        {
            return;
        }

        for (int i = 0; i < rules.Count; i++)
        {
            if (!rules[i].IsDucked)
            {
                continue;
            }

            double target = 1;
            for (int j = 0; j < rules.Count; j++)
            {
                if (rules[j].Priority > rules[i].Priority && rules[j].CausesDucking && _totalVolume[j] > rules[j].DuckerThreshold)
                {
                    target = rules[i].DuckTargetPercent;
                    break;
                }
            }

            _targetValue[i] = target;
        }

        for (int i = 0; i < rules.Count; i++)
        {
            double target = _targetValue[i], current = _rampValue[i];
            if (!rules[i].IsDucked || current == target)
            {
                continue;
            }

            // A fixed step per 0.1 s update: falling at the attack time, rising at the release time.
            double delta = (1 - rules[i].DuckTargetPercent) * (DuckerUpdateTime / (target < current ? AttackTime : ReleaseTime));
            if (current > target)
            {
                delta = -delta;
            }

            current += delta;
            if ((current < target && delta < 0) || (current > target && delta > 0))
            {
                current = target;
            }

            _rampValue[i] = current;
        }
    }

    /// <summary><c>MXR_GetDuckVolume</c>: the ramp of the group's first rule, or 1 when that rule is not ducked.</summary>
    public double DuckVolume(int groupId)
    {
        int rule = FirstRule(groupId);
        return rule >= 0 && File.Rules[rule].IsDucked ? _rampValue[rule] : 1;
    }

    /// <summary>g_mapMixgroupidToGrouprulesid: ducking settings come from the first row of a group.</summary>
    private int FirstRule(int groupId)
    {
        for (int i = 0; i < File.Rules.Count; i++)
        {
            if (File.Rules[i].GroupId == groupId)
            {
                return i;
            }
        }

        return -1;
    }
}
