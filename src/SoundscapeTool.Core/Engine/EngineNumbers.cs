using System.Globalization;

namespace SoundscapeTool.Core.Engine;

/// <summary>
/// Number parsing that matches the C runtime functions the Source engine uses (<c>atof</c>, <c>atoi</c>):
/// leading whitespace is skipped, the longest valid prefix is read, and anything unparseable gives 0.
/// </summary>
public static class EngineNumbers
{
    public static double Atof(string? text) => ParseFloatPrefix(text, out _);

    /// <summary>Like <see cref="Atof"/>, also reporting how many characters formed the number (0 = none).</summary>
    public static double ParseFloatPrefix(string? text, out int consumed)
    {
        consumed = 0;
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int i = 0;
        while (i < text.Length && IsCSpace(text[i]))
        {
            i++;
        }

        int start = i;
        if (i < text.Length && (text[i] == '+' || text[i] == '-'))
        {
            i++;
        }

        int digits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
            digits++;
        }

        if (i < text.Length && text[i] == '.')
        {
            i++;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return 0;
        }

        int mantissaEnd = i;
        if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
        {
            int j = i + 1;
            if (j < text.Length && (text[j] == '+' || text[j] == '-'))
            {
                j++;
            }

            int expDigits = 0;
            while (j < text.Length && char.IsAsciiDigit(text[j]))
            {
                j++;
                expDigits++;
            }

            if (expDigits > 0)
            {
                mantissaEnd = j;
            }
        }

        consumed = mantissaEnd;
        return double.Parse(text.AsSpan(start, mantissaEnd - start), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    public static int Atoi(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int i = 0;
        while (i < text.Length && IsCSpace(text[i]))
        {
            i++;
        }

        bool negative = false;
        if (i < text.Length && (text[i] == '+' || text[i] == '-'))
        {
            negative = text[i] == '-';
            i++;
        }

        long value = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            value = Math.Min(value * 10 + (text[i] - '0'), (long)int.MaxValue + 1);
            i++;
        }

        value = negative ? -value : value;
        return (int)Math.Clamp(value, int.MinValue, int.MaxValue);
    }

    /// <summary>
    /// <c>KeyValues::GetInt</c> on a value loaded from text: whole integers parse directly, numbers with a
    /// fraction are truncated, anything else goes through <c>atoi</c>.
    /// </summary>
    public static int KeyValuesInt(string? text)
    {
        if (text is null)
        {
            return 0;
        }

        double f = ParseFloatPrefix(text, out int consumed);
        if (consumed > 0 && consumed == text.TrimEnd().Length && text.Length > 0 && !IsCSpace(text[0]))
        {
            return (int)Math.Clamp(Math.Truncate(f), int.MinValue, int.MaxValue);
        }

        return Atoi(text);
    }

    /// <summary>Formats a number for writing into a script: invariant culture, no exponent, trimmed.</summary>
    public static string Format(double value) =>
        Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private static bool IsCSpace(char c) => c is ' ' or '\t' or '\n' or '\v' or '\f' or '\r';
}
