using System.Diagnostics;

namespace Anvil;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (AppException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"I/O error: {ex.Message}");
            return 1;
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.Error.WriteLine($"Permission error: {ex.Message}");
            return 1;
        }
        catch (System.Text.Json.JsonException ex)
        {
            Console.Error.WriteLine($"Invalid configuration or metadata: {ex.Message}");
            return 1;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Console.Error.WriteLine($"Could not start the requested application: {ex.Message}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            return PrintHelp();
        }
        if (args[0] == "help")
            return Help(args);
        if (args[0] is "--version" or "-V" or "version")
        {
            RequireCount(args, 1, 1, "--version");
            Console.WriteLine($"anvil {typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "unknown"}");
            return 0;
        }
        if (args.Length == 2 && args[1] is "--help" or "-h")
            return PrintCommandHelp(args[0]);

        if (args[0] == "config")
            return Configure(args);

        var config = LoadConfig();
        var repository = new LibraryRepository(config.Root);
        var command = args[0];

        switch (command)
        {
            case "create":
                RequireCount(args, 2, 4, "create NAME [--description TEXT]");
                var description = "";
                if (args.Length == 4 && args[2] == "--description")
                    description = args[3];
                else if (args.Length != 2)
                    throw new AppException("Usage: anvil create NAME [--description TEXT]");
                var created = repository.Create(args[1], description);
                Console.WriteLine($"Created library '{args[1]}' at '{Path.Combine(created, "development")}'.");
                break;

            case "open":
                RequireCount(args, 2, 2, "open NAME");
                OpenEditor(config.Editor, Path.Combine(repository.RequireLibraryDirectory(args[1]), "development"));
                break;

            case "release":
                RequireCount(args, 3, 3, "release NAME VERSION");
                Console.WriteLine($"Released {args[1]} {SemanticVersion.Parse(args[2]).Text} at '{repository.Release(args[1], args[2])}'.");
                break;

            case "list":
                RequireCount(args, 1, 1, "list");
                List(repository);
                break;

            case "available":
                RequireCount(args, 1, 1, "available");
                ListAvailable(repository);
                break;

            case "info":
                RequireCount(args, 2, 2, "info NAME");
                PrintInfo(repository.GetInfo(args[1]));
                break;

            case "manual":
                RequireCount(args, 2, 2, "manual NAME");
                OpenManual(config.Editor, repository, args[1]);
                break;

            case "delete":
                RequireCount(args, 2, 2, "delete NAME");
                Delete(repository, args[1]);
                break;

            case "include":
                if (args.Length != 2 && args.Length != 4)
                    throw new AppException("Usage: anvil include NAME [--version VERSION]");
                string? version = null;
                if (args.Length == 4)
                {
                    if (args[2] != "--version")
                        throw new AppException("Usage: anvil include NAME [--version VERSION]");
                    version = SemanticVersion.Parse(args[3]).Text;
                }
                Include(repository, args[1], version);
                break;

            case "build":
                return Build(args, config);

            case "sources":
                RequireCount(args, 1, 1, "sources");
                ListSources();
                break;

            case "doctor":
                RequireCount(args, 1, 1, "doctor");
                return Doctor(config, repository);

            case "remove":
                RequireCount(args, 2, 2, "remove NAME");
                Remove(args[1]);
                break;

            case "init":
                if (args.Length == 1)
                    ProjectManager.Initialize(Directory.GetCurrentDirectory());
                else if (args.Length == 3 && args[1] == "--name")
                    ProjectManager.Initialize(Directory.GetCurrentDirectory(), args[2]);
                else
                    throw new AppException("Usage: anvil init [--name PROJECT]");
                break;

            default:
                throw new AppException($"Unknown command '{command}'. Run 'anvil --help' for usage.");
        }

        return 0;
    }

    private static int Build(string[] args, AppConfig config)
    {
        var projectRoot = ProjectManager.FindProjectRoot(Directory.GetCurrentDirectory())
            ?? throw new AppException("Not inside a registered project. Run 'anvil init' first.");
        var manifest = ProjectManager.ReadManifest(projectRoot);
        var sources = new List<string>();
        string? output = null;

        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] is "-o" or "--output")
            {
                if (output is not null || index + 1 >= args.Length)
                    throw new AppException("Usage: anvil build [SOURCE.cpp ...] [-o OUTPUT]");
                output = args[++index];
            }
            else if (args[index].StartsWith("-", StringComparison.Ordinal))
            {
                throw new AppException($"Unknown build option '{args[index]}'. Usage: anvil build [SOURCE.cpp ...] [-o OUTPUT]");
            }
            else
            {
                sources.Add(args[index]);
            }
        }

        return ProjectManager.Build(projectRoot, manifest, sources, output, config.Compiler);
    }

    private static void ListSources()
    {
        var projectRoot = ProjectManager.FindProjectRoot(Directory.GetCurrentDirectory())
            ?? throw new AppException("Not inside a registered project. Run 'anvil init' first.");
        var manifest = ProjectManager.ReadManifest(projectRoot);
        ProjectManager.ListSources(projectRoot, manifest);
    }

    private static void Include(LibraryRepository repository, string libraryName, string? version)
    {
        var projectRoot = ProjectManager.FindProjectRoot(Directory.GetCurrentDirectory());
        if (projectRoot is null)
            throw new AppException("Not inside a registered project. Run 'anvil init' first.");
        var manifest = ProjectManager.ReadManifest(projectRoot);
        ProjectManager.Install(projectRoot, manifest, repository, libraryName, version);
    }

    private static void Delete(LibraryRepository repository, string libraryName)
    {
        var library = repository.RequireLibraryDirectory(libraryName);
        Console.Write($"Delete library '{libraryName}' and all of its releases from '{library}'? [y/N] ");
        var answer = Console.ReadLine();
        if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Deletion cancelled.");
            return;
        }

        repository.Delete(libraryName);
        Console.WriteLine($"Deleted library '{libraryName}' from the central repository.");
    }

    private static void Remove(string libraryName)
    {
        var projectRoot = ProjectManager.FindProjectRoot(Directory.GetCurrentDirectory())
            ?? throw new AppException("Not inside a registered project. Run 'anvil init' first.");
        var manifest = ProjectManager.ReadManifest(projectRoot);
        ProjectManager.Remove(projectRoot, manifest, libraryName);
    }

    private static void List(LibraryRepository repository)
    {
        var projectRoot = ProjectManager.FindProjectRoot(Directory.GetCurrentDirectory());
        if (projectRoot is null)
        {
            ListCentral(repository.List());
            return;
        }

        var manifest = ProjectManager.ReadManifest(projectRoot);
        Console.WriteLine($"Installed libraries for {manifest.Name}:");
        if (manifest.Libraries.Count == 0)
        {
            Console.WriteLine("  (none)");
            return;
        }

        foreach (var entry in manifest.Libraries.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            var path = ProjectManager.ResolveProjectPath(projectRoot, entry.Value.Path);
            var status = Directory.Exists(path) ? "installed" : "missing";
            Console.WriteLine($"  {entry.Key} {entry.Value.Version} [{status}] - {entry.Value.Path}");
        }
    }

    private static void ListAvailable(LibraryRepository repository)
    {
        var available = repository.List().Where(library => library.Versions.Length > 0).ToArray();
        Console.WriteLine("Available library releases:");
        if (available.Length == 0)
        {
            Console.WriteLine("  (none)");
            return;
        }
        ListCentral(available);
    }

    private static void ListCentral(IEnumerable<LibrarySummary> libraries)
    {
        var items = libraries.ToArray();
        Console.WriteLine("Libraries in the central repository:");
        if (items.Length == 0)
        {
            Console.WriteLine("  (none)");
            return;
        }

        foreach (var library in items)
            Console.WriteLine($"  {library.Manifest.Name} [development: {library.Manifest.DevelopmentStatus}] releases: {(library.Versions.Length == 0 ? "(none)" : string.Join(", ", library.Versions))}");
    }

    private static void PrintInfo(LibrarySummary library)
    {
        Console.WriteLine($"Name: {library.Manifest.Name}");
        Console.WriteLine($"Description: {library.Manifest.Description}");
        Console.WriteLine($"Development status: {library.Manifest.DevelopmentStatus}");
        Console.WriteLine($"Latest release: {(library.Versions.Length == 0 ? "(none)" : library.Versions[0])}");
        Console.WriteLine($"Available releases: {(library.Versions.Length == 0 ? "(none)" : string.Join(", ", library.Versions))}");
        Console.WriteLine($"Location: {library.Directory}");
    }

    private static void OpenManual(string editor, LibraryRepository repository, string libraryName)
    {
        var projectRoot = ProjectManager.FindProjectRoot(Directory.GetCurrentDirectory());
        string manual;
        if (projectRoot is not null)
        {
            var manifest = ProjectManager.ReadManifest(projectRoot);
            manual = ProjectManager.GetManualPath(projectRoot, manifest, libraryName);
        }
        else
        {
            var library = repository.RequireLibraryDirectory(libraryName);
            manual = Path.Combine(library, "development", "docs", "MANUAL.md");
            if (!File.Exists(manual))
                throw new AppException($"Manual not found for library '{libraryName}': '{manual}'.");
        }
        OpenEditor(editor, manual);
    }

    private static void OpenEditor(string editor, string target)
    {
        if (string.IsNullOrWhiteSpace(editor) ||
            editor.IndexOfAny(['"', '&', '|', '<', '>', '^', '%', '!', '\r', '\n']) >= 0)
            throw new AppException("The configured editor must be an executable name or path without quotes or shell metacharacters.");

        var startInfo = new ProcessStartInfo
        {
            FileName = editor,
            UseShellExecute = true
        };
        startInfo.ArgumentList.Add(Path.GetFullPath(target));
        if (Process.Start(startInfo) is null)
            throw new AppException($"Could not start editor '{editor}'.");
        Console.WriteLine($"Opened '{target}' in {editor}.");
    }

    private static int Configure(string[] args)
    {
        var config = LoadConfig();
        if (args.Length == 2 && args[1] == "show")
        {
            Console.WriteLine($"Config file: {GetConfigPath()}");
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(config, JsonFiles.Options));
            return 0;
        }

        if (args.Length != 3 || args[1] is not ("root" or "editor" or "compiler"))
            throw new AppException("Usage: anvil config show | config root PATH | config editor COMMAND | config compiler COMMAND");

        if (args[1] == "root")
        {
            if (string.IsNullOrWhiteSpace(args[2]))
                throw new AppException("Repository root cannot be empty.");
            config.Root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(args[2]));
        }
        else if (args[1] == "editor")
        {
            if (string.IsNullOrWhiteSpace(args[2]))
                throw new AppException("Editor command cannot be empty.");
            config.Editor = args[2];
        }
        else
        {
            if (string.IsNullOrWhiteSpace(args[2]))
                throw new AppException("Compiler command cannot be empty.");
            config.Compiler = args[2];
        }
        SaveConfig(config);
        Console.WriteLine($"Updated {args[1]} configuration.");
        return 0;
    }

    private static AppConfig LoadConfig()
    {
        var path = GetConfigPath();
        if (!File.Exists(path))
        {
            var legacyPath = GetLegacyConfigPath();
            if (File.Exists(legacyPath))
            {
                var migrated = ReadConfig(legacyPath);
                JsonFiles.WriteAtomic(path, migrated);
                Console.WriteLine($"Migrated configuration from '{legacyPath}' to '{path}'.");
                return migrated;
            }
            return new AppConfig();
        }

        return ReadConfig(path);
    }

    private static AppConfig ReadConfig(string path)
    {
        var config = JsonFiles.Read<AppConfig>(path);
        if (string.IsNullOrWhiteSpace(config.Root) || string.IsNullOrWhiteSpace(config.Editor) ||
            string.IsNullOrWhiteSpace(config.Compiler))
            throw new AppException($"Configuration file has an empty root, editor, or compiler: '{path}'.");
        config.Root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(config.Root));
        return config;
    }

    private static void SaveConfig(AppConfig config) =>
        JsonFiles.WriteAtomic(GetConfigPath(), config);

    private static string GetConfigPath()
    {
        var overridePath = Environment.GetEnvironmentVariable("ANVIL_CONFIG");
        if (string.IsNullOrWhiteSpace(overridePath))
            overridePath = Environment.GetEnvironmentVariable("CPP_LIB_CONFIG");
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Path.GetFullPath(overridePath);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            appData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(appData, "anvil", "config.json");
    }

    private static string GetLegacyConfigPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            appData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(appData, "cpp-lib", "config.json");
    }

    private static void RequireCount(string[] args, int minimum, int maximum, string usage)
    {
        if (args.Length < minimum || args.Length > maximum)
            throw new AppException($"Usage: anvil {usage}");
    }

    private static int Help(string[] args)
    {
        if (args.Length == 1 || args.Length == 2 && args[1] is "--help" or "-h")
            return PrintHelp();
        if (args.Length != 2)
            throw new AppException("Usage: anvil help [COMMAND|troubleshooting]");
        if (args[1] == "troubleshooting")
        {
            PrintTroubleshooting();
            return 0;
        }
        return PrintCommandHelp(args[1]);
    }

    private static int PrintHelp()
    {
        Console.WriteLine("""
            Anvil - local C++ source library manager

            USAGE
              anvil <command> [arguments] [options]
              anvil <command> --help
              anvil help <command>
              anvil help troubleshooting

            LIBRARY REPOSITORY
              create NAME [--description TEXT]   Create a library development tree
              open NAME                          Open its development directory
              release NAME VERSION               Create an immutable local snapshot
              list                               List libraries (repository or project)
              info NAME                          Show metadata and versions
              available                          List released libraries
              manual NAME                        Open a library manual
              delete NAME                        Delete a central library after confirmation

            PROJECT
              init [--name PROJECT]              Register the current directory
              include NAME [--version VERSION]   Copy a release into this project
              remove NAME                        Remove an installed library safely
              sources                            List source/include paths for manual builds
              build [SOURCE.cpp ...] [-o PATH]   Compile project and installed library sources
              list                               List installed libraries
              manual NAME                        Open an installed library manual

            CONFIGURATION AND DIAGNOSTICS
              config show                        Show effective settings
              config root PATH                   Set the central library repository
              config editor COMMAND              Set the editor executable
              config compiler COMMAND            Set the C++ compiler executable
              doctor                             Check configuration, repository, project and compiler
              --version                          Show Anvil version

            QUICK START
              anvil create AaravMath
              anvil release AaravMath 1.0.0
              cd C:\path\to\your\project
              anvil init
              anvil include AaravMath
              anvil build

            Run 'anvil help COMMAND' for arguments, examples, behavior, and common errors.
            Run 'anvil help troubleshooting' for fixes to frequent problems.
            Releases and installs are local source files; Anvil does not publish packages.
            """);
        return 0;
    }

    private static int PrintCommandHelp(string command)
    {
        var help = command switch
        {
            "create" => """
                anvil create NAME [--description TEXT]

                Create <repository>/<NAME>/development with include/, src/, tests/, docs/,
                docs/MANUAL.md, README.md, and library.json.

                NAME may contain letters, digits, '.', '_' and '-'. It must start with a
                letter or digit. Existing libraries are never overwritten.

                Examples:
                  anvil create AaravMath
                  anvil create AaravMath --description "Small reusable math utilities"

                Common errors: invalid library name; a library with that name already exists;
                the repository cannot be created or written.
                """,
            "open" => """
                anvil open NAME

                Open the library's development directory with the configured editor.
                Set the editor with 'anvil config editor COMMAND'.

                Example:
                  anvil open AaravMath

                Common errors: unknown library; editor is not installed or cannot be started.
                """,
            "release" => """
                anvil release NAME MAJOR.MINOR.PATCH

                Snapshot the library's development directory under releases/<version>.
                Versions must be numeric semantic versions such as 1.2.0. A version cannot
                be released twice. Files in a release are made read-only and SHA-256 hashes
                are recorded in release.json. The development copy is not changed.

                Example:
                  anvil release AaravMath 1.0.0

                Common errors: invalid version, missing development metadata, duplicate
                version, or a symbolic link/reserved release.json in the source tree.
                """,
            "list" => """
                anvil list

                In the central repository, list libraries, development status, and releases.
                Inside a registered project, list its installed libraries and versions.

                Examples:
                  anvil list
                  cd C:\path\to\your\project
                  anvil list
                """,
            "available" => """
                anvil available

                List central libraries that have at least one released version. Run this
                inside or outside a project.

                Example:
                  anvil available
                """,
            "info" => """
                anvil info NAME

                Show the library description, development status, latest release, all
                released versions, and central repository location.

                Example:
                  anvil info AaravMath
                """,
            "manual" => """
                anvil manual NAME

                Open the manual in the configured editor. In a registered project, Anvil
                opens that project's installed copy. Elsewhere, it opens the development
                manual from the central repository.

                Example:
                  anvil manual AaravMath

                Common errors: library is not installed in the current project or MANUAL.md
                does not exist.
                """,
            "delete" => """
                anvil delete NAME

                Permanently delete a library and all of its development and released files
                from the central library repository. Anvil asks for confirmation before
                deletion; answer 'y' to proceed. Any other answer cancels.

                Example:
                  anvil delete AaravMath

                This does not remove library copies already installed in projects.
                """,
            "init" => """
                anvil init [--name PROJECT]

                Register the current directory by creating anvil-project.json. This is
                required before 'include', 'build', 'sources', 'remove', and project manuals.
                Run it at the project root; commands also work from its subdirectories.

                Examples:
                  cd C:\path\to\your\project
                  anvil init
                  anvil init --name MyApplication

                Existing cpp-project.json manifests are automatically renamed and migrated
                the next time Anvil reads that project. If both old and new manifests exist,
                Anvil stops rather than guessing which one is authoritative.
                """,
            "include" => """
                anvil include NAME [--version VERSION]

                Copy the selected immutable release into my-lib/<NAME>, verify its SHA-256
                manifest, and register it in anvil-project.json. You must run 'anvil init'
                first. Without --version, the highest released version is selected.
                Existing files/installations are never overwritten.

                After installation, Anvil prints public include directives and build paths.

                Examples:
                  anvil init
                  anvil include AaravMath
                  anvil include AaravMath --version 1.0.0

                Common errors: no registered project, no releases, unknown version, damaged
                release, or an existing installation.
                """,
            "remove" => """
                anvil remove NAME

                Remove a project library and its manifest entry. Anvil verifies installed
                files against the release hashes. If files are missing or modified, it asks
                for confirmation; answer 'y' to proceed. Any other answer cancels.

                Example:
                  anvil remove AaravMath
                """,
            "build" => """
                anvil build [SOURCE.cpp ...] [-o OUTPUT]

                Compile the specified project translation units (or root main.cpp by
                default), plus every C++ source in each installed library's sourceDirs.
                Add each installed library's includeDirs automatically. The default compiler
                is g++ and the default language flag is -std=c++17.

                The default output is build/<project-name>.exe on Windows. Relative source
                and output paths are resolved from the registered project root. Library
                source paths should not be passed manually; Anvil discovers those.

                Examples:
                  anvil build
                  anvil build src\main.cpp src\app.cpp
                  anvil build src\main.cpp -o bin\app.exe
                  anvil config compiler C:\toolchain\bin\g++.exe

                Requires a GNU-compatible C++ compiler. For complete project-specific
                build configuration, use your normal build system instead.
                """,
            "sources" => """
                anvil sources

                List every C++ source file and public include directory declared by the
                libraries installed in this project. Paths are relative to the project root.
                The final lines show a copyable g++ example; run it from the project root,
                add your own project sources, and adjust the output as needed.

                Example:
                  anvil sources

                Headers are not source files: pass .cpp/.cc/.cxx/.c++ files to g++, and pass
                include directories with -I.
                """,
            "config" => """
                anvil config show
                anvil config root PATH
                anvil config editor COMMAND
                anvil config compiler COMMAND

                Show or change Anvil's settings. The default repository is
                %USERPROFILE%\dev\libraries\cpp. The default editor is 'code'; the default
                compiler is 'g++'. Paths containing spaces can be quoted in PowerShell.

                Examples:
                  anvil config show
                  anvil config root C:\Users\you\dev\libraries\cpp
                  anvil config editor code
                  anvil config compiler g++

                Settings live in %APPDATA%\anvil\config.json. The old cpp-lib config is
                copied forward automatically if the new config does not exist. Set
                ANVIL_CONFIG to use a different config file.
                """,
            "doctor" => """
                anvil doctor

                Check the active configuration, central repository, current project
                manifest, and configured compiler. Warnings include suggested next steps.
                This command does not modify libraries or build your project.

                Example:
                  anvil doctor
                """,
            "help" => """
                anvil --help
                anvil help [COMMAND|troubleshooting]
                anvil COMMAND --help

                Show the command overview, detailed help for one command, or common
                troubleshooting guidance.
                """,
            "troubleshooting" => null,
            _ => throw new AppException($"No help is available for '{command}'. Run 'anvil --help' to list commands.")
        };

        if (command == "troubleshooting")
            PrintTroubleshooting();
        else
            Console.WriteLine(help);
        return 0;
    }

    private static void PrintTroubleshooting()
    {
        Console.WriteLine("""
            ANVIL TROUBLESHOOTING

            "Not inside a registered project"
              Change to the project root and run 'anvil init' once. Confirm that
              anvil-project.json exists there.

            "undefined reference" / "unresolved external symbol"
              The header declares functions; the matching .cpp file contains their
              definitions. Run 'anvil build', or use 'anvil sources' to add every library
              source file to your own compiler command.

            "fatal error: ... No such file or directory"
              Add the library's public include directory with -I. 'anvil sources' prints
              the exact include directory and a sample command. Include headers from your
              own .cpp/.hpp files; do not pass headers as compiler source files.

            "'g++' is not recognized" / compiler could not start
              Install a GNU-compatible C++ toolchain and add it to PATH, or set its
              executable path with 'anvil config compiler PATH'. Then run 'anvil doctor'.

            "has no releases" / "release does not exist"
              In the central repository, run 'anvil list', then create a version with
              'anvil release NAME 1.0.0'. Release versions are immutable and unique.

            "integrity check failed"
              The central release files do not match release.json. Do not edit a release;
              fix the development copy and make a new versioned release instead.

            "already registered" / "installation path already exists"
              Anvil does not overwrite project files. Run 'anvil list' and inspect
              anvil-project.json and my-lib before taking any manual action.

            Need more detail?
              anvil COMMAND --help
              anvil config show
              anvil doctor
            """);
    }

    private static int Doctor(AppConfig config, LibraryRepository repository)
    {
        var warnings = 0;
        Console.WriteLine("Anvil diagnostic report");
        Console.WriteLine($"Config: {GetConfigPath()}");
        Console.WriteLine($"Repository: {repository.Root}");
        if (Directory.Exists(repository.Root))
        {
            try
            {
                var libraries = repository.List();
                Console.WriteLine($"[OK] Repository is accessible ({libraries.Count} libraries).");
            }
            catch (Exception ex) when (ex is AppException or InvalidDataException or IOException)
            {
                Console.WriteLine($"[FAIL] Repository check failed: {ex.Message}");
                warnings++;
            }
        }
        else
        {
            Console.WriteLine("[WARN] Repository directory does not exist yet; create a library to initialize it.");
            warnings++;
        }

        var projectRoot = ProjectManager.FindProjectRoot(Directory.GetCurrentDirectory());
        if (projectRoot is null)
        {
            Console.WriteLine("[INFO] Current directory is not inside a registered project. Run 'anvil init' for project commands.");
        }
        else
        {
            try
            {
                var project = ProjectManager.ReadManifest(projectRoot);
                Console.WriteLine($"[OK] Project '{project.Name}' is registered at '{projectRoot}' ({project.Libraries.Count} libraries).");
            }
            catch (Exception ex) when (ex is AppException or InvalidDataException or IOException)
            {
                Console.WriteLine($"[FAIL] Project manifest check failed: {ex.Message}");
                warnings++;
            }
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = config.Compiler,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("--version");
            using var process = Process.Start(startInfo)
                ?? throw new System.ComponentModel.Win32Exception($"Could not start '{config.Compiler}'.");
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            var standardError = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            var version = standardOutput.GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(version))
                version = standardError.GetAwaiter().GetResult();
            if (process.ExitCode == 0)
                Console.WriteLine($"[OK] Compiler '{config.Compiler}': {version.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "available"}");
            else
            {
                Console.WriteLine($"[WARN] Compiler '{config.Compiler}' exited with code {process.ExitCode} for --version.");
                warnings++;
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Console.WriteLine($"[WARN] Compiler '{config.Compiler}' could not be started: {ex.Message}");
            Console.WriteLine("       Install a GNU-compatible compiler or set it with 'anvil config compiler PATH'.");
            warnings++;
        }

        Console.WriteLine(warnings == 0
            ? "Diagnostics completed without problems."
            : $"Diagnostics found {warnings} warning(s) or error(s). See the suggested fixes above.");
        return warnings == 0 ? 0 : 1;
    }
}
