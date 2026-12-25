using System.Text.Json;
using System.Text.Json.Serialization;

namespace Anvil;

internal sealed class AppConfig
{
    public string Root { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "dev", "libraries", "cpp");
    public string Editor { get; set; } = "code";
    public string Compiler { get; set; } = "g++";
}

internal sealed class LibraryManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string DevelopmentStatus { get; set; } = "active";
    public string CurrentVersion { get; set; } = "0.1.0";
    public string LanguageStandard { get; set; } = "17";
    public string Type { get; set; } = "source";
    public List<string> IncludeDirs { get; set; } = ["include"];
    public List<string> SourceDirs { get; set; } = ["src"];
    public List<string> Dependencies { get; set; } = [];
    public List<string> Platforms { get; set; } = ["windows", "linux"];
}

internal sealed class ReleaseManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string CreatedUtc { get; set; } = "";
    public Dictionary<string, string>? Files { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class ProjectManifest
{
    public string Name { get; set; } = "";
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, InstalledLibrary> Libraries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class InstalledLibrary
{
    public string Version { get; set; } = "";
    public string Path { get; set; } = "";
    public string ReleaseHash { get; set; } = "";
}

internal static class JsonFiles
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    internal static T Read<T>(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException($"'{path}' contains an empty JSON document.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid JSON in '{path}': {ex.Message}", ex);
        }
    }

    internal static void WriteAtomic<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options) + Environment.NewLine);
            File.Move(temporary, path, true);
        }
        catch
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
            throw;
        }
    }
}

internal sealed class AppException(string message) : Exception(message);

internal readonly record struct SemanticVersion(string Text, System.Numerics.BigInteger Major,
    System.Numerics.BigInteger Minor, System.Numerics.BigInteger Patch) : IComparable<SemanticVersion>
{
    private static readonly System.Text.RegularExpressions.Regex Pattern = new(
        @"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static SemanticVersion Parse(string value)
    {
        var match = Pattern.Match(value);
        if (!match.Success)
            throw new AppException($"Invalid version '{value}'. Use MAJOR.MINOR.PATCH (for example, 1.2.0).");

        return new SemanticVersion(value,
            System.Numerics.BigInteger.Parse(match.Groups[1].Value),
            System.Numerics.BigInteger.Parse(match.Groups[2].Value),
            System.Numerics.BigInteger.Parse(match.Groups[3].Value));
    }

    public int CompareTo(SemanticVersion other)
    {
        var result = Major.CompareTo(other.Major);
        if (result == 0) result = Minor.CompareTo(other.Minor);
        if (result == 0) result = Patch.CompareTo(other.Patch);
        return result;
    }
}
