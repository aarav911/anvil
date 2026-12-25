using System.Diagnostics;

namespace Anvil;

internal sealed class ProjectManager
{
    private const string ManifestFileName = "anvil-project.json";
    private const string LegacyManifestFileName = "cpp-project.json";
    private const string LibraryDirectoryName = "my-lib";

    internal static string? FindProjectRoot(string startDirectory)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, ManifestFileName)) ||
                File.Exists(Path.Combine(current.FullName, LegacyManifestFileName)))
                return current.FullName;
            current = current.Parent;
        }
        return null;
    }

    private static void MigrateLegacyManifest(string projectRoot)
    {
        var manifestPath = Path.Combine(projectRoot, ManifestFileName);
        var legacyPath = Path.Combine(projectRoot, LegacyManifestFileName);
        if (File.Exists(manifestPath) && File.Exists(legacyPath))
            throw new AppException(
                $"Both '{ManifestFileName}' and legacy '{LegacyManifestFileName}' exist in '{projectRoot}'. " +
                "Keep one project manifest and run Anvil again.");
        if (File.Exists(legacyPath))
        {
            File.Move(legacyPath, manifestPath);
            Console.WriteLine($"Migrated project manifest to '{manifestPath}'.");
        }
    }

    internal static ProjectManifest CreateManifest(string projectRoot, string? name = null)
    {
        var projectName = name ?? new DirectoryInfo(Path.GetFullPath(projectRoot)).Name;
        if (string.IsNullOrWhiteSpace(projectName))
            throw new AppException("Could not determine the project name; provide one with 'anvil init --name'.");
        return new ProjectManifest { Name = projectName };
    }

    internal static ProjectManifest ReadManifest(string projectRoot)
    {
        MigrateLegacyManifest(projectRoot);
        var path = Path.Combine(projectRoot, ManifestFileName);
        var manifest = JsonFiles.Read<ProjectManifest>(path);
        if (manifest.SchemaVersion != 1 || string.IsNullOrWhiteSpace(manifest.Name) || manifest.Libraries is null)
            throw new AppException($"Invalid project manifest: '{path}'.");

        var normalizedLibraries = new Dictionary<string, InstalledLibrary>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Libraries)
        {
            LibraryRepository.ValidateLibraryName(entry.Key);
            var installed = entry.Value ?? throw new AppException($"Invalid project entry for '{entry.Key}'.");
            var version = SemanticVersion.Parse(installed.Version);
            if (installed.ReleaseHash is null || installed.ReleaseHash.Length != 64 ||
                !installed.ReleaseHash.All(Uri.IsHexDigit))
                throw new AppException($"Invalid release hash for installed library '{entry.Key}'.");
            ValidateProjectRelativePath(installed.Path);
            if (!normalizedLibraries.TryAdd(entry.Key, new InstalledLibrary
            {
                Version = version.Text,
                Path = installed.Path,
                ReleaseHash = installed.ReleaseHash
            }))
                throw new AppException($"Duplicate library entry in project manifest: '{entry.Key}'.");
        }
        manifest.Libraries = normalizedLibraries;
        return manifest;
    }

    internal static void Initialize(string projectRoot, string? name = null)
    {
        var path = Path.Combine(projectRoot, ManifestFileName);
        MigrateLegacyManifest(projectRoot);
        if (File.Exists(path))
            throw new AppException($"This directory is already registered as a project: '{path}'.");
        var manifest = CreateManifest(projectRoot, name);
        JsonFiles.WriteAtomic(path, manifest);
        Console.WriteLine($"Initialized project '{manifest.Name}' in '{Path.GetFullPath(projectRoot)}'.");
    }

    internal static string Install(string projectRoot, ProjectManifest manifest,
        LibraryRepository repository, string libraryName, string? requestedVersion)
    {
        LibraryRepository.ValidateLibraryName(libraryName);
        var summary = repository.GetInfo(libraryName);
        if (summary.Versions.Length == 0)
            throw new AppException($"Library '{libraryName}' has no releases. Release a version before including it.");

        var version = requestedVersion is null
            ? summary.Versions[0]
            : SemanticVersion.Parse(requestedVersion).Text;
        if (!summary.Versions.Contains(version, StringComparer.Ordinal))
            throw new AppException($"Release {libraryName} {version} does not exist.");

        var libraryDirectory = repository.RequireLibraryDirectory(libraryName);
        var releaseDirectory = Path.Combine(libraryDirectory, "releases", version);
        FileIntegrity.ReadAndVerifyRelease(releaseDirectory, summary.Manifest.Name, version);

        if (manifest.Libraries.ContainsKey(summary.Manifest.Name))
            throw new AppException($"Library '{summary.Manifest.Name}' is already registered in this project.");

        var libraryRoot = Path.Combine(projectRoot, LibraryDirectoryName);
        if (Directory.Exists(libraryRoot) &&
            (File.GetAttributes(libraryRoot) & FileAttributes.ReparsePoint) != 0)
            throw new AppException($"Project library directory cannot be a symbolic link: '{libraryRoot}'.");
        var finalInstall = Path.Combine(libraryRoot, summary.Manifest.Name);
        if (Directory.Exists(finalInstall) || File.Exists(finalInstall))
            throw new AppException($"Installation path already exists: '{finalInstall}'. It was not overwritten.");

        Directory.CreateDirectory(libraryRoot);
        var temporaryInstall = Path.Combine(libraryRoot, ".anvil-install-" + Guid.NewGuid().ToString("N"));
        try
        {
            FileIntegrity.CopyDirectory(releaseDirectory, temporaryInstall);
            FileIntegrity.ReadAndVerifyRelease(temporaryInstall, summary.Manifest.Name, version);
            var releaseHash = FileIntegrity.HashFile(Path.Combine(temporaryInstall, "release.json"));

            Directory.Move(temporaryInstall, finalInstall);
            manifest.Libraries.Add(summary.Manifest.Name, new InstalledLibrary
            {
                Version = version,
                Path = $"{LibraryDirectoryName}/{summary.Manifest.Name}",
                ReleaseHash = releaseHash
            });
            try
            {
                JsonFiles.WriteAtomic(Path.Combine(projectRoot, ManifestFileName), manifest);
            }
            catch
            {
                manifest.Libraries.Remove(summary.Manifest.Name);
                FileIntegrity.DeleteDirectory(finalInstall);
                throw;
            }
        }
        catch
        {
            if (Directory.Exists(temporaryInstall))
                FileIntegrity.DeleteDirectory(temporaryInstall);
            throw;
        }

        Console.WriteLine($"Included {summary.Manifest.Name} {version} at '{Path.GetRelativePath(projectRoot, finalInstall)}'.");
        PrintBuildDirectories(projectRoot, finalInstall);
        return finalInstall;
    }

    internal static void Remove(string projectRoot, ProjectManifest manifest, string libraryName)
    {
        LibraryRepository.ValidateLibraryName(libraryName);
        if (!manifest.Libraries.TryGetValue(libraryName, out var installed))
            throw new AppException($"Library '{libraryName}' is not registered in this project.");
        var registeredName = manifest.Libraries.Keys.First(name =>
            string.Equals(name, libraryName, StringComparison.OrdinalIgnoreCase));

        var installDirectory = ResolveProjectPath(projectRoot, installed.Path);
        var exists = Directory.Exists(installDirectory);
        var unmodified = exists && FileIntegrity.IsInstalledCopyUnmodified(installDirectory,
            installed.ReleaseHash, registeredName, installed.Version);
        if (!unmodified)
        {
            Console.Write($"Warning: '{libraryName}' is missing or has locally modified files. Remove it anyway? [y/N] ");
            var answer = Console.ReadLine();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Removal cancelled.");
                return;
            }
        }

        var quarantine = installDirectory + ".anvil-remove-" + Guid.NewGuid().ToString("N");
        if (exists)
            Directory.Move(installDirectory, quarantine);
        manifest.Libraries.Remove(registeredName);
        try
        {
            JsonFiles.WriteAtomic(Path.Combine(projectRoot, ManifestFileName), manifest);
        }
        catch
        {
            manifest.Libraries.Add(registeredName, installed);
            if (Directory.Exists(quarantine))
                Directory.Move(quarantine, installDirectory);
            throw;
        }

        if (Directory.Exists(quarantine))
            FileIntegrity.DeleteDirectory(quarantine);
        Console.WriteLine($"Removed '{libraryName}' from the project.");
    }

    internal static string GetManualPath(string projectRoot, ProjectManifest manifest, string libraryName)
    {
        if (!manifest.Libraries.TryGetValue(libraryName, out var installed))
            throw new AppException($"Library '{libraryName}' is not installed in this project.");
        var manual = Path.Combine(ResolveProjectPath(projectRoot, installed.Path), "docs", "MANUAL.md");
        if (!File.Exists(manual))
            throw new AppException($"Manual not found for installed library '{libraryName}': '{manual}'.");
        return manual;
    }

    internal static int Build(string projectRoot, ProjectManifest project,
        IReadOnlyList<string> requestedSources, string? requestedOutput, string compiler)
    {
        if (string.IsNullOrWhiteSpace(compiler) ||
            compiler.IndexOfAny(['"', '&', '|', '<', '>', '^', '%', '!', '\r', '\n']) >= 0)
            throw new AppException("The configured compiler must be an executable name or path without quotes or shell metacharacters.");

        var projectSources = requestedSources.Count == 0
            ? new[] { "main.cpp" }
            : requestedSources;
        var sources = new List<string>();
        foreach (var source in projectSources)
            sources.Add(ResolveProjectSource(projectRoot, source));

        var libraryInputs = GetLibraryBuildInputs(projectRoot, project);
        sources.AddRange(libraryInputs.SourceFiles);
        if (sources.Count == 0)
            throw new AppException("No C++ source files were found to build.");

        var output = requestedOutput is null
            ? Path.Combine(projectRoot, "build", project.Name + (OperatingSystem.IsWindows() ? ".exe" : ""))
            : Path.GetFullPath(Path.IsPathRooted(requestedOutput)
                ? requestedOutput
                : Path.Combine(projectRoot, requestedOutput));
        var outputDirectory = Path.GetDirectoryName(output);
        if (string.IsNullOrEmpty(outputDirectory))
            throw new AppException($"Invalid output path '{output}'.");
        Directory.CreateDirectory(outputDirectory);

        var startInfo = new ProcessStartInfo
        {
            FileName = compiler,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("-std=c++17");
        foreach (var includeDirectory in libraryInputs.IncludeDirectories)
        {
            startInfo.ArgumentList.Add("-I");
            startInfo.ArgumentList.Add(includeDirectory);
        }
        foreach (var source in sources)
            startInfo.ArgumentList.Add(source);
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(output);

        Console.WriteLine($"Building {project.Name} with {compiler}...");
        using var process = Process.Start(startInfo)
            ?? throw new AppException($"Could not start compiler '{compiler}'.");
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            Console.Error.WriteLine($"Build failed (compiler exit code {process.ExitCode}).");
            return process.ExitCode;
        }

        Console.WriteLine($"Build succeeded: '{output}'.");
        return 0;
    }

    internal static void ListSources(string projectRoot, ProjectManifest project)
    {
        var inputs = GetLibraryBuildInputs(projectRoot, project);
        Console.WriteLine("Library source files (paths relative to the project root):");
        if (inputs.SourceFiles.Length == 0)
            Console.WriteLine("  (none)");
        else
            foreach (var source in inputs.SourceFiles)
                Console.WriteLine($"  {ToProjectRelativePath(projectRoot, source)}");

        Console.WriteLine("Public include directories (pass each to g++ with -I):");
        if (inputs.IncludeDirectories.Length == 0)
            Console.WriteLine("  (none)");
        else
            foreach (var directory in inputs.IncludeDirectories)
                Console.WriteLine($"  {ToProjectRelativePath(projectRoot, directory)}");

        var command = new List<string> { "g++", "-std=c++17" };
        foreach (var directory in inputs.IncludeDirectories)
        {
            command.Add("-I");
            command.Add(QuoteCommandPath(ToProjectRelativePath(projectRoot, directory)));
        }
        command.Add(QuoteCommandPath("main.cpp"));
        command.AddRange(inputs.SourceFiles.Select(source =>
            QuoteCommandPath(ToProjectRelativePath(projectRoot, source))));
        command.Add("-o");
        command.Add(QuoteCommandPath("main.exe"));

        Console.WriteLine("Example (run from the project root; replace main.cpp/output as needed):");
        Console.WriteLine($"  {string.Join(" ", command)}");
        Console.WriteLine("Compile source files (.cpp/.cc/.cxx/.c++), not headers. Quote paths that contain spaces.");
    }

    private static LibraryBuildInputs GetLibraryBuildInputs(string projectRoot, ProjectManifest project)
    {
        var includeDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in project.Libraries)
        {
            var installDirectory = ResolveProjectPath(projectRoot, entry.Value.Path);
            if (!Directory.Exists(installDirectory))
                throw new AppException($"Installed library '{entry.Key}' is missing. Re-include it before building.");

            var libraryManifestPath = Path.Combine(installDirectory, "library.json");
            if (!File.Exists(libraryManifestPath))
                throw new AppException($"Library metadata is missing for '{entry.Key}': '{libraryManifestPath}'.");
            var libraryManifest = JsonFiles.Read<LibraryManifest>(libraryManifestPath);
            if (libraryManifest.SchemaVersion != 1 ||
                !string.Equals(libraryManifest.Name, entry.Key, StringComparison.OrdinalIgnoreCase) ||
                libraryManifest.IncludeDirs is null || libraryManifest.SourceDirs is null)
                throw new AppException($"Invalid library manifest: '{libraryManifestPath}'.");

            foreach (var includeDirectory in libraryManifest.IncludeDirs)
            {
                var directory = ResolveLibraryDirectory(installDirectory, includeDirectory);
                if (!Directory.Exists(directory))
                    throw new AppException($"Public include directory is missing for '{entry.Key}': '{directory}'.");
                includeDirectories.Add(Path.GetFullPath(directory));
            }

            foreach (var sourceDirectory in libraryManifest.SourceDirs)
            {
                var directory = ResolveLibraryDirectory(installDirectory, sourceDirectory);
                if (!Directory.Exists(directory))
                    throw new AppException($"Source directory is missing for '{entry.Key}': '{directory}'.");
                foreach (var file in FileIntegrity.EnumerateFiles(directory))
                {
                    if (IsCppSource(file))
                        sourceFiles.Add(Path.GetFullPath(file));
                }
            }
        }

        return new LibraryBuildInputs(
            includeDirectories.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
            sourceFiles.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static string ToProjectRelativePath(string projectRoot, string path) =>
        Path.GetRelativePath(projectRoot, path).Replace('\\', '/');

    private static string QuoteCommandPath(string path) =>
        $"\"{path.Replace("\"", "\\\"")}\"";

    private static string ResolveProjectSource(string projectRoot, string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            throw new AppException("Project source paths cannot be empty.");
        var fullRoot = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar) +
                       Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.IsPathRooted(source)
            ? source
            : Path.Combine(projectRoot, source));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new AppException($"Project source must be inside the project directory: '{source}'.");

        var relative = Path.GetRelativePath(projectRoot, fullPath).Replace('\\', '/');
        if (relative.StartsWith("my-lib/", StringComparison.OrdinalIgnoreCase))
            throw new AppException("Pass project source files only; installed library sources are added automatically.");
        var safePath = ResolveProjectPath(projectRoot, relative);
        if (!File.Exists(safePath))
            throw new AppException($"Project source file not found: '{safePath}'.");
        if (!IsCppSource(safePath))
            throw new AppException($"Unsupported source file '{source}'. Use a .cpp, .cc, .cxx, or .c++ file.");
        return safePath;
    }

    private static bool IsCppSource(string file) =>
        Path.GetExtension(file) is string extension &&
        (extension.Equals(".cpp", StringComparison.OrdinalIgnoreCase) ||
         extension.Equals(".cc", StringComparison.OrdinalIgnoreCase) ||
         extension.Equals(".cxx", StringComparison.OrdinalIgnoreCase) ||
         extension.Equals(".c++", StringComparison.OrdinalIgnoreCase));

    internal static string ResolveProjectPath(string projectRoot, string relative)
    {
        ValidateProjectRelativePath(relative);
        var root = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(projectRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new AppException($"Project library path escapes the project directory: '{relative}'.");

        var current = Path.GetFullPath(projectRoot);
        foreach (var part in relative.Split('/'))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new AppException($"Project library paths cannot contain symbolic links: '{current}'.");
        }
        return fullPath;
    }

    private static void ValidateProjectRelativePath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || Path.IsPathRooted(relative) ||
            relative.Split('/').Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':')))
            throw new AppException($"Unsafe project-relative path '{relative}'.");
    }

    private static void PrintBuildDirectories(string projectRoot, string installDirectory)
    {
        var manifest = JsonFiles.Read<LibraryManifest>(Path.Combine(installDirectory, "library.json"));
        Console.WriteLine("Public include directories:");
        foreach (var path in manifest.IncludeDirs)
            Console.WriteLine($"  {Path.GetRelativePath(projectRoot, ResolveLibraryDirectory(installDirectory, path))}");
        Console.WriteLine("Source directories:");
        foreach (var path in manifest.SourceDirs)
            Console.WriteLine($"  {Path.GetRelativePath(projectRoot, ResolveLibraryDirectory(installDirectory, path))}");
        PrintIncludeDirectives(projectRoot, installDirectory, manifest.IncludeDirs);
        Console.WriteLine("Configure your project build system to use these paths and compile the listed sources.");
    }

    private static void PrintIncludeDirectives(string projectRoot, string libraryRoot, IEnumerable<string> includeDirs)
    {
        var headers = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var includeDir in includeDirs)
        {
            var includeRoot = ResolveLibraryDirectory(libraryRoot, includeDir);
            if (!Directory.Exists(includeRoot))
                continue;

            foreach (var header in EnumeratePublicHeaders(includeRoot))
            {
                var relative = Path.GetRelativePath(projectRoot, header).Replace('\\', '/');
                headers.Add(relative);
            }
        }

        Console.WriteLine("Copy a public header include into your .cpp or .hpp file:");
        if (headers.Count == 0)
        {
            Console.WriteLine("  (no public headers found in the configured include directories)");
            return;
        }

        foreach (var header in headers)
            Console.WriteLine($"  #include \"{header}\"");
    }

    private static IEnumerable<string> EnumeratePublicHeaders(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new AppException($"Public include directories cannot contain symbolic links: '{directory}'.");

            foreach (var childDirectory in Directory.EnumerateDirectories(directory))
            {
                if ((File.GetAttributes(childDirectory) & FileAttributes.ReparsePoint) != 0)
                    throw new AppException($"Public include directories cannot contain symbolic links: '{childDirectory}'.");
                pending.Push(childDirectory);
            }

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new AppException($"Public include directories cannot contain symbolic links: '{file}'.");
                if (Path.GetExtension(file) is string extension &&
                    (extension.Equals(".h", StringComparison.OrdinalIgnoreCase) ||
                     extension.Equals(".hh", StringComparison.OrdinalIgnoreCase) ||
                     extension.Equals(".hpp", StringComparison.OrdinalIgnoreCase) ||
                     extension.Equals(".hxx", StringComparison.OrdinalIgnoreCase)))
                    yield return file;
            }
        }
    }

    private static string ResolveLibraryDirectory(string libraryRoot, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Split(['/', '\\']).Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':')))
            throw new AppException($"Unsafe include/source directory in library manifest: '{relative}'.");
        var fullRoot = Path.GetFullPath(libraryRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(libraryRoot, relative));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new AppException($"Include/source directory escapes the library: '{relative}'.");
        return fullPath;
    }

    private sealed record LibraryBuildInputs(string[] IncludeDirectories, string[] SourceFiles);
}
