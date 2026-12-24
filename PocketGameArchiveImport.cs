namespace RotatingArtLauncher;

internal static class GameArchiveImport
{
    internal static string RootPrefix(IEnumerable<string> entryNames)
    {
        var files = entryNames
            .Select(name => name.Replace('\\', '/'))
            .Where(name => name.Length > 0 && !name.EndsWith('/'))
            .ToArray();

        if (files.Any(name => name.Equals("Terraria.exe", StringComparison.OrdinalIgnoreCase)) &&
            files.Any(name => name.StartsWith("Content/Images/", StringComparison.OrdinalIgnoreCase)))
            return "";

        var roots = files
            .Select(name => name.Split('/', 2)[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return roots.Length == 1 ? roots[0] + "/" : "";
    }

    internal static bool IsTerrariaRoot(string directory) =>
        File.Exists(Path.Combine(directory, "Terraria.exe")) &&
        Directory.Exists(Path.Combine(directory, "Content", "Images"));
}
