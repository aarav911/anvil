using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Anvil;

internal static class FileIntegrity
{
    internal static Dictionary<string, string> HashFiles(string root)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in EnumerateFiles(root))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Equals("release.json", StringComparison.Ordinal))
                throw new AppException("The development directory already contains reserved file 'release.json'.");
            hashes.Add(relative, HashFile(file));
        }
        return hashes;
    }

    internal static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    internal static Dictionary<string, string> ReadAndVerifyRelease(string releaseDirectory, string expectedName,
        string expectedVersion)
    {
        var manifestPath = Path.Combine(releaseDirectory, "release.json");
        if (!File.Exists(manifestPath))
            throw new AppException($"Release manifest is missing: '{manifestPath}'.");

        var manifest = JsonFiles.Read<ReleaseManifest>(manifestPath);
        if (manifest.SchemaVersion != 1 || manifest.Name != expectedName || manifest.Version != expectedVersion ||
            manifest.Files is null)
            throw new AppException($"Release metadata does not match {expectedName} {expectedVersion}.");

        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in manifest.Files)
        {
            var relative = ValidateRelativeFile(entry.Key);
            if (entry.Value is null ||
                !Regex.IsMatch(entry.Value, "^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant))
                throw new AppException($"Invalid SHA-256 digest in release manifest for '{entry.Key}'.");
            if (!expected.TryAdd(relative, entry.Value))
                throw new AppException($"Duplicate file entry in release manifest: '{entry.Key}'.");
        }

        var actual = EnumerateFiles(releaseDirectory)
            .Select(path => Path.GetRelativePath(releaseDirectory, path).Replace('\\', '/'))
            .Where(path => !path.Equals("release.json", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        if (!actual.SetEquals(expected.Keys))
            throw new AppException("Release files do not match the release manifest (missing or unexpected files).");

        foreach (var entry in expected)
        {
            var file = ResolveSafePath(releaseDirectory, entry.Key);
            if (!HashFile(file).Equals(entry.Value, StringComparison.OrdinalIgnoreCase))
                throw new AppException($"Release integrity check failed for '{entry.Key}'.");
        }

        return expected;
    }

    internal static bool IsInstalledCopyUnmodified(string installDirectory, string releaseHash,
        string name, string version)
    {
        var releaseManifest = Path.Combine(installDirectory, "release.json");
        if (!File.Exists(releaseManifest) ||
            !HashFile(releaseManifest).Equals(releaseHash, StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            ReadAndVerifyRelease(installDirectory, name, version);
            return true;
        }
        catch (AppException)
        {
            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    internal static string ValidateRelativeFile(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || Path.IsPathRooted(relative))
            throw new AppException($"Unsafe path in release manifest: '{relative}'.");

        var parts = relative.Split('/');
        if (parts.Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':')))
            throw new AppException($"Unsafe path in release manifest: '{relative}'.");
        return relative;
    }

    internal static string ResolveSafePath(string root, string relative)
    {
        ValidateRelativeFile(relative);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new AppException($"Path escapes its library directory: '{relative}'.");
        return fullPath;
    }

    internal static IEnumerable<string> EnumerateFiles(string root)
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new AppException($"Symbolic links are not supported in library snapshots: '{root}'.");
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var directory in Directory.EnumerateDirectories(current))
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new AppException($"Symbolic links are not supported in library snapshots: '{directory}'.");
                pending.Push(directory);
            }

            foreach (var file in Directory.EnumerateFiles(current))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new AppException($"Symbolic links are not supported in library snapshots: '{file}'.");
                yield return file;
            }
        }
    }

    internal static void CopyDirectory(string source, string destination)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new AppException($"Symbolic links are not supported in library snapshots: '{source}'.");
        Directory.CreateDirectory(destination);
        var pending = new Stack<(string Source, string Destination)>();
        pending.Push((source, destination));
        while (pending.Count > 0)
        {
            var (sourceDirectory, destinationDirectory) = pending.Pop();
            foreach (var directory in Directory.EnumerateDirectories(sourceDirectory))
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new AppException($"Symbolic links are not supported in library snapshots: '{directory}'.");
                var targetDirectory = Path.Combine(destinationDirectory, Path.GetFileName(directory));
                Directory.CreateDirectory(targetDirectory);
                pending.Push((directory, targetDirectory));
            }

            foreach (var file in Directory.EnumerateFiles(sourceDirectory))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new AppException($"Symbolic links are not supported in library snapshots: '{file}'.");
                var target = Path.Combine(destinationDirectory, Path.GetFileName(file));
                File.Copy(file, target);
                File.SetAttributes(target, FileAttributes.Normal);
            }
        }
    }

    internal static void MakeFilesReadOnly(string directory)
    {
        foreach (var file in EnumerateFiles(directory))
            File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
    }

    internal static void DeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            return;

        foreach (var file in EnumerateFiles(directory))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(directory, true);
    }
}
