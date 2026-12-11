using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeonidaLauncher;

// File helpers shared by the settings editor and the updater.
static class Files
{
    // folder\name, refused when a part of name leaves the folder, is a reserved name or goes through a link.
    public static string Guarded(string folder, string name)
    {
        string full = Path.GetFullPath(folder);
        RejectLink(full);
        foreach (var part in name.Split('\\'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part.Split('.')[0], @"\A(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\z", RegexOptions.IgnoreCase))
                throw new AppError("bad_path", name);
            full = Path.Combine(full, part);
            RejectLink(full);
        }
        return full;
    }

    static void RejectLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new AppError("bad_path", path);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    public static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // Written beside the file then moved over it, so a crash never leaves half a file. Keeps a UTF-8 mark if there was one.
    public static void WriteText(string path, string value)
    {
        bool mark = false;
        try
        {
            using var old = File.OpenRead(path);
            var head = new byte[3];
            mark = old.Read(head, 0, 3) == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
        }
        catch (IOException) { }
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(mark), leaveOpen: true))
            {
                writer.Write(value);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public static T ReadJson<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new AppError("unreadable", path);

    public static void WriteJson<T>(string path, T value) =>
        WriteText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    // A folder or a file goes to the Recycle Bin, never straight to nothing: Windows asks by itself when the folder is too
    // large for the bin and would be destroyed. False when the user gave up there.
    public static bool Recycle(string path, IntPtr window)
    {
        var op = new SHFILEOPSTRUCT { hwnd = window, wFunc = 3 /* FO_DELETE */, pFrom = Path.GetFullPath(path) + "\0",
            fFlags = 0x0040 /* ALLOWUNDO */ | 0x0010 /* NOCONFIRMATION */ | 0x4000 /* WANTNUKEWARNING */ };
        int code = SHFileOperation(ref op);
        if (code != 0 && code != 0x4C7 /* cancelled */) throw new AppError("io", $"SHFileOperation 0x{code:X}");
        return !Directory.Exists(path) && !File.Exists(path);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings; public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
