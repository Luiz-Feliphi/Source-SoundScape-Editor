namespace SoundscapeTool.Tests;

/// <summary>Locates the real-world soundscape files shipped with the repository (tests/corpus).</summary>
public static class Corpus
{
    private static readonly Lazy<string> DirectoryPath = new(Find);

    public static string Directory => DirectoryPath.Value;

    public static IEnumerable<string> Files =>
        System.IO.Directory.GetFiles(Directory, "*.txt").OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<object[]> FileNames => Files.Select(f => new object[] { Path.GetFileName(f) });

    public static string Read(string fileName) => File.ReadAllText(Path.Combine(Directory, fileName));

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tests", "corpus");
            if (System.IO.Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/corpus was not found above " + AppContext.BaseDirectory);
    }
}
