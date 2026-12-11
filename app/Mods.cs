namespace LeonidaLauncher;

sealed record ModFile(string Name, long Size, DateTime Date, bool On);

// The port's mods folder: .dll and .asi files the port loads before the game. A mod put aside keeps its place and
// its name with ".off" behind, which the port does not load.
static class Mods
{
    const string Off = ".off";
    static readonly string[] Kinds = { ".dll", ".asi" };

    static string Shown(string file) => file.EndsWith(Off, StringComparison.OrdinalIgnoreCase) ? file[..^Off.Length] : file;
    static bool IsMod(string name) => Kinds.Contains(Path.GetExtension(name).ToLowerInvariant());

    public static List<ModFile> List(string dir)
    {
        if (!Directory.Exists(dir)) return new();
        return new DirectoryInfo(dir).EnumerateFiles().Where(f => IsMod(Shown(f.Name)))
            .Select(f => new ModFile(Shown(f.Name), f.Length, f.LastWriteTime, Shown(f.Name) == f.Name))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // The file behind a shown name, loaded or put aside.
    public static string PathOf(string dir, string name)
    {
        if (!IsMod(name)) throw new AppError("bad_path", name);
        string on = Files.Guarded(dir, name);
        return File.Exists(on) ? on : File.Exists(on + Off) ? on + Off : throw new AppError("not_found", name);
    }

    public static void Toggle(string dir, string name, bool on)
    {
        string now = PathOf(dir, name), wanted = Files.Guarded(dir, name) + (on ? "" : Off);
        if (now.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return;
        File.Move(now, wanted, overwrite: true);  // the same mod, once loaded and once aside: the one switched wins
    }

    public static void Add(string dir, IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            string name = Path.GetFileName(file);
            if (!IsMod(name)) throw new AppError("bad_path", name);
            Directory.CreateDirectory(dir);
            File.Copy(file, Files.Guarded(dir, name), overwrite: true);
            File.Delete(Files.Guarded(dir, name) + Off);
        }
    }
}
