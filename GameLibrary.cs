using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.IO.Compression;
using System.Text.Json;
using Foundation;

namespace RotatingArtLauncher;

internal sealed record GameEntry(string Title, string AssemblyPath)
{
    public bool UsesTerrariaDisplaySettings =>
        Path.GetFileName(AssemblyPath) == "Terraria.exe" || TModLoaderCompatibility.IsLauncherGame(AssemblyPath);
}

internal static class GameLibrary
{
    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Games");

    private static readonly Dictionary<string, string> Catalog = ReadCatalog();
    private static Dictionary<string, string> ReadCatalog()
    {
        using var stream = File.OpenRead(Path.Combine(NSBundle.MainBundle.BundlePath, "Assets", "games.json"));
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateObject()
            .ToDictionary(item => item.Name, item => item.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<GameEntry> Read()
    {
        Directory.CreateDirectory(Root);
        var games = Directory.EnumerateDirectories(Root)
            .Where(folder => !Path.GetFileName(folder).StartsWith('.'))
            .SelectMany(ReadEntries)
            .OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(game => game.AssemblyPath, StringComparer.Ordinal)
            .ToArray();
        foreach (var game in games.Where(game => TModLoaderCompatibility.IsPrepared(game.AssemblyPath)))
            TModLoaderCompatibility.EnsureDataFolders(game.AssemblyPath);
        return games;
    }

    private static IEnumerable<GameEntry> ReadEntries(string folder)
    {
        var entries = Directory.EnumerateFiles(folder)
            .Where(path => !Path.GetFileName(path).StartsWith('.'))
            .Where(IsManagedEntryPoint)
            .ToArray();
        var knownEntries = entries.Where(path => Catalog.ContainsKey(Path.GetFileName(path))).ToArray();
        return (knownEntries.Length > 0 ? knownEntries : entries)
            .Select(path => new GameEntry(
                Catalog.GetValueOrDefault(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path)), path));
    }

    public static void Import(NSUrl url)
    {
        bool scoped = url.StartAccessingSecurityScopedResource();

        var staging = Path.Combine(Path.GetDirectoryName(Root)!, $".import-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Root);
            using var coordinator = new NSFileCoordinator();
            Exception? importError = null;
            coordinator.CoordinateRead(url, NSFileCoordinatorReadingOptions.WithoutChanges, out var error, source =>
            {
                try
                {
                    CopyGameFolder(source, staging);
                }
                catch (Exception failure)
                {
                    importError = failure;
                }
            });
            if (importError is not null)
                throw new IOException(importError.Message, importError);
            if (error is not null)
                throw new IOException(error.LocalizedDescription);
        }
        finally
        {
            if (scoped) url.StopAccessingSecurityScopedResource();
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    public static void ImportArchive(NSUrl url)
    {
        var archiveName = url.LastPathComponent ?? "";
        if (!Path.GetExtension(archiveName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a game ZIP file.");

        bool scoped = url.StartAccessingSecurityScopedResource();
        var staging = Path.Combine(Path.GetDirectoryName(Root)!, $".import-{Guid.NewGuid():N}");
        var payload = Path.Combine(staging, "payload");
        try
        {
            Directory.CreateDirectory(payload);
            using var coordinator = new NSFileCoordinator();
            Exception? importError = null;
            coordinator.CoordinateRead(url, NSFileCoordinatorReadingOptions.WithoutChanges, out var error, source =>
            {
                try
                {
                    var sourcePath = source.Path ?? throw new IOException("Files returned no ZIP path.");
                    if (!Path.GetExtension(sourcePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Choose a game ZIP file.");

                    string prefix;
                    using (var archive = ZipFile.OpenRead(sourcePath))
                        prefix = GameArchiveImport.RootPrefix(archive.Entries.Select(entry => entry.FullName));
                    Stores.GameInstallFiles.Extract(sourcePath, payload, CancellationToken.None)
                        .GetAwaiter().GetResult();

                    var entryName = prefix.Length == 0
                        ? Path.GetFileNameWithoutExtension(sourcePath)
                        : prefix[..^1];
                    var destinationName = GameArchiveImport.IsTerrariaRoot(payload) ? "Terraria" : entryName;
                    if (destinationName is null or "" or "." or ".." || destinationName != Path.GetFileName(destinationName) ||
                        destinationName.Contains(':') || destinationName.StartsWith('.'))
                        throw new IOException("The ZIP does not contain a usable game name.");

                    var destination = Path.Combine(Root, destinationName);
                    if (Directory.Exists(destination) || File.Exists(destination))
                        throw new IOException($"A folder named “{destinationName}” already exists in Games.");
                    if (!ReadEntries(payload).Any())
                        throw new IOException("Choose the ZIP containing the game's managed .dll or .exe.");

                    Directory.Move(payload, destination);
                }
                catch (Exception failure)
                {
                    importError = failure;
                }
            });
            if (importError is not null)
                throw new IOException(importError.Message, importError);
            if (error is not null)
                throw new IOException(error.LocalizedDescription);
        }
        finally
        {
            if (scoped) url.StopAccessingSecurityScopedResource();
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    private static void CopyGameFolder(NSUrl source, string staging)
    {
        var sourcePath = source.Path ?? throw new IOException("Files returned no folder path.");
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath));
        if (name is "" or "." or "..")
            throw new IOException("Choose a game folder.");

        var destination = Path.Combine(Root, name);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"A folder named “{name}” already exists in Games.");

        if (!NSFileManager.DefaultManager.Copy(source, NSUrl.FromFilename(staging), out var copyError))
            throw new IOException(copyError!.LocalizedDescription);
        if (!ReadEntries(staging).Any())
            throw new IOException("Choose the folder containing the game's managed .dll or .exe.");

        Directory.Move(staging, destination);
    }

    public static void ImportMod(NSUrl url, string assembly)
    {
        var name = url.LastPathComponent ?? "";
        if (name != Path.GetFileName(name) || !Path.GetExtension(name).Equals(".tmod", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a .tmod file.");
        // In-container files do not require a security-scope grant; false is
        // not an access error. The coordinated read reports genuine failures.
        bool scoped = url.StartAccessingSecurityScopedResource();

        var mods = Path.Combine(TModLoaderCompatibility.SaveDirectory(assembly), "Mods");
        var temporary = Path.Combine(mods, $".import-{Guid.NewGuid():N}");
        try
        {
            TModLoaderCompatibility.EnsureDataFolders(assembly);
            if(new DirectoryInfo(mods).LinkTarget!=null)throw new IOException("Mods directory cannot be a symbolic link.");
            using var coordinator = new NSFileCoordinator();
            string? failure = null;
            coordinator.CoordinateRead(url, NSFileCoordinatorReadingOptions.WithoutChanges, out var error, source =>
            {
                if (!NSFileManager.DefaultManager.Copy(source, NSUrl.FromFilename(temporary), out var copyError))
                    failure = copyError!.LocalizedDescription;
            });
            if (failure is not null || error is not null)
                throw new IOException(failure ?? error!.LocalizedDescription);

            RotatingArtLauncher.Workshop.PocketWorkshopInstaller.InstallImported(temporary,mods,
                PocketBridgePackages.LoaderVersion(assembly),CancellationToken.None);
        }
        finally
        {
            if (scoped) url.StopAccessingSecurityScopedResource();
            File.Delete(temporary);
        }
    }

    private static bool IsManagedEntryPoint(string path)
    {
        if (!Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            using var reader = new PEReader(File.OpenRead(path));
            var header = reader.PEHeaders.CorHeader;
            return header is not null && reader.HasMetadata &&
                reader.GetMetadataReader().IsAssembly &&
                header.Flags.HasFlag(CorFlags.ILOnly) &&
                !header.Flags.HasFlag(CorFlags.NativeEntryPoint) &&
                (header.EntryPointTokenOrRelativeVirtualAddress & unchecked((int)0xff000000)) == 0x06000000;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
