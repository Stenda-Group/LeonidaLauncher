using System.Diagnostics;
using System.Globalization;

namespace LeonidaLauncher;

// How the game is started: the program, its arguments, the variables it is given.
sealed record LaunchPlan(string File, string Arguments, string WorkingDirectory, Dictionary<string, string> Env, string Display);

static class Game
{
    const string ProfileScript = @"bin\launch-profile.ps1";

    static string PowerShell => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    // A script port is started by its own bin\launch.ps1, exactly as its series-x.cmd and series-s.cmd do: the port
    // decides the rest (cache, frame rate, DLSS and FSR folders...). Any other port is started by its program, with
    // the command line the family shares: run <game exe> --execute [--console series-s] [--stream-budget N] -- [-skipToIIS].
    public static LaunchPlan Plan(PortInfo port, PortPrefs prefs)
    {
        if (port.Script)
        {
            var switches = Ports.ScriptSwitches(port);
            bool other = OtherProfile(port, prefs);
            string script = other || !prefs.Mods ? ProfileScript : @"bin\launch.ps1";
            string tail = (prefs.SeriesS && switches.Contains("SeriesS") ? " -SeriesS" : "") + (prefs.Intro && switches.Contains("Intro") ? " -Intro" : "");
            return new LaunchPlan(PowerShell, $"-NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(port.Folder, script)}\"{tail}",
                port.Folder, new(), $"powershell -NoProfile -ExecutionPolicy Bypass -File {script}{tail}" + (other ? $"   [{prefs.Profile}]" : "") + (prefs.Mods ? "" : "   [LARP_NO_MODS=1]"));
        }
        string exe = Path.Combine(prefs.GameDir, Ports.GameExe);
        string args = $"run \"{exe}\" --execute" + (prefs.SeriesS ? " --console series-s" : "")
            + (int.TryParse(prefs.StreamBudget, NumberStyles.None, CultureInfo.InvariantCulture, out int mb) && mb > 0 ? $" --stream-budget {mb}" : "")
            + " --" + (prefs.Intro ? "" : " -skipToIIS");
        // The folders its README names, when its downloader has filled them.
        string home = Path.GetDirectoryName(port.Core)!;
        var env = new Dictionary<string, string> { ["LARP_GAME_DIR"] = prefs.GameDir };
        foreach (var (variable, folder) in new[] { ("LARP_DLSS_PATH", "dlss"), ("LARP_FSR_PATH", "fsr"), ("LARP_STREAMLINE_DIR", "streamline") })
            if (Directory.Exists(Path.Combine(home, folder))) env[variable] = Path.Combine(home, folder);
        if (prefs.FgBackend == "streamline") env["LARP_FG_BACKEND"] = "streamline";
        if (!prefs.Mods) env["LARP_NO_MODS"] = "1";
        if (Ultrawide(port, prefs)) env["LARP_ULTRAWIDE"] = "1";
        string unlocker = Path.Combine(home, "mfg", "MFGUnlocker.dll");
        if (prefs.MfgUnlocker && File.Exists(unlocker)) env["LARP_MFG_UNLOCKER"] = unlocker;
        return new LaunchPlan(port.Core, args, home, env, $"{Path.GetFileName(port.Core)} {args}");
    }

    // VODKA draws 16:9 between black bars unless told to take the monitor's own shape (its built-in VI-Ultrawide);
    // LarpCity does it by itself.
    public static bool ReadsUltrawide(PortInfo port) => port.Kind == "VODKA";
    public static bool WiderThan16By9(int width, int height) => width * 9 > height * 16 * 1.05;
    public static bool Ultrawide(PortInfo port, PortPrefs prefs) =>
        ReadsUltrawide(port) && (prefs.Ultrawide ?? (Screen.PrimaryScreen is { Bounds: var b } && WiderThan16By9(b.Width, b.Height)));

    static bool OtherProfile(PortInfo port, PortPrefs prefs) =>
        !prefs.Profile.Equals("data", StringComparison.OrdinalIgnoreCase) && Ports.Profiles(port).Contains(prefs.Profile, StringComparer.OrdinalIgnoreCase);

    // The port's launch script names its data folder itself and clears every LARP_* variable first: to start on
    // another data folder or without the mods, the game goes through a copy of the script that says so, written at
    // each launch.
    public static void WriteProfileScript(PortInfo port, PortPrefs prefs)
    {
        string text = File.ReadAllText(Path.Combine(port.Folder, @"bin\launch.ps1")), ours = text;
        if (OtherProfile(port, prefs))
        {
            ours = text.Replace("Join-Path $here 'data'", $"Join-Path $here '{prefs.Profile}'");
            if (ours == text) throw new AppError("no_profile_hook", prefs.Profile);
        }
        if (!prefs.Mods)
        {
            // Before the first variable the script sets itself, so after the line that clears them all.
            var first = System.Text.RegularExpressions.Regex.Match(ours, @"(?m)^\$env:LARP_DATA_DIR\s*=");
            if (!first.Success) throw new AppError("no_mods_hook");
            ours = ours.Insert(first.Index, "$env:LARP_NO_MODS = '1'\r\n");
        }
        Files.WriteText(Files.Guarded(port.Folder, ProfileScript), ours);
    }

    // Starts the game hidden and hands every line it prints to log; done is called with the exit code.
    public static Process Start(PortInfo port, PortPrefs prefs, Action<string> log, Action<int> done)
    {
        var plan = Plan(port, prefs);
        if (port.Script && plan.Arguments.Contains(ProfileScript)) WriteProfileScript(port, prefs);
        var info = new ProcessStartInfo(plan.File, plan.Arguments)
        {
            WorkingDirectory = plan.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        foreach (var (k, v) in plan.Env) info.Environment[k] = v;
        log("> " + plan.Display);
        var proc = new Process { StartInfo = info, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data.TrimEnd()); };
        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data.TrimEnd()); };
        proc.Exited += (_, _) => { int code = -1; try { code = proc.ExitCode; } catch { } done(code); };
        if (!proc.Start()) throw new AppError("no_launcher");
        proc.StandardInput.Close();  // nothing to type: a script that asks gets an end of input, not a hang
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        return proc;
    }
}
