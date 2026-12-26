using System.Text.Json;
using System.Text.Json.Serialization;

namespace LumaFrame.Desktop;

public enum ThemeChoice { System, Light, Dark }
internal enum FolderSort { Name, Modified, Size }

internal sealed class Preferences
{
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public bool Filmstrip { get; set; } = true;
    public bool LoadFolder { get; set; }
    public bool Checkerboard { get; set; } = true;
    public bool OnePercentZoom { get; set; } = true;
    public bool AutoPlay { get; set; } = true;
    public bool Details { get; set; }
    public int SlideSeconds { get; set; } = 4;
    public FolderSort Sort { get; set; }
    public bool ReverseSort { get; set; }
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 790;
    public bool Maximized { get; set; }
    public List<string> Recents { get; set; } = [];
}

public sealed class PreferencesStore
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    internal Preferences Current { get; }

    public PreferencesStore(string? path = null)
    {
        var profile = Environment.GetEnvironmentVariable("LUMAFRAME_SETTINGS_DIR");
        _path = path ?? Path.Combine(string.IsNullOrWhiteSpace(profile)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumaFrame")
            : Path.GetFullPath(profile), "settings.json");
        Current = Load(_path);
        Current.Recents = (Current.Recents ?? []).Where(static p => !string.IsNullOrWhiteSpace(p)).Take(12).ToList();
        Current.Width = double.IsFinite(Current.Width) ? Math.Clamp(Current.Width, 680, 1920) : 1180;
        Current.Height = double.IsFinite(Current.Height) ? Math.Clamp(Current.Height, 500, 1200) : 790;
        Current.SlideSeconds = Math.Clamp(Current.SlideSeconds, 2, 15);
    }

    internal void Remember(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return;
        Current.Recents.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Current.Recents.Insert(0, path);
        if (Current.Recents.Count > 12) Current.Recents.RemoveRange(12, Current.Recents.Count - 12);
    }

    internal void Save()
    {
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(Current, Options));
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Preferences Load(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length <= 65_536) return JsonSerializer.Deserialize<Preferences>(file, Options) ?? new();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        return new();
    }
}

