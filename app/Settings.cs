using System.Text.Json;

namespace LeonidaLauncher;

// An error the page shows in the user's language: a code it knows, and a detail (a path, a key) to put in it.
sealed class AppError(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail;
}

// What the launcher remembers for one port.
sealed class PortPrefs
{
    public bool SeriesS { get; set; }
    public bool Intro { get; set; }
    public string Profile { get; set; } = "data";  // the data folder the game starts on (ports started by a script)
    // Ports with no launch script keep these here; the others have game-dir.txt and options.ini.
    public string GameDir { get; set; } = "";
    public string StreamBudget { get; set; } = "default";
    public string FgBackend { get; set; } = "ngx";
    public bool MfgUnlocker { get; set; }
    public bool Mods { get; set; } = true;        // the port loads its mods folder
    public bool? Ultrawide { get; set; }          // VODKA fills a screen that is not 16:9; unset: on when the screen is wider
    public string ResolutionBefore { get; set; } = "";  // LarpCity's own output size, put back when VI-Ultrawide is switched off
}

// The launcher's own settings, kept in %LOCALAPPDATA%\LeonidaLauncher\settings.json.
sealed class AppSettings
{
    public string Folder { get; set; } = "";
    public List<string> ExtraFolders { get; set; } = new();  // folders the user added by hand
    public string Language { get; set; } = "";               // empty: the system's
    public bool AutoUpdate { get; set; }                     // port updates install themselves
    public bool SyncSaves { get; set; }                      // the ports keep the same saves (copied before a start and after a stop)
    public string InstallFolder { get; set; } = "";          // where downloaded ports go; asked at the first install
    public Dictionary<string, PortPrefs> Ports { get; set; } = new();

    public static string AppFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeonidaLauncher");
    static string FilePath => Path.Combine(AppFolder, "settings.json");

    public PortPrefs For(string folder)
    {
        string key = Key(folder);
        if (!Ports.TryGetValue(key, out var p)) Ports[key] = p = new PortPrefs();
        return p;
    }

    static string Key(string folder) => Path.GetFullPath(folder).TrimEnd('\\').ToLowerInvariant();

    public void Forget(string folder) => Ports.Remove(Key(folder));

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); } catch { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppFolder);
        Files.WriteText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
