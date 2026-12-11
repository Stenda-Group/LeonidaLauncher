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
    // What is known of each port's updates, by folder: status, its detail, the newer version found.
    readonly Dictionary<string, (string Status, string Detail, string? Available)> _updates = new(StringComparer.OrdinalIgnoreCase);
    public Func<string, string, string?> PickFolder = (_, _) => null;  // (folder to start in, the dialog's title)
    public Func<string, bool> Recycle = _ => false;                    // a folder or a file to the Recycle Bin; false when given up
    public Func<string, string[]?> PickFiles = _ => null;              // mods to add (.dll, .asi); the dialog's title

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
            case "install": Install(m["id"]?.GetValue<string>() ?? "", Title(m)); lock (_lock) return State();
            case "checkUpdate": CheckUpdates(m); lock (_lock) return State();
            case "installUpdate": Update(install: true, Target(m)); lock (_lock) return State();
            case "rollback": Rollback(Target(m)); lock (_lock) return State();
            case "portInfo": return Summary(Target(m));
            case "fg": SetFgBackend(m["backend"]?.GetValue<string>() ?? ""); lock (_lock) return State();
            case "runtimes": Runtimes(Target(m)); lock (_lock) return State();
            case "mfg": SetMfg(m["on"]?.GetValue<bool>() ?? false); lock (_lock) return State();
            case "ultrawide": SetUltrawide(m["on"]?.GetValue<bool>() ?? false); lock (_lock) return State();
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
                    string? picked = PickFolder(_s.Folder, Title(m));
                    if (picked == null) return State();
                    // The user may pick the bin folder or a parent folder: look one level around.
                    var port = new[] { picked, Path.GetDirectoryName(picked) }.Concat(Subfolders(picked))
                        .Select(f => f == null ? null : Ports.Inspect(f)).FirstOrDefault(p => p != null) ?? throw new AppError("not_a_port", picked);
                    if (!_s.ExtraFolders.Contains(port.Folder, StringComparer.OrdinalIgnoreCase)) _s.ExtraFolders.Add(port.Folder);
                    Select(port);
                    return State();
                case "installFolder":
                    if (PickFolder(_s.InstallFolder, Title(m)) is { } where) { _s.InstallFolder = where; _s.Save(); }
                    return State();
                case "removePort":
                    Remove(m["folder"]?.GetValue<string>() ?? "");
                    return State();
                case "prefs":
                    if (m["language"]?.GetValue<string>() is { } language) _s.Language = language;
                    if (m["autoUpdate"] is { } a) _s.AutoUpdate = a.GetValue<bool>();
                    if (m["syncSaves"] is { } sync) _s.SyncSaves = sync.GetValue<bool>();
                    if (Selected() is { } current)
                    {
                        var prefs = _s.For(current.Folder);
                        if (m["seriesS"] is { } s) prefs.SeriesS = s.GetValue<bool>();
                        if (m["intro"] is { } i) prefs.Intro = i.GetValue<bool>();
                        if (m["mods"] is { } mods) prefs.Mods = mods.GetValue<bool>();
                        if (m["profile"]?.GetValue<string>() is { } profile && Ports.Profiles(current).Contains(profile, StringComparer.OrdinalIgnoreCase)) prefs.Profile = profile;
                        if (m["streamBudget"]?.GetValue<string>() is { } budget && (budget == "default" || (int.TryParse(budget, out int mb) && mb is > 0 and <= 9_999_999))) prefs.StreamBudget = budget;
                    }
                    _s.Save();
                    return State();
                case "gameDir":
                    var target = RequirePort();
                    string? dir = PickFolder(Ports.GameDir(target, _s.For(target.Folder)), Title(m));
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
                case "saveBindings":
                    string before = m["previous"]?.GetValue<string>() ?? "";
                    var keys = (m["bindings"] as JsonObject ?? new JsonObject()).ToDictionary(b => b.Key,
                        b => (b.Value as JsonArray ?? new JsonArray()).Select(k => k?.GetValue<string>() ?? "").ToArray());
                    Config().SaveControls(before, GameConfig.SetBindings(before, keys));
                    Log($"controls.ini saved: {string.Join("; ", keys.Select(k => $"{k.Key} = {string.Join(", ", k.Value)}"))}");
                    return ConfigState();
                case "createControls":
                    var owner = RequirePort();
                    if (Running()) throw new AppError("game_running");
                    string example = Path.Combine(owner.Folder, "controls.example.ini"), mine = Files.Guarded(owner.Folder, "controls.ini");
                    if (!File.Exists(example)) throw new AppError("not_found", example);
                    if (!File.Exists(mine)) File.Copy(example, mine);
                    return ConfigState();
                case "mods":
                    return ModsState();
                case "modToggle":
                case "modRemove":
                case "modAdd":
                    ChangeMods(action, m);
                    return ModsState();
                case "saveToggle":
                case "saveImport":
                case "saveCopy":
                    ChangeSaves(action, m);
                    return SavesState();
                case "open":
                    Open(m["what"]?.GetValue<string>() ?? "", m["folder"]?.GetValue<string>());
                    return null;
                default:
                    throw new AppError("unexpected", action);
            }
        }
    }

    // ---------------------------------------------------------------- ports

    PortInfo? Selected() => Ports.Inspect(_s.Folder);
    PortInfo RequirePort() => Selected() ?? throw new AppError("no_port");

    // The port an action is about: the one whose folder it names, else the one in use.
    PortInfo Target(JsonObject m) =>
        m["folder"]?.GetValue<string>() is { Length: > 0 } folder ? Ports.Inspect(folder) ?? throw new AppError("not_a_port", folder) : RequirePort();

    static string Title(JsonObject m) => m["title"]?.GetValue<string>() is { Length: > 0 } title ? title : "Leonida Launcher";

    // The list keeps what a port was when it was found: read it again after an update changed it.
    void Refresh(PortInfo port)
    {
        lock (_lock)
        {
            int at = _ports.FindIndex(p => p.Folder.Equals(port.Folder, StringComparison.OrdinalIgnoreCase));
            if (at >= 0 && Ports.Inspect(port.Folder) is { } now) _ports[at] = now;
        }
    }

    // What deleting a port would take away, for the question asked before it.
    object Summary(PortInfo port)
    {
        long bytes = 0;
        int files = 0;
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var file in new DirectoryInfo(port.Folder).EnumerateFiles("*", all)) { files++; bytes += file.Length; }
        string root = port.Folder.TrimEnd('\\') + "\\";
        int saves = Ports.Profiles(port).Select(profile => Ports.DataDir(port, profile))
            .Where(data => data.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            .Sum(data => Ports.TitleDir(data) is { } title ? Saves.List(title).Count : 0);
        return new { folder = port.Folder, kind = port.Kind, version = port.Version, files, bytes, saves };
    }

    bool Running() => Ports.GameRunning() || _game is { HasExited: false };

    object ModsState()
    {
        var port = RequirePort();
        string dir = Ports.ModsDir(port);
        return new { folder = dir, on = _s.For(port.Folder).Mods, running = Running(), files = Mods.List(dir) };
    }

    void ChangeMods(string action, JsonObject m)
    {
        var port = RequirePort();
        if (Running()) throw new AppError("game_running");
        string dir = Ports.ModsDir(port), name = m["name"]?.GetValue<string>() ?? "";
        switch (action)
        {
            case "modToggle": Mods.Toggle(dir, name, m["on"]?.GetValue<bool>() ?? true); break;
            case "modRemove": Recycle(Mods.PathOf(dir, name)); break;
            case "modAdd":
                if (PickFiles(Title(m)) is not { } files) return;
                Mods.Add(dir, files);
                name = string.Join(", ", files.Select(Path.GetFileName));
                break;
        }
        Log($"{action}: {name}");
    }

    // The port's folder goes to the Recycle Bin, with what the launcher kept about it (its backups).
    void Remove(string folder)
    {
        var port = Ports.Inspect(folder) ?? throw new AppError("not_a_port", folder);
        if (Running()) throw new AppError("game_running");
        if (_task != null) throw new AppError("busy");
        var games = _ports.Append(port).Select(p => Ports.GameDir(p, _s.For(p.Folder))).ToList();
        if (Ports.RemovalBlocker(port.Folder, games) is { } why) throw new AppError(why, port.Folder);
        string store = StoreOf(port);
        if (!Recycle(port.Folder)) return;
        if (Directory.Exists(store)) Recycle(store);
        _s.ExtraFolders.RemoveAll(f => f.Equals(port.Folder, StringComparison.OrdinalIgnoreCase));
        _s.Forget(port.Folder);
        _updates.Remove(port.Folder);
        _ports.RemoveAll(p => p.Folder.Equals(port.Folder, StringComparison.OrdinalIgnoreCase));
        if (_s.Folder.Equals(port.Folder, StringComparison.OrdinalIgnoreCase)) _s.Folder = _ports.FirstOrDefault()?.Folder ?? "";
        _s.Save();
        Log($"port sent to the Recycle Bin: {port.Folder}");
    }

    void Select(PortInfo port)
    {
        _s.Folder = port.Folder;
        _ports.RemoveAll(p => p.Folder.Equals(port.Folder, StringComparison.OrdinalIgnoreCase));
        _ports.Insert(0, port);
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
            bindings = config.PathOf("controls") is { } k && File.Exists(k) ? GameConfig.Bindings(config.Read("controls")) : null,
            hasExample = File.Exists(Path.Combine(port.Folder, "controls.example.ini")),
            settingsFile = config.PathOf("settings"),
            running = Running(),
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

    void Install(string id, string title)
    {
        var offer = Catalog.Offers(_gpu).FirstOrDefault(o => o.Id == id) ?? throw new AppError("not_found", id);
        // Ports go into one folder, asked the first time and kept (it is changed in the launcher's settings).
        string parent;
        lock (_lock) parent = _s.InstallFolder;
        if (!Directory.Exists(parent))
        {
            string? picked = PickFolder(Selected() is { } current ? Path.GetDirectoryName(current.Folder) ?? "" : "", title);
            if (picked == null) return;
            lock (_lock) { _s.InstallFolder = parent = picked; _s.Save(); }
        }
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(parent))!).AvailableFreeSpace < offer.Size * 4) throw new AppError("disk_full", parent);
        Job("install", $"{offer.Name} {offer.Tag}", progress =>
        {
            string folder = Catalog.Install(offer, parent, progress);
            var port = Ports.Inspect(folder)!;
            // What the port needs beside itself: LarpCity's FULL archive is complete, VODKA fetches its runtimes itself.
            if (Catalog.HasRuntimeScript(port))
            {
                _taskPercent = -1;
                Catalog.GetRuntimes(port, Catalog.BaseRuntimes, Log);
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

    void Runtimes(PortInfo port)
    {
        if (!Catalog.HasRuntimeScript(port)) throw new AppError("unexpected", "runtimes");
        Job("runtimes", port.Kind, _ => Catalog.GetRuntimes(port, Catalog.BaseRuntimes, Log));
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

    // VODKA: its built-in switch, given at launch. The others: VI-Ultrawide's dxgi.dll beside the program; LarpCity
    // must also leave the output size to it, so its own "resolution" goes to default and comes back when switched off.
    // shortcut: the resolution of the data profile in use only; another profile keeps its own and the mod steps aside there.
    void SetUltrawide(bool on)
    {
        var port = RequirePort();
        if (Ports.GameRunning()) throw new AppError("game_running");
        if (Game.ReadsUltrawide(port))
        {
            lock (_lock) { _s.For(port.Folder).Ultrawide = on; _s.Save(); }
            return;
        }
        Job("runtimes", "VI-Ultrawide", progress => Catalog.SetUltrawideDll(port, on, progress, Log));
        lock (_lock)
        {
            var prefs = _s.For(port.Folder);
            var config = Config(port);
            string now = config.Resolution;
            if (on && now != "default") { prefs.ResolutionBefore = now; config.SetResolution("default"); }
            if (!on && now == "default" && prefs.ResolutionBefore.Length > 0) { config.SetResolution(prefs.ResolutionBefore); prefs.ResolutionBefore = ""; }
            _s.Save();
        }
        Log($"VI-Ultrawide: {(on ? "on" : "off")}");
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
        SyncSaves(port, pull: true);
        _game = Game.Start(port, prefs, Log, code => { Log($"exit {code}"); if (!Ports.GameRunning()) SyncSaves(port, pull: false); });
    }

    // The same saves on every port (the launcher's setting): before a port starts it takes what the others hold
    // newer, once it has stopped it gives them what it wrote. Between data profiles of the same name only (a port
    // without that profile is left alone: two profiles are two games); a port that never ran has no data folder yet.
    // A failure is logged and never stops the game from starting.
    void SyncSaves(PortInfo port, bool pull)
    {
        try
        {
            List<PortInfo> others;
            string profile;
            lock (_lock)
            {
                if (!_s.SyncSaves) return;
                profile = _s.For(port.Folder).Profile;
                others = _ports.Where(p => !SamePath(p.Folder, port.Folder)).ToList();
            }
            if (Ports.TitleDir(Ports.DataDir(port, profile)) is not { } mine) return;
            foreach (var other in others)
            {
                if (!Ports.Profiles(other).Contains(profile, StringComparer.OrdinalIgnoreCase)) continue;
                if (Ports.TitleDir(Ports.DataDir(other, profile)) is not { } theirs || SamePath(theirs, mine)) continue;
                int copied = pull ? Saves.Sync(theirs, mine) : Saves.Sync(mine, theirs);
                if (copied > 0) Log($"saves synced: {copied} {(pull ? "from" : "to")} {other.Kind} {other.Version} ({theirs})");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppError) { Log("saves sync failed: " + ex.Message); }
    }

    // ---------------------------------------------------------------- updates (LarpCity: its UPDATE archives; VODKA: its package)

    UpdateInstaller Installer(PortInfo port) => new(port.Folder, StoreOf(port), Ports.GameRunning);

    static bool Updatable(PortInfo port) => port.Kind is "LarpCity" or "VODKA";

    (string Status, string Detail, string? Available) UpdateOf(PortInfo port) =>
        _updates.TryGetValue(port.Folder, out var u) ? u : ("idle", "", null);

    void SetUpdate(PortInfo port, string status, string detail = "")
    {
        lock (_lock) _updates[port.Folder] = (status, detail, UpdateOf(port).Available);
        Log($"update: {port.Kind} {status} {detail}".TrimEnd());
    }

    void Found(PortInfo port, string? tag)
    {
        lock (_lock) { var u = UpdateOf(port); _updates[port.Folder] = (u.Status, u.Detail, tag); }
    }

    // One port when the page names it, else every port that publishes updates; a port that fails says so on its card.
    void CheckUpdates(JsonObject m)
    {
        if (m["folder"] != null) { Update(install: false, Target(m)); return; }
        List<PortInfo> all;
        lock (_lock) all = _ports.Where(Updatable).ToList();
        foreach (var listed in all)
        {
            if (Ports.Inspect(listed.Folder) is not { } port) continue;
            try { Update(install: false, port); }
            catch (Exception ex) when (ex is not AppError { Code: "busy" }) { }
        }
    }

    void Update(bool install, PortInfo port)
    {
        if (!Updatable(port)) throw new AppError("update_unavailable");
        try
        {
            Job("update", $"{port.Kind} {port.Version}", progress =>
            {
                SetUpdate(port, "checking");
                // Only the port in use updates itself: another one found on the PC may be a copy kept on purpose.
                bool auto;
                lock (_lock) auto = _s.AutoUpdate && port.Folder.Equals(_s.Folder, StringComparison.OrdinalIgnoreCase);
                if (port.Kind == "VODKA")
                {
                    var offer = Catalog.Vodka() ?? throw new AppError("feed", "VODKA");
                    if (Catalog.ParseVersion(offer.Tag) <= Catalog.ParseVersion(port.Version)) { Found(port, null); SetUpdate(port, "latest", port.Version); return; }
                    Found(port, offer.Tag);
                    SetUpdate(port, "available", offer.Tag);
                    // By itself (the automatic setting) only when nothing is being played; asked for, it says why it cannot.
                    if (!install && (!auto || Ports.GameRunning())) return;
                    if (Ports.GameRunning()) throw new AppError("game_running");
                    SetUpdate(port, "downloading", offer.Tag);
                    Catalog.UpdateOver(port, offer, Path.Combine(StoreOf(port), "Backups"), progress);
                    Found(port, null);
                    SetUpdate(port, "installed", offer.Tag);
                    // A newer VODKA may pin newer runtimes: its script fetches only what changed.
                    if (Catalog.HasRuntimeScript(port)) Catalog.GetRuntimes(port, Catalog.BaseRuntimes, Log);
                    return;
                }
                var installer = Installer(port);
                if (!Ports.GameRunning()) installer.Recover();
                var current = installer.Current();
                var latest = ReleaseFeed.LatestAsync(current.Variant).GetAwaiter().GetResult();
                if (System.Version.Parse(latest.Tag[1..]) <= System.Version.Parse(current.Tag[1..])) { Found(port, null); SetUpdate(port, "latest", current.Tag); return; }
                bool held = installer.State().HeldTag == latest.Tag;  // the version the user went back from: never put back by itself
                Found(port, latest.Tag);
                SetUpdate(port, held ? "held" : "available", latest.Tag);
                if (!install && (!auto || held || Ports.GameRunning())) return;
                if (Ports.GameRunning()) throw new AppError("game_running");
                SetUpdate(port, "downloading", latest.Tag);
                string stage = installer.CreateStage();
                try
                {
                    string zip = Path.Combine(stage, "update.zip");
                    Catalog.Download(latest.Archive.AbsoluteUri, latest.Digest, latest.Size, zip, progress);
                    SetUpdate(port, "installing", latest.Tag);
                    installer.Install(latest, zip, stage);
                }
                finally { try { installer.CleanStage(stage); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                Found(port, null);
                SetUpdate(port, "installed", latest.Tag);
            });
            Refresh(port);
        }
        catch (Exception ex) when (ex is not AppError { Code: "busy" })
        {
            SetUpdate(port, "failed", ex is AppError e ? e.Code + (e.Detail.Length > 0 ? ": " + e.Detail : "") : ex.Message);
            throw;
        }
    }

    void Rollback(PortInfo port)
    {
        if (port.Kind != "LarpCity") throw new AppError("update_unavailable");
        try
        {
            Job("update", $"{port.Kind} {port.Version}", _ =>
            {
                string tag = Installer(port).Rollback();
                Found(port, null);
                SetUpdate(port, "rolledback", tag);
            });
            Refresh(port);
        }
        catch (Exception ex) when (ex is not AppError { Code: "busy" })
        {
            SetUpdate(port, "failed", ex is AppError e ? e.Code + (e.Detail.Length > 0 ? ": " + e.Detail : "") : ex.Message);
            throw;
        }
    }

    // ---------------------------------------------------------------- saves

    // The data folders of the selected port, each with its saves (the ones the game sees, the ones put aside).
    object SavesState()
    {
        PortInfo port;
        string active;
        List<PortInfo> others;
        lock (_lock) { port = RequirePort(); active = _s.For(port.Folder).Profile; others = _ports.Where(p => !SamePath(p.Folder, port.Folder)).ToList(); }
        var profiles = Ports.Profiles(port).Select(profile =>
        {
            string? title = Ports.TitleDir(Ports.DataDir(port, profile));
            return new { name = profile, folder = title, saves = title == null ? new List<SaveInfo>() : Saves.List(title) };
        }).ToList();
        // What "copy from" offers: the other ports' data folders that hold saves (two ports may share one folder).
        var sources = others.SelectMany(o => Ports.Profiles(o).Select(profile => (port: o, profile, title: Ports.TitleDir(Ports.DataDir(o, profile)))))
            .Where(x => x.title != null && !profiles.Any(mine => mine.folder != null && SamePath(mine.folder, x.title)))
            .Select(x => new { folder = x.port.Folder, kind = x.port.Kind, version = x.port.Version, profile = x.profile, count = Saves.List(x.title!).Count })
            .Where(x => x.count > 0).ToList();
        return new { profiles, sources, active, running = Ports.GameRunning() };
    }

    static bool SamePath(string a, string b) => Path.GetFullPath(a).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    void ChangeSaves(string action, JsonObject m)
    {
        var port = RequirePort();
        string profile = m["profile"]?.GetValue<string>() ?? "data";
        if (!Ports.Profiles(port).Contains(profile, StringComparer.OrdinalIgnoreCase)) throw new AppError("bad_path", profile);
        if (Ports.GameRunning()) throw new AppError("game_running");
        string title = Ports.TitleDir(Ports.DataDir(port, profile)) ?? throw new AppError("no_title_dir");
        if (action == "saveImport")
        {
            string? source = PickFolder(port.Folder, Title(m));
            if (source == null) return;
            Log($"saves imported into {profile}: {Saves.Import(title, source)} ({source})");
            return;
        }
        if (action == "saveCopy")
        {
            // From another port on this PC: its saves are read, never changed.
            string from = m["from"]?.GetValue<string>() ?? "", fromProfile = m["fromProfile"]?.GetValue<string>() ?? "data";
            PortInfo source;
            lock (_lock) source = _ports.FirstOrDefault(p => SamePath(p.Folder, from) && !SamePath(p.Folder, port.Folder)) ?? throw new AppError("bad_path", from);
            if (!Ports.Profiles(source).Contains(fromProfile, StringComparer.OrdinalIgnoreCase)) throw new AppError("bad_path", fromProfile);
            string origin = Ports.TitleDir(Ports.DataDir(source, fromProfile)) ?? throw new AppError("no_saves", from);
            Log($"saves copied into {profile}: {Saves.Import(title, origin)} ({origin})");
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
                seriesS = prefs.SeriesS, intro = prefs.Intro, profile = prefs.Profile, streamBudget = prefs.StreamBudget,
                ultrawide = Game.ReadsUltrawide(port) ? Game.Ultrawide(port, prefs) : File.Exists(Catalog.UltrawideDll(port)), ultrawideBuiltIn = Game.ReadsUltrawide(port),
                mods = prefs.Mods, modCount = Mods.List(Ports.ModsDir(port)).Count(f => f.On),
                updatable = Updatable(port), canRuntimes = Catalog.RuntimesMissing(port),
                fgBackend = fg, canFg, streamline = Catalog.StreamlineInstalled(port),
                // builtIn: LarpCity unlocks RTX 40/50 itself, with no file.
                mfg = new { on = mfgOn, file = Catalog.ExtraInstalled(port, Catalog.Mfg), builtIn = port.Script && _gpu.Series is 40 or 50 },
                xess = new { reads = Catalog.ReadsXess(port), file = Catalog.ExtraInstalled(port, Catalog.Xess) },
                resolution = GameConfig.GetValue(settings, "resolution") ?? "", upscaler = GameConfig.GetValue(settings, "upscaler") ?? "",
                frameGeneration = GameConfig.GetValue(settings, "frame_generation") ?? "",
                line = Game.Plan(port, prefs).Display,
            };
            update = UpdateState(port);
        }
        string[] log;
        lock (_log) log = _log.TakeLast(200).ToArray();
        return new
        {
            version = Version, language = _s.Language, scanned = _scanned, running = Running(),
            autoUpdate = _s.AutoUpdate, syncSaves = _s.SyncSaves, installFolder = _s.InstallFolder,
            ports = _ports.Select(p => new
            {
                folder = p.Folder, kind = p.Kind, version = p.Version, script = p.Script,
                canRuntimes = Catalog.RuntimesMissing(p), update = UpdateState(p),
            }),
            port = selected, update, log,
            task = _task == null ? null : new { kind = _task, detail = _taskDetail, percent = _taskPercent },
            gpu = new { name = _gpu.Name, vendor = _gpu.Vendor, vramMb = _gpu.VramMb, series = _gpu.Series, rtx = _gpu.Rtx },
            advice = new { variant = _gpu.Variant, seriesS = Catalog.AdviseSeriesS(_gpu), frameGeneration = Catalog.AdviseFrameGeneration(_gpu) },
        };
    }

    // What the page shows of a port's updates; null for a port that publishes none.
    object? UpdateState(PortInfo port)
    {
        if (!Updatable(port)) return null;
        bool canRollback = false, recovery = false;
        if (port.Kind == "LarpCity")
        {
            var installer = Installer(port);
            recovery = installer.RecoveryPending;
            try { canRollback = installer.State().LastBackup != null; } catch (Exception ex) when (ex is IOException or JsonException or AppError) { }
        }
        var u = UpdateOf(port);
        return new { status = u.Status, detail = u.Detail, available = u.Available, canRollback, recovery };
    }

    void Open(string what, string? folder = null)
    {
        var port = string.IsNullOrEmpty(folder) ? Selected() : Ports.Inspect(folder);
        string? item = what switch
        {
            "releases" => port?.Kind == "VODKA" ? "https://github.com/skuza-oss/vodka/releases" : ReleaseFeed.ReleasesPage,
            "log" => File.Exists(LogFile) ? LogFile : AppSettings.AppFolder,
            _ when port == null => null,
            "folder" => port.Folder,
            "data" => Ports.DataDir(port, _s.For(port.Folder).Profile),
            "gamelog" => File.Exists(Path.Combine(port.Folder, @"logs\play.log")) ? Path.Combine(port.Folder, @"logs\play.log") : port.Folder,
            "example" => Path.Combine(port.Folder, "controls.example.ini"),
            "controls" => Path.Combine(port.Folder, "controls.ini"),
            "mods" => Directory.CreateDirectory(Ports.ModsDir(port)).FullName,
            "backups" => Directory.CreateDirectory(Path.Combine(StoreOf(port), "Backups")).FullName,
            _ => null,
        };
        if (item == null || (!item.StartsWith("https://") && !File.Exists(item) && !Directory.Exists(item))) throw new AppError("not_found", item ?? what);
        Process.Start(new ProcessStartInfo(item) { UseShellExecute = true })?.Dispose();
    }
}
