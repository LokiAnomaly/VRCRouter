using System.Text.Json;

namespace VRCRouter;

public static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Throws InvalidDataException if the file is damaged or from a newer version.</summary>
    public static T Read<T>(string path) where T : class
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("version", out var v) || !v.TryGetInt32(out var version))
                throw new InvalidDataException($"{path} has no version number.");
            if (version != 1) throw new InvalidDataException($"{path} has unsupported version {version}.");
            return doc.RootElement.Deserialize<T>(Options) ?? throw new InvalidDataException($"{path} is empty.");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException($"{path} is damaged: {e.Message}", e);
        }
    }

    public static void Write<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>The routes folder. A file that cannot be read is reported and never overwritten.</summary>
public sealed class RouteStore
{
    private readonly string _folder;
    public RouteStore(string folder) => _folder = folder;

    private string PathOf(string name) => Path.Combine(_folder, name + ".json");

    public (List<Route> Routes, List<string> Problems) Load()
    {
        var routes = new List<Route>();
        var problems = new List<string>();
        Directory.CreateDirectory(_folder);
        foreach (var file in Directory.GetFiles(_folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var route = JsonFile.Read<Route>(file);
                route.Name = Path.GetFileNameWithoutExtension(file);
                route.OutputAddress ??= "";
                route.AutostartPath ??= "";
                route.AutostartArgs ??= "";
                route.AutocloseName ??= "";
                routes.Add(route);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                problems.Add(e.Message);
            }
        }
        return (routes, problems);
    }

    // Windows rules, applied on every OS so that behaviour does not differ.
    private static readonly char[] BadCharacters = "<>:\"/\\|?*".ToCharArray();
    private static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3"];

    /// <summary>Null if the name can be used for a new or renamed route.</summary>
    public string? CheckNewName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Give the route a name.";
        if (name != name.Trim() || name.EndsWith('.') || name.IndexOfAny(BadCharacters) >= 0 || name.Any(char.IsControl) || name.Length > 80)
            return "That name has characters that cannot be used in a file name.";
        if (Reserved.Contains(name.Split('.')[0], StringComparer.OrdinalIgnoreCase)) return "Windows reserves that name.";
        if (Directory.Exists(_folder) && Directory.GetFiles(_folder, "*.json")
                .Any(f => Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase)))
            return "A route with that name already exists.";
        return null;
    }

    public void Save(Route route)
    {
        Directory.CreateDirectory(_folder);
        JsonFile.Write(PathOf(route.Name), route);
    }

    public void Delete(Route route) => File.Delete(PathOf(route.Name));

    public void Rename(Route route, string newName)
    {
        if (newName == route.Name) return;
        if (!newName.Equals(route.Name, StringComparison.OrdinalIgnoreCase) && CheckNewName(newName) is { } error)
            throw new IOException(error);
        File.Move(PathOf(route.Name), PathOf(newName));
        route.Name = newName;
    }
}
