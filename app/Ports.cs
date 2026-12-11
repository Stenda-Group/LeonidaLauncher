using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LeonidaLauncher;

// A port of the larp family found on this PC. Kind: LarpCity, larp, CNF, VODKA.
// Core: its program (bin\larp.exe, vodka.exe...). Script: it comes with bin\launch.ps1, which starts the game its own way.
sealed record PortInfo(string Folder, string Kind, string Version, string Core, bool Script);

static class Ports
{
    public const string GameExe = "game_scarlett_master.exe";
    static readonly string[] Cores = { @"bin\larp.exe", "larp.exe", @"bin\vodka.exe", "vodka.exe" };
    public static readonly string[] ProcessNames = { "larp", "vodka", "game_scarlett_master" };

    // What this folder holds, or null when it is not a port.
    public static PortInfo? Inspect(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        string? exe = Cores.FirstOrDefault(f => File.Exists(Path.Combine(folder, f)));
        if (exe == null) return null;
        // The bin folder of a port is that port, not another one.
        string? parent = Path.GetDirectoryName(folder);
        if (!exe.Contains('\\') && parent != null && Path.GetFileName(folder).Equals("bin", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(parent, "bin", exe))) return null;
        string kind = exe.Contains("vodka") ? "VODKA" : "larp", version = "";
        string build = Path.Combine(folder, "BUILD.txt"), readme = Path.Combine(folder, "README.txt");
        string head = (File.Exists(build) ? File.ReadLines(build).FirstOrDefault() : null)
                      ?? (File.Exists(readme) ? File.ReadLines(readme).FirstOrDefault() : null) ?? "";
        if (head.Contains("CNF", StringComparison.OrdinalIgnoreCase)) kind = "CNF";
        else if (head.Contains("LarpCity")) kind = "LarpCity";
        var m = Regex.Match(head, @"v(\d+\.\d+\.\d+[\w.-]*)");
        if (m.Success) version = m.Groups[1].Value;
        else if (kind == "VODKA" && VodkaVersion(folder) is { } v) version = v;
        else
        {
            try { version = FileVersionInfo.GetVersionInfo(Path.Combine(folder, exe)).ProductVersion ?? ""; } catch { }
        }
        return new PortInfo(folder, kind, version, Path.Combine(folder, exe), File.Exists(Path.Combine(folder, @"bin\launch.ps1")));
    }

    // VODKA names its version at the top of its CHANGELOG.md ("## 0.5.5 - ..."); its program carries none.
    static string? VodkaVersion(string folder)
    {
        try
        {
            var m = File.ReadLines(Path.Combine(folder, "CHANGELOG.md")).Take(30).Select(l => Regex.Match(l, @"^##\s*v?(\d+\.\d+\.\d+)")).FirstOrDefault(x => x.Success);
            return m?.Groups[1].Value;
        }
        catch (IOException) { return null; }
    }

    // Every port on this PC: running ones first, then a walk of the fixed drives (a few levels deep, ~10 s at most).
    public static List<PortInfo> Scan(IEnumerable<string> extra)
    {
        var found = new Dictionary<string, PortInfo>(StringComparer.OrdinalIgnoreCase);
        void Try(string? folder)
        {
            if (folder == null) return;
            var p = Inspect(folder);
            if (p != null) found[p.Folder] = p;
        }
        foreach (var e in extra) Try(e);
        foreach (var name in new[] { "larp", "vodka" })
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    string? dir = Path.GetDirectoryName(proc.MainModule?.FileName);
                    Try(dir);
                    Try(Path.GetDirectoryName(dir));  // bin\larp.exe
                }
                catch { }
                finally { proc.Dispose(); }
            }

        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "ProgramData", "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs", "AppData",
            "node_modules", ".git", "WinSxS", "cache", "shader-replace", "Microsoft", "Packages", "WindowsApps" };
        var deadline = Stopwatch.StartNew();
        var queue = new Queue<(string dir, int depth)>();
        // Where people unzip things first (deeper than the drive walk reaches), then every fixed drive.
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        foreach (var f in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Desktop), downloads,
                     Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) }.Where(Directory.Exists))
            queue.Enqueue((f, 1));
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            queue.Enqueue((d.RootDirectory.FullName, 0));
        while (queue.Count > 0 && deadline.ElapsedMilliseconds < 10000)
        {
            var (dir, depth) = queue.Dequeue();
            Try(dir);
            if (depth >= 4) continue;
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var info = new DirectoryInfo(sub);
                    if (skip.Contains(info.Name) || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch { }
        }
        // The newest version first, then the most recently used.
        return found.Values.OrderByDescending(p => VersionKey(p.Version)).ThenByDescending(LastUse).ToList();
    }

    static Version VersionKey(string v)
    {
        var m = Regex.Match(v, @"^\d+(\.\d+){1,3}");
        bool preview = v.Contains('-');  // 1.3.0-rc.1 comes before 1.3.0
        return m.Success && Version.TryParse(m.Value, out var r)
            ? new Version(r.Major, Math.Max(r.Minor, 0), Math.Max(r.Build, 0), preview ? 0 : 1)
            : new Version(0, 0);
    }

    static DateTime LastUse(PortInfo p)
    {
        try
        {
            return new[] { p.Core, Path.Combine(p.Folder, @"logs\play.log") }.Where(File.Exists)
                .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
        }
        catch { return DateTime.MinValue; }
    }

    // Why a port's folder must not be sent to the Recycle Bin, or null: a drive's root, or a folder that holds the game.
    public static string? RemovalBlocker(string folder, IEnumerable<string> gameDirs)
    {
        string full = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        if (Path.GetDirectoryName(full.TrimEnd('\\')) == null) return "bad_path";
        if (GameDirValid(folder)) return "holds_game";
        foreach (var game in gameDirs.Where(GameDirValid))
            if ((Path.GetFullPath(game).TrimEnd('\\') + "\\").StartsWith(full, StringComparison.OrdinalIgnoreCase)) return "holds_game";
        return null;
    }

    // Where the port reads its mods: beside options.ini for a script port, beside its program otherwise.
    public static string ModsDir(PortInfo p) => Path.Combine(p.Script ? p.Folder : Path.GetDirectoryName(p.Core)!, "mods");

    public static bool GameRunning()
    {
        // For trials on a throw-away port while a real game runs on this PC.
        if (Environment.GetEnvironmentVariable("LEONIDA_TEST_NO_GAME") == "1") return false;
        foreach (var name in ProcessNames)
        {
            var processes = Process.GetProcessesByName(name);
            try { if (processes.Any(p => !p.HasExited)) return true; }
            catch { }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        return false;
    }

    // The switches the port's launch script takes (param([switch]$Intro, [switch]$SeriesS) in LarpCity).
    public static HashSet<string> ScriptSwitches(PortInfo p)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!p.Script) return set;
        try
        {
            string head = string.Join("\n", File.ReadLines(Path.Combine(p.Folder, @"bin\launch.ps1")).Take(40));
            foreach (Match m in Regex.Matches(Regex.Match(head, @"(?im)^\s*param\((.*)\)\s*$").Groups[1].Value, @"\[switch\]\s*\$(\w+)"))
                set.Add(m.Groups[1].Value);
        }
        catch (IOException) { }
        return set;
    }

    // The data folders a script port can start on: "data" and its "data-*" neighbours (each holds saves and settings).
    public static List<string> Profiles(PortInfo p)
    {
        var list = new List<string> { "data" };
        if (!p.Script) return list;
        try
        {
            list.AddRange(Directory.EnumerateDirectories(p.Folder, "data-*").Select(Path.GetFileName).OfType<string>()
                .Where(n => Regex.IsMatch(n, @"\Adata-[\w.-]+\z")).Order(StringComparer.OrdinalIgnoreCase));
        }
        catch (IOException) { }
        return list;
    }

    static readonly Dictionary<string, string> CoreDataDirs = new(StringComparer.OrdinalIgnoreCase);

    // Where the port keeps its saves and settings. A script port: the chosen folder beside the script.
    // Another one: what its program answers to "config" (%LOCALAPPDATA%\larp\data unless the user set LARP_DATA_DIR).
    public static string DataDir(PortInfo p, string profile)
    {
        if (p.Script) return Files.Guarded(p.Folder, Profiles(p).Contains(profile, StringComparer.OrdinalIgnoreCase) ? profile : "data");
        lock (CoreDataDirs)
        {
            if (CoreDataDirs.TryGetValue(p.Core, out var known)) return known;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"larp\data");
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(p.Core, "config")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
                var reading = proc.StandardOutput.ReadToEndAsync();
                if (proc.WaitForExit(5000) && reading.Wait(1000))
                {
                    var m = Regex.Match(reading.Result, @"(?m)^data_dir\s*:\s*(.+?)\s*$");
                    if (m.Success && Path.IsPathFullyQualified(m.Groups[1].Value)) dir = m.Groups[1].Value;
                }
                else try { proc.Kill(); } catch { }
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
            return CoreDataDirs[p.Core] = dir;
        }
    }

    // The folder of the title inside a data folder (data\7952987A): the one that has settings.ini, else the only one.
    public static string? TitleDir(string dataDir)
    {
        try
        {
            var subs = Directory.GetDirectories(dataDir);
            return subs.FirstOrDefault(d => File.Exists(Path.Combine(d, "settings.ini"))) ?? (subs.Length == 1 ? subs[0] : null);
        }
        catch (IOException) { return null; }
    }

    public static string GameDir(PortInfo p, PortPrefs prefs)
    {
        if (!p.Script) return prefs.GameDir;
        try { return File.ReadLines(Path.Combine(p.Folder, "game-dir.txt")).FirstOrDefault()?.Trim() ?? ""; }
        catch (IOException) { return ""; }
    }

    public static bool GameDirValid(string dir)
    {
        try { return Path.IsPathFullyQualified(dir) && File.Exists(Path.Combine(dir, GameExe)); }
        catch (ArgumentException) { return false; }
    }

    public static void SetGameDir(PortInfo p, PortPrefs prefs, string dir)
    {
        if (!GameDirValid(dir)) throw new AppError("no_game", dir);
        // As configure.cmd writes it: with a UTF-8 mark, which Windows PowerShell needs to read an accent in the path.
        if (p.Script) File.WriteAllText(Path.Combine(p.Folder, "game-dir.txt"), dir + Environment.NewLine, new System.Text.UTF8Encoding(true));
        else prefs.GameDir = dir;
    }
}
