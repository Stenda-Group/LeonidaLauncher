using System.IO.Compression;
using System.Text;

namespace LeonidaLauncher;

// LeonidaLauncher.exe --self-test <report file>: the checks that need no game and no network, on throw-away folders.
// With LEONIDA_TEST_PORT set to a port's folder, the settings and saves checks run on copies of its real files.
static class SelfTest
{
    static readonly List<string> Lines = new();
    static bool _failed;

    static void Check(string name, bool ok, string detail = "")
    {
        Lines.Add($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? "  [" + detail + "]" : "")}");
        _failed |= !ok;
    }

    static string? Code(Action action)
    {
        try { action(); return null; } catch (AppError e) { return e.Code; }
    }

    public static int Run(string report)
    {
        string root = Path.Combine(Path.GetTempPath(), $"leonida-selftest-{Guid.NewGuid():N}");
        string? real = Environment.GetEnvironmentVariable("LEONIDA_TEST_PORT");
        try
        {
            Directory.CreateDirectory(root);
            AppSettings.AppFolder = Path.Combine(root, "app");
            Detection();
            var port = FakePort(root, real);
            Settings(port, root);
            Launch(port, root);
            Updater(root);
            Archives(root);
            OwnUpdate(root);
            if (real != null) SavesOn(real, root);
            if (Environment.GetEnvironmentVariable("LEONIDA_TEST_NET") == "1") Network(root);
        }
        catch (Exception ex) { Check("no exception", false, ex.ToString()); }
        finally { try { Directory.Delete(root, recursive: true); } catch { } }
        File.WriteAllLines(report, Lines.Append(_failed ? "FAILED" : "ALL OK"));
        return _failed ? 1 : 0;
    }

    static void Detection()
    {
        var a = Catalog.Describe("NVIDIA GeForce RTX 5070 Ti", 16303);
        Check("gpu: RTX 50 -> nvidia package, Series X, DLSS up to 6x", a is { Vendor: "nvidia", Series: 50, Variant: "nvidia" } && !Catalog.AdviseSeriesS(a) && Catalog.AdviseFrameGeneration(a) == "dlss6");
        var b = Catalog.Describe("NVIDIA GeForce RTX 3070", 8192);
        Check("gpu: RTX 30 8 GB -> Series S, FSR", b.Rtx && Catalog.AdviseSeriesS(b) && Catalog.AdviseFrameGeneration(b) == "fsr");
        Check("gpu: GTX is not RTX", !Catalog.Describe("NVIDIA GeForce GTX 1660 SUPER", 6144).Rtx);
        Check("gpu: Radeon -> amd package", Catalog.Describe("AMD Radeon RX 9070 XT", 16384) is { Vendor: "amd", Variant: "amd", Rtx: false });
        Check("gpu: Arc -> arc package", Catalog.Describe("Intel(R) Arc(TM) B580 Graphics", 12288) is { Vendor: "intel", Variant: "arc" });
    }

    // A port made of text files only: the real one's settings when given, else a small stand-in.
    static PortInfo FakePort(string root, string? real)
    {
        string port = Path.Combine(root, "Larp"), title = Path.Combine(port, @"data\7952987A");
        Directory.CreateDirectory(Path.Combine(port, "bin"));
        Directory.CreateDirectory(title);
        Directory.CreateDirectory(Path.Combine(port, "data-coop", "7952987A"));
        File.WriteAllText(Path.Combine(port, @"bin\larp.exe"), "not a program");
        File.WriteAllText(Path.Combine(port, "BUILD.txt"), "LarpCity v1.3.0 - Windows NVIDIA (FULL)\n");
        void Take(string name, string fallback)
        {
            string source = real == null ? "" : Path.Combine(real, name);
            if (File.Exists(source)) File.Copy(source, Path.Combine(port, name));
            else File.WriteAllText(Path.Combine(port, name), fallback);
        }
        Take(@"bin\launch.ps1", "param([switch]$Intro, [switch]$SeriesS)\r\n$env:LARP_DATA_DIR = Join-Path $here 'data'\r\n");
        Take("options.ini", "; pace\r\nframe_rate = 60\r\nstream_budget = default\r\n");
        Take("controls.ini", "# keys\r\njump = B\r\n");
        Take(@"data\7952987A\settings.ini", "[picture]\r\n\r\n; Upscaler. Which one.\r\n; Values: default, off, dlss, fsr. Takes effect at once. LARP_UPSCALER wins over it.\r\nupscaler = default ; kept\r\n\r\n; Gamma. The picture's gamma.\r\n; Values: default, 0 to 30. Takes effect at once.\r\ngamma = default\r\n\r\n[layer]\r\n; Cache folder. Where.\r\n; Values: default, a folder's path. Takes effect at the next start.\r\npipeline_cache_dir = default\r\n");
        Take(@"data\7952987A\menu_style.ini", "display_mode = borderless\r\nfg_backend = ngx\r\n");
        var info = Ports.Inspect(port);
        Check("port detected as LarpCity 1.3.0 with its script", info is { Kind: "LarpCity", Version: "1.3.0", Script: true });
        Check("data folders listed", Ports.Profiles(info!).SequenceEqual(new[] { "data", "data-coop" }));
        return info!;
    }

    static void Settings(PortInfo port, string root)
    {
        bool playing = false;
        var config = new GameConfig(port, Path.Combine(port.Folder, "data"), Path.Combine(root, "store"), () => playing);
        var options = config.LoadOptions();
        string before = config.Read("settings");
        int assignments = before.Split('\n').Count(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^[a-z_0-9]+\s*="));
        Check("every documented setting is offered", options.Count(o => o.File == "settings") == assignments, $"{options.Count(o => o.File == "settings")}/{assignments}");
        Check("each has a label and its current value among its values", options.All(o => o.Label.Length > 0 && o.Values.Contains(o.Value, StringComparer.OrdinalIgnoreCase)));

        var upscaler = options.First(o => o.Key == "upscaler");
        var gamma = options.First(o => o.Key == "gamma");
        var rate = options.First(o => o.Key == "frame_rate");
        string newUpscaler = upscaler.Values.First(v => !v.Equals(upscaler.Value, StringComparison.OrdinalIgnoreCase));
        string newRate = rate.Value == "30" ? "40" : "30";
        config.SaveOptions(new[] {
            new OptionChange("settings", "upscaler", upscaler.Value, newUpscaler), new OptionChange("settings", "gamma", gamma.Value, "17"),
            new OptionChange("launch", "frame_rate", rate.Value, newRate) });
        var after = config.LoadOptions();
        Check("written values are read back", after.First(o => o.Key == "upscaler").Value == newUpscaler && after.First(o => o.Key == "gamma").Value == "17" && after.First(o => o.Key == "frame_rate").Value == newRate);
        var was = before.Split('\n');
        var now = config.Read("settings").Split('\n');
        var changed = Enumerable.Range(0, Math.Min(was.Length, now.Length)).Where(i => was[i] != now[i]).ToList();
        Check("only the two changed lines differ, comments kept", was.Length == now.Length && changed.Count == 2 &&
            changed.All(i => now[i].StartsWith("upscaler") || now[i].StartsWith("gamma")) &&
            changed.All(i => was[i].Contains(';') == now[i].Contains(';')), $"{changed.Count} lines");
        Check("a copy of each file was kept first", Directory.GetFiles(Path.Combine(root, "store", "Backups"), "*.ini", SearchOption.AllDirectories).Length == 2);

        Check("a value outside the list is refused", Code(() => config.SaveOptions(new[] { new OptionChange("settings", "upscaler", newUpscaler, "magic") })) == "invalid_value");
        Check("a file changed meanwhile is not overwritten", Code(() => config.SaveOptions(new[] { new OptionChange("settings", "gamma", "3", "4") })) == "changed_on_disk");
        playing = true;
        Check("nothing is written while the game runs", Code(() => config.SaveOptions(new[] { new OptionChange("settings", "gamma", "17", "4") })) == "game_running");
        playing = false;
        config.SaveOptions(new[] { new OptionChange("launch", "stream_budget", "default", "3200") });
        Check("a custom stream budget is taken", GameConfig.GetValue(config.Read("launch"), "stream_budget") == "3200");
        Check("Streamline is refused without NVIDIA's files", Code(() => config.SetFgBackend("streamline")) == "streamline_missing");
        config.SetFgBackend("ngx");
        config.SetMfgUnlocker(true);
        bool unlockerOn = config.MfgUnlocker && GameConfig.GetValue(config.Read("menu"), "mfg_unlocker") == "1";
        config.SetMfgUnlocker(false);
        Check("the MFG Unlocker switch is written to the menu file and read back", unlockerOn && !config.MfgUnlocker && config.FgBackend == "ngx");
        Check("the frame-generation backend is written", config.FgBackend == "ngx" && GameConfig.GetValue(config.Read("menu"), "display_mode") == "borderless");

        string controls = config.Read("controls");
        config.SaveControls(controls, controls + "crouch = SHIFT\r\n");
        Check("controls are written", config.Read("controls").EndsWith("crouch = SHIFT\r\n"));
        Check("a line that is no assignment is refused", Code(() => config.SaveControls(config.Read("controls"), "jump B\r\n")) == "controls_invalid");

        string keys = "# keys\r\nprofile = custom\r\nmove_up = Z ; forward\r\nenter_vehicle = F, e\r\nmap = none\r\nkeyboard_driving = 1\r\n; walk = G\r\n";
        var read = GameConfig.Bindings(keys);
        Check("keys: actions are read, settings and comments are not",
            read.Select(b => b.Action).SequenceEqual(new[] { "move_up", "enter_vehicle", "map" }) && read[1].Keys.SequenceEqual(new[] { "F", "E" }) && read[2].Keys.Length == 0);
        string rebound = GameConfig.SetBindings(keys, new Dictionary<string, string[]> { ["move_up"] = new[] { "W", "UP" }, ["enter_vehicle"] = Array.Empty<string>(), ["profile"] = new[] { "X" } });
        Check("keys: only the bound lines change, comments and settings stay",
            rebound == keys.Replace("move_up = Z ;", "move_up = W, UP ;").Replace("enter_vehicle = F, e", "enter_vehicle = none"), rebound);
        Check("keys: a name that is no key is refused", Code(() => GameConfig.SetBindings(keys, new Dictionary<string, string[]> { ["map"] = new[] { "M = 1" } })) == "invalid_value");
    }

    static void Launch(PortInfo port, string root)
    {
        var prefs = new PortPrefs { SeriesS = true };
        var plan = Game.Plan(port, prefs);
        // series-s.cmd: powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0bin\launch.ps1" -SeriesS
        Check("Series S starts the port's own script as series-s.cmd does",
            plan.Arguments == $"-NoProfile -ExecutionPolicy Bypass -File \"{port.Folder}\\bin\\launch.ps1\" -SeriesS" && plan.File.EndsWith("powershell.exe"), plan.Arguments);
        Check("Series X with the intro", Game.Plan(port, new PortPrefs { Intro = true }).Arguments.EndsWith("launch.ps1\" -Intro"));

        prefs = new PortPrefs { Profile = "data-coop" };
        Game.WriteProfileScript(port, prefs);
        string stock = File.ReadAllText(Path.Combine(port.Folder, @"bin\launch.ps1")), ours = File.ReadAllText(Path.Combine(port.Folder, @"bin\launch-profile.ps1"));
        Check("another data folder: the same script, only the data folder differs",
            Game.Plan(port, prefs).Arguments.Contains(@"bin\launch-profile.ps1") && ours == stock.Replace("Join-Path $here 'data'", "Join-Path $here 'data-coop'") && ours != stock);

        prefs = new PortPrefs { Mods = false };
        Game.WriteProfileScript(port, prefs);
        ours = File.ReadAllText(Path.Combine(port.Folder, @"bin\launch-profile.ps1"));
        Check("without mods: the same script, told not to load them after it cleared the variables",
            Game.Plan(port, prefs).Arguments.Contains(@"bin\launch-profile.ps1") && ours.Replace("$env:LARP_NO_MODS = '1'\r\n", "") == stock
            && ours.IndexOf("LARP_NO_MODS") < ours.IndexOf("$env:LARP_DATA_DIR") && ours.IndexOf("LARP_NO_MODS") > ours.IndexOf("Remove-Item"));
        Check("with mods and the main data folder: the port's own script", Game.Plan(port, new PortPrefs()).Arguments.Contains(@"bin\launch.ps1"));

        string mods = Ports.ModsDir(port), pick = Path.Combine(root, "picked.asi");
        File.WriteAllText(pick, "a mod");
        Mods.Add(mods, new[] { pick });
        Mods.Toggle(mods, "picked.asi", false);
        bool aside = Mods.List(mods) is [{ Name: "picked.asi", On: false }] && File.Exists(Path.Combine(mods, "picked.asi.off"));
        Mods.Toggle(mods, "picked.asi", true);
        File.WriteAllText(Path.Combine(mods, "notes.txt"), "");
        Check("mods: added beside options.ini, put aside and given back, other files ignored",
            mods == Path.Combine(port.Folder, "mods") && aside && Mods.List(mods) is [{ Name: "picked.asi", On: true, Size: 5 }]);
        Check("mods: a name outside the folder or that is no mod is refused",
            Code(() => Mods.Toggle(mods, @"..\bin\larp.exe", false)) == "bad_path" && Code(() => Mods.PathOf(mods, "notes.txt")) == "bad_path" && Code(() => Mods.Add(mods, new[] { Path.Combine(mods, "notes.txt") })) == "bad_path");

        Check("delete: a drive's root and a folder that holds the game are refused, a port's folder is not",
            Ports.RemovalBlocker(Path.GetPathRoot(root)!, Array.Empty<string>()) == "bad_path" && Ports.RemovalBlocker(port.Folder, new[] { Path.Combine(port.Folder, "game") }) == null);

        string bare = Path.Combine(root, "vodka"), game = Path.Combine(root, "game");
        Directory.CreateDirectory(bare);
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(bare, "vodka.exe"), "not a program");
        File.WriteAllText(Path.Combine(bare, "CHANGELOG.md"), "# Changelog\n\n## 0.5.5 — notes\n");
        File.WriteAllText(Path.Combine(game, Ports.GameExe), "");
        var vodka = Ports.Inspect(bare);
        Check("a bare vodka.exe is a VODKA port, version from its changelog", vodka is { Kind: "VODKA", Version: "0.5.5", Script: false });
        var direct = Game.Plan(vodka!, new PortPrefs { SeriesS = true, GameDir = game, StreamBudget = "3000", FgBackend = "streamline" });
        Check("a port without script is started by its program, with the family's command line",
            direct.File == vodka!.Core && direct.Arguments == $"run \"{game}\\{Ports.GameExe}\" --execute --console series-s --stream-budget 3000 -- -skipToIIS" &&
            direct.Env["LARP_GAME_DIR"] == game && direct.Env["LARP_FG_BACKEND"] == "streamline", direct.Arguments);
        var wanted = new PortPrefs { GameDir = game, MfgUnlocker = true };
        bool without = !Game.Plan(vodka, wanted).Env.ContainsKey("LARP_MFG_UNLOCKER");
        Directory.CreateDirectory(Path.Combine(bare, "mfg"));
        File.WriteAllText(Path.Combine(bare, @"mfg\MFGUnlocker.dll"), "");
        Check("delete: the folder the game is in stays", Ports.RemovalBlocker(root, new[] { game }) == "holds_game" && Ports.RemovalBlocker(game, Array.Empty<string>()) == "holds_game");
        Check("without mods: a port without script is told so", Game.Plan(vodka, new PortPrefs { GameDir = game, Mods = false }).Env["LARP_NO_MODS"] == "1" && !Game.Plan(vodka, wanted).Env.ContainsKey("LARP_NO_MODS"));
        Check("VODKA fills a wide screen: asked for, or by itself on a screen wider than 16:9",
            Game.Plan(vodka, new PortPrefs { GameDir = game, Ultrawide = true }).Env["LARP_ULTRAWIDE"] == "1"
            && !Game.Plan(vodka, new PortPrefs { GameDir = game, Ultrawide = false }).Env.ContainsKey("LARP_ULTRAWIDE")
            && Game.WiderThan16By9(3440, 1440) && Game.WiderThan16By9(5120, 1440) && !Game.WiderThan16By9(2560, 1440) && !Game.WiderThan16By9(1920, 1200));
        // VI-Ultrawide's DLL beside a program: put aside and given back, never deleted (the download is not tried here).
        string dxgi = Catalog.UltrawideDll(vodka);
        File.WriteAllText(dxgi, "mod");
        Catalog.SetUltrawideDll(vodka, false, _ => { }, _ => { });
        bool steppedAside = !File.Exists(dxgi) && File.ReadAllText(dxgi + ".off") == "mod";
        Catalog.SetUltrawideDll(vodka, true, _ => { }, _ => { });
        Check("VI-Ultrawide's DLL steps aside and comes back", steppedAside && File.ReadAllText(dxgi) == "mod" && !File.Exists(dxgi + ".off"));
        File.Delete(dxgi);
        Check("VODKA is given the unlocker's path only when the option is on and the file is there",
            without && Game.Plan(vodka, wanted).Env["LARP_MFG_UNLOCKER"] == Path.Combine(bare, @"mfg\MFGUnlocker.dll")
            && !Game.Plan(vodka, new PortPrefs { GameDir = game }).Env.ContainsKey("LARP_MFG_UNLOCKER"));
        File.Delete(Path.Combine(bare, @"mfg\MFGUnlocker.dll"));
    }

    static void Updater(string root)
    {
        string port = Path.Combine(root, "city"), store = Path.Combine(root, "city-store");
        Directory.CreateDirectory(Path.Combine(port, "bin"));
        Directory.CreateDirectory(Path.Combine(port, "data"));
        void Build(string folder, string tag, string exe)
        {
            File.WriteAllText(Path.Combine(folder, @"bin\larp.exe"), exe);
            File.WriteAllText(Path.Combine(folder, "BUILD.txt"), $"LarpCity {tag} - Windows NVIDIA (FULL)\nlarp.exe SHA-256: {Files.Hash(Path.Combine(folder, @"bin\larp.exe"))}\n");
        }
        Build(port, "v1.0.0", "old program");
        File.WriteAllText(Path.Combine(port, "series-x.cmd"), "stock script");
        File.WriteAllText(Path.Combine(port, @"data\save"), "my progress");
        File.WriteAllText(Path.Combine(port, "options.ini"), "frame_rate = 40\n");

        string package = Path.Combine(root, "package", "Larp");
        Directory.CreateDirectory(Path.Combine(package, "bin"));
        Directory.CreateDirectory(Path.Combine(package, "data"));
        Build(package, "v9.9.9", "new program");
        File.WriteAllText(Path.Combine(package, "BUILD.txt"), File.ReadAllText(Path.Combine(package, "BUILD.txt")).Replace("(FULL)", "(UPDATE)"));
        File.WriteAllText(Path.Combine(package, "series-x.cmd"), "new script");
        File.WriteAllText(Path.Combine(package, @"bin\new.dll"), "new file");
        File.WriteAllText(Path.Combine(package, "user.example.ps1"), "a file this launcher never heard of");
        File.WriteAllText(Path.Combine(package, "user.ps1"), "someone else's settings");
        File.WriteAllText(Path.Combine(port, "user.ps1"), "my settings");
        File.WriteAllText(Path.Combine(package, @"data\save"), "someone else's progress");
        File.WriteAllText(Path.Combine(package, "options.ini"), "frame_rate = 30\n");
        string zip = Path.Combine(root, "update.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "package"), "*", SearchOption.AllDirectories))
                archive.CreateEntryFromFile(file, Path.GetRelativePath(Path.Combine(root, "package"), file).Replace('\\', '/'));
        var release = new Release("v9.9.9", new Uri("https://example.invalid/"), new Uri("https://example.invalid/u.zip"), Files.Hash(zip), new FileInfo(zip).Length);

        bool playing = false;
        var installer = new UpdateInstaller(port, store, () => playing);
        installer.Adopt();
        string Exe() => File.ReadAllText(Path.Combine(port, @"bin\larp.exe"));

        playing = true;
        string stage = installer.CreateStage();
        Check("no update while the game runs", Code(() => installer.Install(release, zip, stage)) == "game_running" && Exe() == "old program");
        playing = false;

        Check("an install cut in the middle is undone", Code(() => installer.Install(release, zip, stage, () => throw new AppError("cut"))) == "cut"
            && Exe() == "old program" && File.ReadAllText(Path.Combine(port, "series-x.cmd")) == "stock script" && !installer.RecoveryPending);
        installer.CleanStage(stage);

        stage = installer.CreateStage();
        installer.Install(release, zip, stage);
        installer.CleanStage(stage);
        Check("the update is installed", installer.Current().Tag == "v9.9.9" && Exe() == "new program" && File.Exists(Path.Combine(port, @"bin\new.dll")));
        Check("a new file at the port's root comes with the update, the user's own stays",
            File.Exists(Path.Combine(port, "user.example.ps1")) && File.ReadAllText(Path.Combine(port, "user.ps1")) == "my settings");
        Check("saves and the user's files are left alone", File.ReadAllText(Path.Combine(port, @"data\save")) == "my progress" && File.ReadAllText(Path.Combine(port, "options.ini")) == "frame_rate = 40\n");
        Check("saves were copied before the update", Directory.GetFiles(Path.Combine(store, "Backups"), "save", SearchOption.AllDirectories).Any(f => File.ReadAllText(f) == "my progress"));

        Check("one step back gives the previous version", installer.Rollback() == "v1.0.0" && Exe() == "old program" && !File.Exists(Path.Combine(port, @"bin\new.dll"))
            && installer.State().HeldTag == "v9.9.9" && File.ReadAllText(Path.Combine(port, @"data\save")) == "my progress");

        string foreign = Path.Combine(root, "foreign.zip");
        File.Copy(zip, foreign);
        using (var archive = ZipFile.Open(foreign, ZipArchiveMode.Update))
            using (var w = new StreamWriter(archive.CreateEntry("Larp/tools/x.dll").Open())) w.Write("x");
        stage = installer.CreateStage();
        Check("an archive with a folder that is not the port's is refused",
            Code(() => installer.Install(release with { Digest = Files.Hash(foreign), Size = new FileInfo(foreign).Length }, foreign, stage)) == "update_archive" && Exe() == "old program");
        installer.CleanStage(stage);

        File.WriteAllText(Path.Combine(port, "series-x.cmd"), "my own script");
        stage = installer.CreateStage();
        Check("a script the user changed stops the update", Code(() => installer.Install(release, zip, stage)) == "update_custom_script" && Exe() == "old program");
        installer.CleanStage(stage);
    }

    // Opt-in (LEONIDA_TEST_NET=1): the real catalog, then each offer this card supports is downloaded, verified and
    // installed in the throw-away folder. Nothing downloaded is executed.
    static void Network(string root)
    {
        var offers = Catalog.Offers(Catalog.DetectGpu());
        Check("net: the catalog lists LarpCity and VODKA", offers.Any(o => o.Id == "larpcity") && offers.Any(o => o.Id == "vodka"),
            string.Join(", ", offers.Select(o => $"{o.Name} {o.Tag} {o.Variant} {o.Size >> 20} MB")));
        var bare = Ports.Inspect(Path.Combine(root, "vodka"))!;
        foreach (var extra in new[] { Catalog.Mfg, Catalog.Xess })
        {
            Catalog.InstallExtra(bare, extra, _ => { }, _ => { });
            Check($"net: {extra.Label} is downloaded and every file matches its pinned SHA-256", Catalog.ExtraInstalled(bare, extra),
                string.Join(", ", Directory.GetFiles(Catalog.ExtraDir(bare, extra)).Select(Path.GetFileName)));
        }
        foreach (var offer in offers.Where(o => o.Supported))
        {
            int last = -1;
            string folder = Catalog.Install(offer, Path.Combine(root, "net"), p => last = p);
            var port = Ports.Inspect(folder);
            Check($"net: {offer.Name} {offer.Tag} is downloaded, verified, installed and recognised",
                port != null && port.Kind.Equals(offer.Name, StringComparison.OrdinalIgnoreCase) && offer.Tag.Contains(port.Version.TrimStart('v')) && last == 100,
                $"{port?.Kind} {port?.Version} core {Path.GetFileName(port?.Core)} script {port?.Script} progress {last}");
            if (port?.Script != true) continue;
            Check($"net: {offer.Name} is a build the updater knows", new UpdateInstaller(folder, Path.Combine(root, "net-store"), () => false).Current().Tag.Length > 0);
            Check($"net: {offer.Name} starts through its own script", Game.Plan(port, new PortPrefs()).Arguments.EndsWith("bin\\launch.ps1\""), Game.Plan(port, new PortPrefs()).Arguments);
        }
    }

    // The launcher's own update: which release is taken, and the exchange of the two exe files.
    static void OwnUpdate(string root)
    {
        string digest = "sha256:" + new string('a', 64);
        System.Text.Json.JsonElement Release(string tag, string url, string? sha, bool pre = false) => System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(new
            {
                tag_name = tag, draft = false, prerelease = pre,
                assets = new object[] { new { name = "notes.txt", browser_download_url = "x", size = 1 }, new { name = SelfUpdate.Asset, browser_download_url = url, size = 48_000_000, digest = sha } },
            })).RootElement;
        string Url(string tag) => $"https://github.com/{SelfUpdate.Repo}/releases/download/{tag}/{SelfUpdate.Asset}";
        var now = new Version(1, 0, 0);
        var found = SelfUpdate.Pick(Release("v1.0.1", Url("v1.0.1"), digest), now);
        Check("own update: a newer release with the exe and its SHA-256 is taken", found is { Tag: "v1.0.1", Size: 48_000_000 } && found.Digest == new string('a', 64));
        Check("own update: the same or an older version is left alone",
            SelfUpdate.Pick(Release("v1.0.0", Url("v1.0.0"), digest), now) == null && SelfUpdate.Pick(Release("v0.9.9", Url("v0.9.9"), digest), now) == null);
        Check("own update: no SHA-256, another address or a pre-release is refused",
            SelfUpdate.Pick(Release("v1.0.1", Url("v1.0.1"), null), now) == null
            && SelfUpdate.Pick(Release("v1.0.1", "https://example.com/LeonidaLauncher.exe", digest), now) == null
            && SelfUpdate.Pick(Release("v1.0.1", Url("v1.0.1"), digest, pre: true), now) == null);
        Check("own update: the running build has a version", SelfUpdate.Current > new Version(0, 0, 0), SelfUpdate.Current.ToString());

        string dir = Path.Combine(root, "own"), exe = Path.Combine(dir, "LeonidaLauncher.exe");
        Directory.CreateDirectory(dir);
        File.WriteAllText(exe, "old");
        File.WriteAllText(exe + ".new", "new");
        // Held open the way Windows holds a running exe: it can be renamed, not written.
        using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            SelfUpdate.Swap(exe + ".new", exe);
        Check("own update: the new exe takes the place of the one in use", File.ReadAllText(exe) == "new" && File.ReadAllText(exe + ".old") == "old" && !File.Exists(exe + ".new"));
        SelfUpdate.Clean(exe);
        Check("own update: the previous exe is removed at the next start", !File.Exists(exe + ".old") && File.ReadAllText(exe) == "new");
        bool threw = false;
        try { SelfUpdate.Swap(exe + ".new", exe); } catch (IOException) { threw = true; }
        Check("own update: a missing download leaves the exe in place", threw && File.ReadAllText(exe) == "new");
    }

    static void Archives(string root)
    {
        string zip = Path.Combine(root, "full.zip"), target = Path.Combine(root, "unpacked");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "Larp/bin/larp.exe", "Larp/series-x.cmd", "INSTALL.txt" })
                using (var w = new StreamWriter(archive.CreateEntry(name).Open(), Encoding.UTF8)) w.Write(name);
        }
        Catalog.Extract(zip, target);
        Check("an archive that is one folder gives that folder's content", File.Exists(Path.Combine(target, @"bin\larp.exe")) && File.Exists(Path.Combine(target, "series-x.cmd")) && !File.Exists(Path.Combine(target, "INSTALL.txt")));

        string evil = Path.Combine(root, "evil.zip");
        using (var archive = ZipFile.Open(evil, ZipArchiveMode.Create))
            using (var w = new StreamWriter(archive.CreateEntry("../outside.txt").Open())) w.Write("x");
        Check("a name that leaves the folder is refused", Code(() => Catalog.Extract(evil, Path.Combine(root, "unpacked2"))) == "archive" && !File.Exists(Path.Combine(root, "outside.txt")));

        string port = Path.Combine(root, "v"), backups = Path.Combine(root, "v-backups");
        Directory.CreateDirectory(port);
        File.WriteAllText(Path.Combine(port, "vodka.exe"), "old");
        File.WriteAllText(Path.Combine(port, "mine.txt"), "mine");
        string update = Path.Combine(root, "vodka.zip");
        using (var archive = ZipFile.Open(update, ZipArchiveMode.Create))
            foreach (var (name, text) in new[] { ("vodka.exe", "new"), ("scripts/get-runtimes.ps1", "script") })
                using (var w = new StreamWriter(archive.CreateEntry(name).Open())) w.Write(text);
        // UpdateOver downloads: its file part is checked here through the same steps, on the local archive.
        string stage = Path.Combine(root, "v-stage");
        Catalog.Extract(update, stage);
        Check("a VODKA package unpacks as a port", Ports.Inspect(stage) is { Kind: "VODKA" } && File.Exists(Path.Combine(stage, @"scripts\get-runtimes.ps1")));

        // The script's own parameters, as VODKA 0.5.5 declares them, in a folder whose name needs quoting.
        string spaced = Path.Combine(root, "it's v");
        Directory.CreateDirectory(Path.Combine(spaced, "scripts"));
        File.WriteAllText(Path.Combine(spaced, "vodka.exe"), "x");
        File.WriteAllText(Path.Combine(spaced, @"scripts\get-runtimes.ps1"),
            "param([ValidateSet('D3D12','DLSS','Streamline','FSR','SDL3')][string[]]$Components)\n" +
            "if ($Components -contains 'Streamline') { exit 3 }\nSet-Content (Join-Path $PSScriptRoot 'got.txt') ($Components -join '+')\n");
        var vodka = Ports.Inspect(spaced)!;
        Catalog.GetRuntimes(vodka, Catalog.BaseRuntimes, _ => { });
        Check("VODKA's script receives a list of components", File.ReadAllText(Path.Combine(spaced, @"scripts\got.txt")).Trim() == "D3D12+DLSS+FSR+SDL3");
        bool before = Catalog.RuntimesMissing(vodka);
        foreach (var f in new[] { @"D3D12\D3D12Core.dll", @"dlss\nvngx_dlss.dll", @"fsr\amd_fidelityfx_upscaler_dx12.dll", "SDL3.dll" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(spaced, f))!);
            File.WriteAllText(Path.Combine(spaced, f), "x");
        }
        Check("the runtime download is offered only while a runtime is missing", before && !Catalog.RuntimesMissing(vodka) && !Catalog.RuntimesMissing(Ports.Inspect(stage)! with { Core = Path.Combine(port, "vodka.exe") }));
        Check("a failing script is reported with its exit code", Code(() => Catalog.GetRuntimes(vodka, "Streamline", _ => { })) == "runtimes");
    }

    // On copies of one real save: read, put aside, import, give back.
    static void SavesOn(string real, string root)
    {
        string? source = Ports.TitleDir(Path.Combine(real, "data"));
        string? container = source == null ? null : Directory.EnumerateDirectories(Path.Combine(source, "saves"), "SARC*~*", SearchOption.AllDirectories).FirstOrDefault();
        if (container == null) { Check("a real save to copy", false, real); return; }
        string title = Path.Combine(root, "saves-test", "7952987A"), name = Path.GetFileName(container);
        Check("an empty data folder: import makes the save active", Saves.Import(Directory.CreateDirectory(title).FullName, container) == 1);
        var list = Saves.List(title);
        Check("the save is read: title, date, progress", list is [{ Active: true, Error: null, Title.Length: > 0, Story: not null, Total: not null }], list.Count == 1 ? $"{list[0].Title} | story {list[0].Story} | total {list[0].Total} | {list[0].PlayedMs} ms | {list[0].Error}" : $"{list.Count}");
        Saves.Disable(title, list[0].Id);
        list = Saves.List(title);
        Check("put aside: the game's folder no longer holds it", list is [{ Active: false }] && !Directory.EnumerateDirectories(Path.Combine(title, "saves"), name, SearchOption.AllDirectories).Any());
        Saves.Import(title, container);
        Check("imported again: one active, one aside", Saves.List(title).Count(s => s.Active) == 1 && Saves.List(title).Count == 2);
        Saves.Import(title, container);
        Check("a third copy arrives aside, the slot being taken", Saves.List(title).Count(s => s.Active) == 1 && Saves.List(title).Count == 3);
        string aside = Saves.List(title).First(s => !s.Active).Id;
        Saves.Enable(title, aside);
        list = Saves.List(title);
        Check("given back: it takes the slot, the other goes aside", list.Count == 3 && list.Count(s => s.Active) == 1 && list.All(s => s.Id != aside));
        // Kept in step with another data folder: a missing save arrives, an equal one is left, an older one is replaced and kept.
        string twin = Directory.CreateDirectory(Path.Combine(root, "saves-twin", "7952987A")).FullName;
        Check("sync: a save the other folder lacks is copied, then nothing more", Saves.Sync(title, twin) == 1 && Saves.Sync(title, twin) == 0 && Saves.Sync(twin, title) == 0
            && Saves.List(twin) is [{ Active: true, Error: null }]);
        Check("sync: the date written in the save decides", Saves.Newer("2026-12-11T19:21:00", "2026-12-11T19:20:59") && !Saves.Newer("2026-12-11T19:21:00", "2026-12-11T19:21:00") && !Saves.Newer("", "2026-12-11T19:21:00"));
        // With a second data profile on the test port holding one same slot at another date: the older one is replaced.
        var mine = Saves.List(source!).Where(s => s.Active && s.Error == null).ToList();
        foreach (var other in Directory.EnumerateDirectories(real, "data-*").Select(Ports.TitleDir).OfType<string>())
        {
            var shared = Saves.List(other).Where(s => s.Active && s.Error == null)
                .Select(s => (theirs: s, ours: mine.FirstOrDefault(m => Path.GetFileName(m.Id) == Path.GetFileName(s.Id)))).FirstOrDefault(x => x.ours != null && x.ours.Date != x.theirs.Date);
            if (shared.ours == null) continue;
            string slot = Path.GetFileName(shared.ours.Id);
            bool otherIsNewer = Saves.Newer(shared.theirs.Date, shared.ours.Date);
            string older = Directory.CreateDirectory(Path.Combine(root, "saves-older", "7952987A")).FullName, newer = Directory.CreateDirectory(Path.Combine(root, "saves-newer", "7952987A")).FullName;
            Saves.Sync(otherIsNewer ? source! : other, older);
            Saves.Sync(otherIsNewer ? other : source!, newer);
            string DateIn(string t) => Saves.List(t).First(s => s.Active && Path.GetFileName(s.Id) == slot).Date;
            string latest = DateIn(newer);
            Saves.Sync(older, newer);
            bool kept = DateIn(newer) == latest && !Directory.Exists(Path.Combine(newer, "saves-replaced"));
            Check("sync: an older save is replaced by the newer one and kept, never the other way",
                kept && Saves.Sync(newer, older) >= 1 && DateIn(older) == latest
                && Directory.EnumerateDirectories(Path.Combine(older, "saves-replaced"), slot, SearchOption.AllDirectories).Any() && Saves.Sync(newer, older) == 0);
            break;
        }
        Check("an id outside the saves is refused", Code(() => Saves.Disable(title, @"..\..\x\SARC0001~ab")) == "bad_path");
    }
}
