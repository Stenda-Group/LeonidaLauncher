namespace LeonidaLauncher;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // LeonidaLauncher.exe --self-test <report file>: checks the settings editor, the launch lines and the updater
        // on throw-away folders, then exits (0 when everything holds).
        if (args.Length == 2 && args[0] == "--self-test") return SelfTest.Run(args[1]);

        // LEONIDA_APP_FOLDER: a trial instance with its own preferences, beside the one already open.
        string? trial = Environment.GetEnvironmentVariable("LEONIDA_APP_FOLDER");
        if (!string.IsNullOrWhiteSpace(trial)) AppSettings.AppFolder = Path.GetFullPath(trial);
        using var instance = new Mutex(true, @"Local\LeonidaLauncher" + (trial == null ? "" : "-trial"), out bool first);
        if (!first) return 0;  // already open
        ApplicationConfiguration.Initialize();
        // A newer launcher on GitHub replaces this one before the window opens (SelfUpdate).
        if (SelfUpdate.Run(args, instance.Dispose)) return 0;
        Application.Run(new MainWindow());
        return 0;
    }
}
