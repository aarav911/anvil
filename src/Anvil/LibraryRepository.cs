using System.Text;

namespace Anvil;

internal sealed class LibraryRepository(string root)
{
    internal string Root { get; } = Path.GetFullPath(root);

    internal string Create(string name, string description)
    {
        ValidateLibraryName(name);
        Directory.CreateDirectory(Root);
        if (FindLibraryDirectory(name) is not null)
            throw new AppException($"Library '{name}' already exists.");

        var finalDirectory = Path.Combine(Root, name);
        var temporary = Path.Combine(Root, ".anvil-create-" + Guid.NewGuid().ToString("N"));
        try
        {
            var development = Path.Combine(temporary, "development");
            Directory.CreateDirectory(Path.Combine(development, "include"));
            Directory.CreateDirectory(Path.Combine(development, "src"));
            Directory.CreateDirectory(Path.Combine(development, "tests"));
            Directory.CreateDirectory(Path.Combine(development, "docs"));

            var manifest = new LibraryManifest { Name = name, Description = description };
            File.WriteAllText(Path.Combine(development, "library.json"),
                System.Text.Json.JsonSerializer.Serialize(manifest, JsonFiles.Options) + Environment.NewLine);
            File.WriteAllText(Path.Combine(development, "README.md"),
                $"# {name}{Environment.NewLine}{Environment.NewLine}{description}{Environment.NewLine}");
            File.WriteAllText(Path.Combine(development, "docs", "MANUAL.md"),
                $"# {name} manual{Environment.NewLine}{Environment.NewLine}Document the public API and usage here.{Environment.NewLine}");

            Directory.Move(temporary, finalDirectory);
            return finalDirectory;
        }
        catch
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, true);
            throw;
        }
    }

    internal IReadOnlyList<LibrarySummary> List()
    {
        if (!Directory.Exists(Root))
            return [];

        var result = new List<LibrarySummary>();
        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new AppException($"Library directories cannot be symbolic links: '{directory}'.");
            var manifestPath = Path.Combine(directory, "development", "library.json");
            if (!File.Exists(manifestPath))
                throw new AppException($"Library directory is missing its development manifest: '{directory}'.");

            var manifest = JsonFiles.Read<LibraryManifest>(manifestPath);
            ValidateManifest(manifest, manifestPath, Path.GetFileName(directory));

            var releasesDirectory = Path.Combine(directory, "releases");
            var versions = Directory.Exists(releasesDirectory)
                ? Directory.EnumerateDirectories(releasesDirectory)
                    .Select(Path.GetFileName)
                    .Where(version => version is not null)
                    .Select(version => SemanticVersion.Parse(version!))
                    .OrderDescending()
                    .Select(version => version.Text)
                    .ToArray()
                : [];
            result.Add(new LibrarySummary(manifest, directory, versions));
        }

        return result.OrderBy(item => item.Manifest.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal LibrarySummary GetInfo(string name)
    {
        var directory = RequireLibraryDirectory(name);
        var manifestPath = Path.Combine(directory, "development", "library.json");
        if (!File.Exists(manifestPath))
            throw new AppException($"Library '{name}' has no development manifest.");

        var manifest = JsonFiles.Read<LibraryManifest>(manifestPath);
        ValidateManifest(manifest, manifestPath, Path.GetFileName(directory));

        var releasesDirectory = Path.Combine(directory, "releases");
        var versions = Directory.Exists(releasesDirectory)
            ? Directory.EnumerateDirectories(releasesDirectory)
                .Select(Path.GetFileName)
                .Where(version => version is not null)
                .Select(version => SemanticVersion.Parse(version!))
                .OrderDescending()
                .Select(version => version.Text)
                .ToArray()
            : [];
        return new LibrarySummary(manifest, directory, versions);
    }

    internal string Release(string name, string version)
    {
        ValidateLibraryName(name);
        var parsedVersion = SemanticVersion.Parse(version);
        var libraryDirectory = RequireLibraryDirectory(name);
        var development = Path.Combine(libraryDirectory, "development");
        var manifestPath = Path.Combine(development, "library.json");
        if (!File.Exists(manifestPath))
            throw new AppException($"Development manifest is missing for '{name}'.");

        var libraryManifest = JsonFiles.Read<LibraryManifest>(manifestPath);
        ValidateManifest(libraryManifest, manifestPath, name);

        var releasesDirectory = Path.Combine(libraryDirectory, "releases");
        if (Directory.Exists(releasesDirectory) &&
            (File.GetAttributes(releasesDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new AppException($"Releases directory cannot be a symbolic link: '{releasesDirectory}'.");
        Directory.CreateDirectory(releasesDirectory);
        var finalDirectory = Path.Combine(releasesDirectory, parsedVersion.Text);
        if (Directory.Exists(finalDirectory) || File.Exists(finalDirectory))
            throw new AppException($"Release {name} {parsedVersion.Text} already exists.");

        var temporary = Path.Combine(releasesDirectory, ".anvil-release-" + Guid.NewGuid().ToString("N"));
        try
        {
            FileIntegrity.CopyDirectory(development, temporary);
            var hashes = FileIntegrity.HashFiles(temporary);
            var release = new ReleaseManifest
            {
                Name = libraryManifest.Name,
                Version = parsedVersion.Text,
                CreatedUtc = DateTimeOffset.UtcNow.ToString("O"),
                Files = hashes
            };
            File.WriteAllText(Path.Combine(temporary, "release.json"),
                System.Text.Json.JsonSerializer.Serialize(release, JsonFiles.Options) + Environment.NewLine);
            FileIntegrity.MakeFilesReadOnly(temporary);
            Directory.Move(temporary, finalDirectory);
            return finalDirectory;
        }
        catch
        {
            if (Directory.Exists(temporary))
                FileIntegrity.DeleteDirectory(temporary);
            throw;
        }
    }

    internal void Delete(string name)
    {
        var libraryDirectory = RequireLibraryDirectory(name);
        var quarantine = Path.Combine(Root, ".anvil-delete-" + Guid.NewGuid().ToString("N"));
        Directory.Move(libraryDirectory, quarantine);
        try
        {
            FileIntegrity.DeleteDirectory(quarantine);
        }
        catch
        {
            if (Directory.Exists(quarantine) && !Directory.Exists(libraryDirectory))
                Directory.Move(quarantine, libraryDirectory);
            throw;
        }
    }

    internal string RequireLibraryDirectory(string name)
    {
        ValidateLibraryName(name);
        var found = FindLibraryDirectory(name);
        if (found is null)
            throw new AppException($"Unknown library '{name}' in '{Root}'.");
        if ((File.GetAttributes(found) & FileAttributes.ReparsePoint) != 0)
            throw new AppException($"Library directories cannot be symbolic links: '{found}'.");
        return found;
    }

    internal string? FindLibraryDirectory(string name)
    {
        if (!Directory.Exists(Root))
            return null;
        return Directory.EnumerateDirectories(Root)
            .FirstOrDefault(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
    }

    internal static void ValidateLibraryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            !System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9._-]*$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant) ||
            name is "." or ".." || IsReservedWindowsName(name))
            throw new AppException($"Invalid library name '{name}'. Use letters, numbers, '.', '_' or '-' (starting with a letter or number).");
    }

    private static bool IsReservedWindowsName(string name)
    {
        var stem = name.Split('.')[0];
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
               stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
               stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
               stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
               System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(COM|LPT)[1-9]$",
                   System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static void ValidateManifest(LibraryManifest manifest, string path, string expectedName)
    {
        if (manifest.SchemaVersion != 1 ||
            !string.Equals(manifest.Name, expectedName, StringComparison.OrdinalIgnoreCase) ||
            manifest.IncludeDirs is null || manifest.SourceDirs is null)
            throw new AppException($"Invalid library manifest: '{path}'.");

        foreach (var directory in manifest.IncludeDirs.Concat(manifest.SourceDirs))
        {
            if (string.IsNullOrWhiteSpace(directory) || Path.IsPathRooted(directory) ||
                directory.Split(['/', '\\']).Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':')))
                throw new AppException($"Invalid include/source directory in '{path}': '{directory}'.");
        }
    }
}

internal sealed record LibrarySummary(LibraryManifest Manifest, string Directory, string[] Versions);
