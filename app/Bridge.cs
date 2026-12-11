using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LeonidaLauncher;

// What the page asks of the app. Most actions return the full state, so the page just redraws.
sealed class Bridge
{
    public static readonly string Version = SelfUpdate.Current.ToString(3);  // the csproj's <Version>
    readonly AppSettings _s = AppSettings.Load();
    readonly object _lock = new();
    readonly Gpu _gpu = Catalog.DetectGpu();
    List<PortInfo> _ports = new();
    bool _scanned;
    readonly List<string> _log = new();
    Process? _game;
    // One long job at a time (install, update, Streamline): what it is, on what, how far.
    string? _task;
    string _taskDetail = "";
    int _taskPercent = -1;
    string _update = "idle", _updateDetail = "";
    string? _available;               // the newer version found for the selected port
    public Func<string, string?> PickFolder = _ => null;

    static string LogFile => Path.Combine(AppSettings.AppFolder, "launcher.log");

    public object? Handle(string action, JsonObject m)
    {
        // The slow ones run outside the lock; the page keeps asking for the state meanwhile.
        switch (action)
        {
            case "scan":
                var found = Ports.Scan(_s.ExtraFolders.Append(_s.Folder));
                lock (_lock)
                {
                    _ports = found;
                    _scanned = true;
                    if (Ports.Inspect(_s.Folder) == null && found.Count > 0) _s.Folder = found[0].Folder;
                    _s.Save();
                    return State();
                }
            case "catalog": return CatalogState();
            case "install": Install(m["id"]?.GetValue<string>() ?? ""); lock (_lock) return State();
            case "checkUpdate": Update(install: false); lock (_lock) return State();
            case "installUpdate": Update(install: true); lock (_lock) return State();
            case "rollback": Rollback(); lock (_lock) return State();
            case "fg": SetFgBackend(m["backend"]?.GetValue<string>() ?? ""); lock (_lock) return State();
            case "runtimes": Runtimes(); lock (_lock) return State();
            case "mfg": SetMfg(m["on"]?.GetValue<bool>() ?? false); lock (_lock) return State();
            case "extra": InstallExtra(m["id"]?.GetValue<string>() ?? ""); lock (_lock) return State();
            case "saves": return SavesState();
        }

        lock (_lock)
        {
            switch (action)
            {
                case "state":
                    return State();
                case "select":
                    Select(Ports.Inspect(m["folder"]?.GetValue<string>() ?? "") ?? throw new AppError("not_a_port"));
                    return State();
                case "addFolder":
                    string? picked = PickFolder(_s.Folder);
                    if (picked == null) return State();
                    // The user may pick the bin folder or a parent folder: look one level around.
                    var port = new[] { picked, Path.GetDirectoryName(picked) }.Concat(Subfolders(picked))
                        .Select(f => f == null ? null : Ports.Inspect(f)).FirstOrDefault(p => p != null) ?? throw new AppError("not_a_port", picked);
                    if (!_s.ExtraFolders.Contains(port.Folder, StringComparer.OrdinalIgnoreCase)) _s.ExtraFolders.Add(port.Folder);
                    Select(port);
                    return State();
                case "prefs":
                    if (m["language"]?.GetValue<string>() is { } language) _s.Language = language;
                    if (Selected() is { } current)
                    {
                        var prefs = _s.For(current.Folder);
                        if (m["seriesS"] is { } s) prefs.SeriesS = s.GetValue<bool>();
                        if (m["intro"] is { } i) prefs.Intro = i.GetValue<bool>();
                        if (m["autoUpdate"] is { } a) prefs.AutoUpdate = a.GetValue<bool>();
                        if (m["profile"]?.GetValue<string>() is { } profile && Ports.Profiles(current).Contains(profile, StringComparer.OrdinalIgnoreCase)) prefs.Profile = profile;
                        if (m["streamBudget"]?.GetValue<string>() is { } budget && (budget == "default" || (int.TryParse(budget, out int mb) && mb is > 0 and <= 9_999_999))) prefs.StreamBudget = budget;
                    }
                    _s.Save();
                    return State();
                case "gameDir":
                    var target = RequirePort();
                    string? dir = PickFolder(Ports.GameDir(target, _s.For(target.Folder)));
                    if (dir == null) return State();
                    // The folder itself or, picked one level too high, the one sub-folder that holds the game.
                    dir = new[] { dir }.Concat(Subfolders(dir)).FirstOrDefault(Ports.GameDirValid) ?? throw new AppError("no_game", dir);
                    Ports.SetGameDir(target, _s.For(target.Folder), dir);
                    _s.Save();
                    return State();
                case "play":
                    Play();
                    return State();
                case "config":
                    return ConfigState();
                case "saveOptions":
                    var changes = (m["changes"] as JsonArray ?? new JsonArray()).Select(c => new OptionChange(
                        c?["file"]?.GetValue<string>() ?? "", c?["key"]?.GetValue<string>() ?? "",
                        c?["original"]?.GetValue<string>() ?? "", c?["value"]?.GetValue<string>() ?? "")).ToList();
                    Config().SaveOptions(changes);
                    Log($"settings saved: {string.Join(", ", changes.Select(c => $"{c.Key} = {c.Value}"))}");
                    return ConfigState();
                case "saveControls":
                    Config().SaveControls(m["previous"]?.GetValue<string>() ?? "", (m["text"]?.GetValue<string>() ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"));
                    Log("controls.ini saved");
                    return ConfigState();
                case "saveToggle":
                case "saveImport":
                    ChangeSaves(action, m);
                    return SavesState();
                case "open":
                    Open(m["what"]?.GetValue<string>() ?? "");
                    return null;
                default:
                    throw new AppError("unexpected", action);
            }
        }
    }

    // ---------------------------------------------------------------- ports

    PortInfo? Selected() => Ports.Inspect(_s.Folder);
    PortInfo RequirePort() => Selected() ?? throw new AppError("no_port");

    void Select(PortInfo port)
    {
        _s.Folder = port.Folder;
        _ports.RemoveAll(p => p.Folder.Equals(port.Folder, StringComparison.OrdinalIgnoreCase));
        _ports.Insert(0, port);
        _update = "idle";
        _available = null;
        // A port that takes the game folder from us (no script, no game-dir.txt) starts with the one another port uses.
        if (!port.Script && !Ports.GameDirValid(_s.For(port.Folder).GameDir)
            && _ports.Select(p => Ports.GameDir(p, _s.For(p.Folder))).FirstOrDefault(Ports.GameDirValid) is { } game)
            _s.For(port.Folder).GameDir = game;
        _s.Save();
    }

    static IEnumerable<string> Subfolders(string folder)
    {
        try { return Directory.GetDirectories(folder); } catch { return Array.Empty<string>(); }
    }

    static string StoreOf(PortInfo port)
    {
        string id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(port.Folder.ToLowerInvariant())))[..12];
        return Path.Combine(AppSettings.AppFolder, "ports", id);
    }

    GameConfig Config(PortInfo? port = null)
    {
        port ??= RequirePort();
        return new GameConfig(port, Ports.DataDir(port, _s.For(port.Folder).Profile), StoreOf(port), Ports.GameRunning);
    }

    object ConfigState()
    {
        var config = Config();
        var port = RequirePort();
        return new
        {
            options = config.LoadOptions(),
            controls = config.PathOf("controls") is { } c && File.Exists(c) ? config.Read("controls") : null,
            hasExample = File.Exists(Path.Combine(port.Folder, "controls.example.ini")),
            settingsFile = config.PathOf("settings"),
            running = Ports.GameRunning(),
        };
    }

    // ---------------------------------------------------------------- long jobs

    void Log(string line)
    {
        lock (_log)
        {
            _log.Add($"{DateTime.Now:HH:mm:ss}  {line}");
            if (_log.Count > 400) _log.RemoveRange(0, 100);
        }
        try
        {
            Directory.CreateDirectory(AppSettings.AppFolder);
            File.AppendAllText(LogFile, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {line}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Runs one job, the only one at that moment; its progress is in the state the page reads.
    void Job(string kind, string detail, Action<Action<int>> work)
    {
        lock (_lock)
        {
            if (_task != null) throw new AppError("busy");
            (_task, _taskDetail, _taskPercent) = (kind, detail, -1);
        }
        Log($"{kind}: {detail}");
        try { work(p => _taskPercent = p); }
        catch (Exception ex)
        {
            Log($"{kind} failed: {(ex is AppError e ? e.Code + " " + e.Detail : ex.Message)}");
            if (ex is HttpRequestException or IOException or UnauthorizedAccessException) throw new AppError("io", ex.Message);
            throw;
        }
        finally { lock (_lock) _task = null; }
    }

    // ---------------------------------------------------------------- catalog

    object CatalogState()
    {
        try { return new { offers = Catalog.Offers(_gpu), error = (string?)null }; }
        catch (Exception ex) when (ex is HttpRequestException or AppError or JsonException or OperationCanceledException or IOException or KeyNotFoundException)
        { return new { offers = new List<Offer>(), error = (string?)ex.Message }; }
    }

    void Install(string id)
    {
        var offer = Catalog.Offers(_gpu).FirstOrDefault(o => o.Id == id) ?? throw new AppError("not_found", id);
        string start = Selected() is { } current ? Path.GetDirectoryName(current.Folder) ?? "" : "";
        string? parent = PickFolder(start);
        if (parent == null) return;
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(parent))!).AvailableFreeSpace < offer.Size * 4) throw new AppError("disk_full", parent);
        Job("install", $"{offer.Name} {offer.Tag}", progress =>
        {
            string folder = Catalog.Install(offer, parent, progress);
            var port = Ports.Inspect(folder)!;
            // What the port needs beside itself: LarpCity's FULL archive is complete, VODKA fetches its runtimes itself.
            if (Catalog.HasRuntimeScript(port))
            {
                _taskPercent = -1;
                Catalog.GetRuntimes(port, "D3D12,DLSS,FSR,SDL3", Log);
            }
            lock (_lock)
            {
                var prefs = _s.For(port.Folder);
                prefs.SeriesS = Catalog.AdviseSeriesS(_gpu);
                // The game is the same for every port: take its folder from one that already knows it.
                string? game = _ports.Select(p => Ports.GameDir(p, _s.For(p.Folder))).FirstOrDefault(Ports.GameDirValid);
                if (game != null) Ports.SetGameDir(port, prefs, game);
                if (port.Kind == "LarpCity") Installer(port).Adopt();
                if (!_s.ExtraFolders.Contains(port.Folder, StringComparer.OrdinalIgnoreCase)) _s.ExtraFolders.Add(port.Folder);
                Select(port);
            }
            Log($"installed in {folder}");
        });
    }

    void Runtimes()
    {
        var port = RequirePort();
        if (!Catalog.HasRuntimeScript(port)) throw new AppError("unexpected", "runtimes");
        Job("runtimes", port.Kind, _ => Catalog.GetRuntimes(port, "D3D12,DLSS,FSR,SDL3", Log));
    }

    // ---------------------------------------------------------------- frame generation: NGX or Streamline

    void SetFgBackend(string backend)
    {
        if (backend is not ("ngx" or "streamline")) throw new AppError("invalid_value", backend);
        var port = RequirePort();
        if (Ports.GameRunning()) throw new AppError("game_running");
        if (backend == "streamline" && !Catalog.StreamlineInstalled(port))
            Job("streamline", "NVIDIA Streamline", progress => Catalog.InstallStreamline(port, progress, Log));
        lock (_lock)
        {
            if (port.Script) Config(port).SetFgBackend(backend);
            else { _s.For(port.Folder).FgBackend = backend; _s.Save(); }
        }
        Log($"frame generation backend: {backend}");
    }

    void SetMfg(bool on)
    {
        var port = RequirePort();
        if (Ports.GameRunning()) throw new AppError("game_running");
        lock (_lock)
        {
            if (port.Script) Config(port).SetMfgUnlocker(on);
            else
            {
                // VODKA is given the unlocker's path: there is nothing to turn on without the file.
                if (on && !Catalog.ExtraInstalled(port, Catalog.Mfg)) throw new AppError("not_found", "MFGUnlocker.dll");
                _s.For(port.Folder).MfgUnlocker = on;
                _s.Save();
            }
        }
        Log($"MFG Unlocker: {(on ? "on" : "off")}");
    }

    void InstallExtra(string id)
    {
        var port = RequirePort();
        var extra = id == "mfg" ? Catalog.Mfg : id == "xess" && Catalog.ReadsXess(port) ? Catalog.Xess : throw new AppError("invalid_value", id);
        if (Ports.GameRunning()) throw new AppError("game_running");
        // An external unlocker hooks Streamline: without NVIDIA's files the ports do not even load it.
        bool streamline = id == "mfg" && !Catalog.StreamlineInstalled(port);
        Job("runtimes", (streamline ? "NVIDIA Streamline + " : "") + extra.Label, progress =>
        {
            if (streamline) Catalog.InstallStreamline(port, progress, Log);
            Catalog.InstallExtra(port, extra, progress, Log);
        });
    }

    // ---------------------------------------------------------------- play

    void Play()
    {
        var port = RequirePort();
        var prefs = _s.For(port.Folder);
        if (Ports.GameRunning() || _game is { HasExited: false }) throw new AppError("game_running");
        if (_task != null) throw new AppError("busy");
        if (port.Kind == "LarpCity" && Installer(port).RecoveryPending) throw new AppError("update_recovery");
        string dir = Ports.GameDir(port, prefs);
        if (!Ports.GameDirValid(dir)) throw new AppError("no_game", dir);
        Log($"{port.Kind} {port.Version} · Xbox Series {(prefs.SeriesS ? "S" : "X")} · {prefs.Profile}");
        _game = Game.Start(port, prefs, Log, code => Log($"exit {code}"));
    }

    // ---------------------------------------------------------------- updates (LarpCity: its UPDATE archives; VODKA: its package)

    UpdateInstaller Installer(PortInfo port) => new(port.Folder, StoreOf(port), Ports.GameRunning);

    static bool Updatable(PortInfo port) => port.Kind is "LarpCity" or "VODKA";

    void SetUpdate(string status, string detail = "")
    {
        lock (_lock) { _update = status; _updateDetail = detail; }
        Log($"update: {status} {detail}".TrimEnd());
    }

    void Found(string? tag) { lock (_lock) _available = tag; }

    void Update(bool install)
    {
        var port = RequirePort();
        if (!Updatable(port)) throw new AppError("update_unavailable");
        try
        {
            Job("update", $"{port.Kind} {port.Version}", progress =>
            {
                SetUpdate("checking");
                bool auto;
                lock (_lock) auto = _s.For(port.Folder).AutoUpdate;
                if (port.Kind == "VODKA")
                {
                    var offer = Catalog.Vodka() ?? throw new AppError("feed", "VODKA");
                    if (Catalog.ParseVersion(offer.Tag) <= Catalog.ParseVersion(port.Version)) { Found(null); SetUpdate("latest", port.Version); return; }
                    Found(offer.Tag);
                    SetUpdate("available", offer.Tag);
                    // By itself (the automatic setting) only when nothing is being played; asked for, it says why it cannot.
                    if (!install && (!auto || Ports.GameRunning())) return;
                    if (Ports.GameRunning()) throw new AppError("game_running");
                    SetUpdate("downloading", offer.Tag);
                    Catalog.UpdateOver(port, offer, Path.Combine(StoreOf(port), "Backups"), progress);
                    Found(null);
                    SetUpdate("installed", offer.Tag);
                    return;
                }
                var installer = Installer(port);
                if (!Ports.GameRunning()) installer.Recover();
                var current = installer.Current();
                var latest = ReleaseFeed.LatestAsync(current.Variant).GetAwaiter().GetResult();
                if (System.Version.Parse(latest.Tag[1..]) <= System.Version.Parse(current.Tag[1..])) { Found(null); SetUpdate("latest", current.Tag); return; }
                bool held = installer.State().HeldTag == latest.Tag;  // the version the user went back from: never put back by itself
                Found(latest.Tag);
                SetUpdate(held ? "held" : "available", latest.Tag);
                if (!install && (!auto || held || Ports.GameRunning())) return;
                if (Ports.GameRunning()) throw new AppError("game_running");
                SetUpdate("downloading", latest.Tag);
                string stage = installer.CreateStage();
                try
                {
                    string zip = Path.Combine(stage, "update.zip");
                    Catalog.Download(latest.Archive.AbsoluteUri, latest.Digest, latest.Size, zip, progress);
                    SetUpdate("installing", latest.Tag);
                    installer.Install(latest, zip, stage);
                }
                finally { try { installer.CleanStage(stage); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                Found(null);
                SetUpdate("installed", latest.Tag);
            });
        }
        catch (Exception ex) when (ex is not AppError { Code: "busy" })
        {
            SetUpdate("failed", ex is AppError e ? e.Code + (e.Detail.Length > 0 ? ": " + e.Detail : "") : ex.Message);
            throw;
        }
    }

    void Rollback()
    {
        var port = RequirePort();
        if (port.Kind != "LarpCity") throw new AppError("update_unavailable");
        try
        {
            Job("update", $"{port.Kind} {port.Version}", _ =>
            {
                string tag = Installer(port).Rollback();
                Found(null);
                SetUpdate("rolledback", tag);
            });
        }
        catch (Exception ex) when (ex is not AppError { Code: "busy" })
        {
            SetUpdate("failed", ex is AppError e ? e.Code + (e.Detail.Length > 0 ? ": " + e.Detail : "") : ex.Message);
            throw;
        }
    }

    // ---------------------------------------------------------------- saves

    // The data folders of the selected port, each with its saves (the ones the game sees, the ones put aside).
    object SavesState()
    {
        PortInfo port;
        string active;
        lock (_lock) { port = RequirePort(); active = _s.For(port.Folder).Profile; }
        var profiles = Ports.Profiles(port).Select(profile =>
        {
            string? title = Ports.TitleDir(Ports.DataDir(port, profile));
            return new { name = profile, folder = title, saves = title == null ? new List<SaveInfo>() : Saves.List(title) };
        }).ToList();
        return new { profiles, active, running = Ports.GameRunning() };
    }

    void ChangeSaves(string action, JsonObject m)
    {
        var port = RequirePort();
        string profile = m["profile"]?.GetValue<string>() ?? "data";
        if (!Ports.Profiles(port).Contains(profile, StringComparer.OrdinalIgnoreCase)) throw new AppError("bad_path", profile);
        if (Ports.GameRunning()) throw new AppError("game_running");
        string title = Ports.TitleDir(Ports.DataDir(port, profile)) ?? throw new AppError("no_title_dir");
        if (action == "saveImport")
        {
            string? source = PickFolder(port.Folder);
            if (source == null) return;
            Log($"saves imported into {profile}: {Saves.Import(title, source)} ({source})");
            return;
        }
        string id = m["id"]?.GetValue<string>() ?? "";
        bool active = m["active"]?.GetValue<bool>() == true;
        if (active) Saves.Enable(title, id);
        else Saves.Disable(title, id);
        Log($"save {(active ? "enabled" : "put aside")}: {profile}\\{id}");
    }

    // ---------------------------------------------------------------- state

    object State()
    {
        var port = Selected();
        object? selected = null, update = null;
        if (port != null)
        {
            var prefs = _s.For(port.Folder);
            var profiles = Ports.Profiles(port);
            if (!profiles.Contains(prefs.Profile, StringComparer.OrdinalIgnoreCase)) prefs.Profile = "data";
            var switches = Ports.ScriptSwitches(port);
            string gameDir = Ports.GameDir(port, prefs), settings = "", fg = "ngx";
            bool canFg = false, mfgOn = prefs.MfgUnlocker;
            try
            {
                var config = Config(port);
                settings = config.Read("settings");
                fg = port.Script ? config.FgBackend : prefs.FgBackend;
                if (port.Script) mfgOn = config.MfgUnlocker;
                canFg = !port.Script || config.PathOf("menu") != null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppError) { }
            selected = new
            {
                folder = port.Folder, kind = port.Kind, version = port.Version, script = port.Script, core = Path.GetFileName(port.Core),
                gameDir, gameDirOk = Ports.GameDirValid(gameDir), profiles,
                canSeriesS = !port.Script || switches.Contains("SeriesS"), canIntro = !port.Script || switches.Contains("Intro"),
                seriesS = prefs.SeriesS, intro = prefs.Intro, profile = prefs.Profile, streamBudget = prefs.StreamBudget, autoUpdate = prefs.AutoUpdate,
                updatable = Updatable(port), canRuntimes = Catalog.HasRuntimeScript(port),
                fgBackend = fg, canFg, streamline = Catalog.StreamlineInstalled(port),
                // builtIn: LarpCity unlocks RTX 40/50 itself, with no file.
                mfg = new { on = mfgOn, file = Catalog.ExtraInstalled(port, Catalog.Mfg), builtIn = port.Script && _gpu.Series is 40 or 50 },
                xess = new { reads = Catalog.ReadsXess(port), file = Catalog.ExtraInstalled(port, Catalog.Xess) },
                resolution = GameConfig.GetValue(settings, "resolution") ?? "", upscaler = GameConfig.GetValue(settings, "upscaler") ?? "",
                frameGeneration = GameConfig.GetValue(settings, "frame_generation") ?? "",
                line = Game.Plan(port, prefs).Display,
            };
            if (Updatable(port))
            {
                bool canRollback = false, recovery = false;
                if (port.Kind == "LarpCity")
                {
                    var installer = Installer(port);
                    recovery = installer.RecoveryPending;
                    try { canRollback = installer.State().LastBackup != null; } catch (Exception ex) when (ex is IOException or JsonException or AppError) { }
                }
                update = new { status = _update, detail = _updateDetail, available = _available, canRollback, recovery };
            }
        }
        string[] log;
        lock (_log) log = _log.TakeLast(200).ToArray();
        return new
        {
            version = Version, language = _s.Language, scanned = _scanned, running = Ports.GameRunning(),
            ports = _ports.Select(p => new { folder = p.Folder, kind = p.Kind, version = p.Version, script = p.Script }),
            port = selected, update, log,
            task = _task == null ? null : new { kind = _task, detail = _taskDetail, percent = _taskPercent },
            gpu = new { name = _gpu.Name, vendor = _gpu.Vendor, vramMb = _gpu.VramMb, series = _gpu.Series, rtx = _gpu.Rtx },
            advice = new { variant = _gpu.Variant, seriesS = Catalog.AdviseSeriesS(_gpu), frameGeneration = Catalog.AdviseFrameGeneration(_gpu) },
        };
    }

    void Open(string what)
    {
        var port = Selected();
        string? item = what switch
        {
            "releases" => port?.Kind == "VODKA" ? "https://github.com/skuza-oss/vodka/releases" : ReleaseFeed.ReleasesPage,
            "log" => File.Exists(LogFile) ? LogFile : AppSettings.AppFolder,
            _ when port == null => null,
            "folder" => port.Folder,
            "data" => Ports.DataDir(port, _s.For(port.Folder).Profile),
            "gamelog" => File.Exists(Path.Combine(port.Folder, @"logs\play.log")) ? Path.Combine(port.Folder, @"logs\play.log") : port.Folder,
            "example" => Path.Combine(port.Folder, "controls.example.ini"),
            "backups" => Directory.CreateDirectory(Path.Combine(StoreOf(port), "Backups")).FullName,
            _ => null,
        };
        if (item == null || (!item.StartsWith("https://") && !File.Exists(item) && !Directory.Exists(item))) throw new AppError("not_found", item ?? what);
        Process.Start(new ProcessStartInfo(item) { UseShellExecute = true })?.Dispose();
    }
}
