using System.Text.Json;
using VXChat.Models;

namespace VXChat.Services;

/// <summary>
/// Persists per-space layout state to a JSON file.
/// </summary>
public class SettingsService
{
    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VXChat");

    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public Dictionary<string, PersistedSpaceLayout> LoadLayouts()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new();
            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<PersistedSettings>(json, JsonOptions);
            return settings?.SpaceLayouts ?? new();
        }
        catch
        {
            return new();
        }
    }

    public void SaveLayouts(Dictionary<string, PersistedSpaceLayout> layouts)
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            var settings = new PersistedSettings { SpaceLayouts = layouts };
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Silently ignore write failures for now
        }
    }
}

public class PersistedSettings
{
    public Dictionary<string, PersistedSpaceLayout> SpaceLayouts { get; set; } = new();
}

public class PersistedSpaceLayout
{
    public string? SelectedRoomId { get; set; }
    public List<PersistedTabInfo> OpenTabs { get; set; } = new();
    public string? ActiveTabId { get; set; }
    public List<PersistedTabInfo> OpenThreadTabs { get; set; } = new();
    public string? ActiveThreadTabId { get; set; }
    public double SplitterLeftRatio { get; set; }
    public double SplitterRightRatio { get; set; }
}

public class PersistedTabInfo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string RoomId { get; set; } = "";
    public bool IsThread { get; set; }
    public string? ParentEventId { get; set; }
}
