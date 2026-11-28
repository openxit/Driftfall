using System.IO;
using System.Text.Json;

namespace Driftfall.Models;

public enum TaskbarBehavior
{
    AccumulateOnTaskbar = 0,
    AccumulateOnScreenBottom = 1,
    PassThrough = 2
}

public sealed class SnowSettings
{
    public double FallSpeed { get; set; } = 1.0;          // 0.25x .. 3.0x
    public double Intensity { get; set; } = 1.0;          // 0.15x .. 3.0x
    public double WindStrength { get; set; } = 0.25;      // -1.5 .. 1.5
    public int MaxFlakes { get; set; } = 420;             // 60 .. 1200
    public double MaxPileHeight { get; set; } = 64.0;     // 16 .. 150 px (Snow Limit)
    public bool NoSnowLimit { get; set; } = false;        // Allow snow to fill the entire screen
    public TaskbarBehavior TaskbarMode { get; set; } = TaskbarBehavior.AccumulateOnTaskbar;
    public bool LandOnWindows { get; set; } = true;
    public bool HideInFullscreenApps { get; set; } = false; // Default OFF as requested
    public bool AutoDespawn { get; set; } = false;        // Default OFF so rich snowbanks build up
    public double DespawnRate { get; set; } = 0.12;       // 0.02 .. 1.5 px/s gentle melt
    public bool InteractiveSnowballs { get; set; } = true;
    public bool AutostartWithWindows { get; set; } = false;
    public int TargetFps { get; set; } = 60;              // 30 or 60

    private static readonly string SettingsDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Driftfall");
    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static SnowSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<SnowSettings>(json, JsonOptions);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch
        {
            // Fallback to defaults if corrupted
        }
        return new SnowSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Ignore write errors
        }
    }

    public SnowSettings Clone() => (SnowSettings)MemberwiseClone();
}
