using System.Text.Json;

namespace Rennart.TrackRoom.Desktop.Services;

public sealed class AppSettings
{
    public string? LastCatalogPath { get; set; }
    public string Theme { get; set; } = "Dark";
    public bool NormalizeWaveforms { get; set; }
    public double NavigationWidth { get; set; } = 285;
    public double InspectorWidth { get; set; } = 270;
    public double PlayerHeight { get; set; } = 154;
    public string? FontFamily { get; set; }
    public double FontSize { get; set; } = 14;
    public Dictionary<string, ColumnSettings> Columns { get; set; } = [];
    public Dictionary<string, NavigationSettings> LastNavigation { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rennart", "TrackRoom", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new AppSettings()
                : new AppSettings();
        }
        catch { return new AppSettings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

public sealed class ColumnSettings
{
    public int DisplayIndex { get; set; }
    public double Width { get; set; }
    public bool IsVisible { get; set; } = true;
}

public sealed class NavigationSettings
{
    public Guid Id { get; set; }
    public bool IsFolder { get; set; }
}
