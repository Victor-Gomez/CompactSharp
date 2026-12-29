using System.Text.Json;
using CompactSharp.Core.Compression;

namespace CompactSharp.Services;

/// <summary>Persisted user settings and session state, stored as JSON under %LocalAppData%.</summary>
public sealed class AppSettings
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CompactSharp");

    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // --- Options ---
    public CompressionAlgorithm Algorithm { get; set; } = CompressionAlgorithm.Xpress8K;
    public bool SkipIncompressible { get; set; } = true;
    public bool SkipTinyFiles { get; set; } = true;
    public bool HddMode { get; set; }
    public bool EstimateSavings { get; set; } = true;
    public double MinSavingsPercent { get; set; } = 15;

    /// <summary>UI theme: "Default" (follow system), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "Default";

    // --- Session ---
    public string? LastFolder { get; set; }
    public List<string> RecentFolders { get; set; } = [];

    /// <summary>User-editable exclude patterns (glob, gitignore-style). Null = use built-in defaults.</summary>
    public List<string>? ExcludePatterns { get; set; }

    // --- Window bounds (normal / restored rectangle) ---
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public int WindowX { get; set; } = int.MinValue;
    public int WindowY { get; set; } = int.MinValue;

    /// <summary>Whether the window was maximized when last closed.</summary>
    public bool WindowMaximized { get; set; }

    public const int MaxRecent = 8;

    /// <summary>Adds a folder to the front of the recents list, de-duplicated and capped.</summary>
    public void PushRecent(string folder)
    {
        RecentFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        RecentFolders.Insert(0, folder);
        if (RecentFolders.Count > MaxRecent)
        {
            RecentFolders.RemoveRange(MaxRecent, RecentFolders.Count - MaxRecent);
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
        }
        catch
        {
            // Corrupt or unreadable — fall back to defaults.
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Best-effort; never let a settings write crash the app.
        }
    }
}
