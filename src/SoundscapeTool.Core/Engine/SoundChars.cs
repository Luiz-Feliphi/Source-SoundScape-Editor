namespace SoundscapeTool.Core.Engine;

/// <summary>Sound-name prefix characters (<c>CHAR_STREAM</c>, <c>CHAR_DIRECTIONAL</c>, …) that the engine strips before opening a file.</summary>
public static class SoundChars
{
    public const string All = "*?!#><^@)(}$~&+`";

    /// <summary><c>PSkipSoundChars</c>: drops leading sound characters.</summary>
    public static string Skip(string value)
    {
        int i = 0;
        while (i < value.Length && All.Contains(value[i]))
        {
            i++;
        }

        return value[i..];
    }

    /// <summary>The path inside the game filesystem: <c>sound/</c> + the name without prefix characters, with forward slashes.</summary>
    public static string ToSoundPath(string value) => "sound/" + Skip(value).Replace('\\', '/');
}
