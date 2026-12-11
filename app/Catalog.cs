using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LeonidaLauncher;

// The graphics card of this PC. Vendor: nvidia, amd, intel or other. Series: 20, 30, 40, 50 for a GeForce RTX, else 0.
sealed record Gpu(string Name, string Vendor, int VramMb, int Series)
{
    public bool Rtx => Series > 0;
    // The LarpCity package made for this card.
    public string Variant => Vendor switch { "amd" => "amd", "intel" => "arc", _ => "nvidia" };
}

// A port that can be downloaded: one archive of one GitHub release, with the SHA-256 GitHub publishes for it.
sealed record Offer(string Id, string Name, string Tag, string Variant, bool Prerelease, string Url, string Digest,
    long Size, string Page, bool Supported, bool Recommended);

// What is published on GitHub for each port, what suits this PC, and how to install it.
// Nothing here is the launcher's opinion: the rules are the projects' own (their README and release notes).
//   LarpCity (larpcity/larp): one FULL archive per card family - NVIDIA in the stable release, AMD beside it,
//     Intel Arc as a test pre-release. "series-s for 8-12 GB of video memory, series-x for 16 GB and more."
//   VODKA (skuza-oss/vodka): "built and tested on NVIDIA only", a GeForce RTX is required.
//   CNF's original larp publishes source code only: there is nothing to download, it is only detected.
static class Catalog
{
    const string LarpRepo = "larpcity/larp", VodkaRepo = "skuza-oss/vodka", StreamlineRepo = "NVIDIA-RTX/Streamline";
    public static readonly string[] StreamlineFiles =
        { "sl.interposer.dll", "sl.common.dll", "sl.dlss_g.dll", "sl.reflex.dll", "sl.pcl.dll", "nvngx_dlssg.dll" };
    static readonly HttpClient Http = Client();
    static readonly object CacheLock = new();
    static (DateTime at, string variant, List<Offer> offers)? _cache;

    static HttpClient Client()
    {
        var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LeonidaLauncher/1.0");
        return http;
    }

    // ---------------------------------------------------------------- this PC

    // Read from the display adapters' registry keys (no WMI): the card with the most video memory.
    public static Gpu DetectGpu()
    {
        Gpu best = new("", "other", 0, 0);
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in cls?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!Regex.IsMatch(name, @"\A\d{4}\z")) continue;
                using var key = cls!.OpenSubKey(name);
                if (key?.GetValue("DriverDesc") is not string desc) continue;
                long bytes = key.GetValue("HardwareInformation.qwMemorySize") switch
                {
                    long l => l, int i => (uint)i, byte[] { Length: >= 8 } b => BitConverter.ToInt64(b, 0), _ => 0,
                };
                var gpu = Describe(desc, (int)(bytes / 1048576));
                if (best.Name.Length == 0 || gpu.VramMb > best.VramMb) best = gpu;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return best;
    }

    public static Gpu Describe(string name, int vramMb)
    {
        string vendor = Regex.IsMatch(name, "nvidia|geforce|rtx|gtx", RegexOptions.IgnoreCase) ? "nvidia"
            : Regex.IsMatch(name, @"\bamd\b|radeon", RegexOptions.IgnoreCase) ? "amd"
            : Regex.IsMatch(name, @"intel|\barc\b", RegexOptions.IgnoreCase) ? "intel" : "other";
        var rtx = Regex.Match(name, @"RTX\s*(\d)0\d\d", RegexOptions.IgnoreCase);
        return new Gpu(name, vendor, vramMb, vendor == "nvidia" && rtx.Success ? int.Parse(rtx.Groups[1].Value) * 10 : 0);
    }

    // The console the game is told it runs on: LarpCity's guide gives Series X to cards with 16 GB and more.
    // 15.5 GB: a "16 GB" card reports a little less.
    public static bool AdviseSeriesS(Gpu gpu) => gpu.VramMb > 0 && gpu.VramMb < 15_872;

    // LarpCity's frame-generation table: what works on which card without adding anything.
    public static string AdviseFrameGeneration(Gpu gpu) => gpu.Series switch { >= 50 => "dlss6", 40 => "dlss2", _ => "fsr" };

    // ---------------------------------------------------------------- what GitHub publishes

    public static List<Offer> Offers(Gpu gpu)
    {
        lock (CacheLock)
            if (_cache is { } c && c.variant == gpu.Variant && DateTime.UtcNow - c.at < TimeSpan.FromMinutes(10)) return c.offers;
        var offers = new List<Offer>();
        if (Larp(gpu.Variant, "FULL") is { } larp)
            offers.Add(new Offer("larpcity", "LarpCity", larp.tag, gpu.Variant, larp.pre, larp.url, larp.digest, larp.size, larp.page, true, true));
        if (Vodka() is { } vodka)
            offers.Add(vodka with { Supported = gpu.Rtx });
        lock (CacheLock) _cache = (DateTime.UtcNow, gpu.Variant, offers);
        return offers;
    }

    internal static JsonElement Api(string path, int seconds = 30)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + path);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var response = Http.Send(request, deadline.Token);
        if (!response.IsSuccessStatusCode) throw new AppError("feed", $"GitHub {(int)response.StatusCode}");
        using var doc = JsonDocument.Parse(response.Content.ReadAsStream(deadline.Token));
        return doc.RootElement.Clone();
    }

    // The newest release that carries this card family's archive: a stable one when there is one (NVIDIA, AMD),
    // else a test pre-release (Intel Arc has nothing else).
    static (string tag, bool pre, string url, string digest, long size, string page)? Larp(string variant, string kind)
    {
        var pattern = new Regex(variant == "nvidia" ? $@"\Alarp-v[\w.-]+?-windows(-nvidia)?-{kind}\.zip\z" : $@"\Alarp-v[\w.-]+-windows-{variant}-{kind}\.zip\z");
        (string, bool, string, string, long, string)? test = null;
        foreach (var release in Api(LarpRepo + "/releases?per_page=30").EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            bool pre = release.GetProperty("prerelease").GetBoolean();
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (!pattern.IsMatch(name) || (variant == "nvidia" && Regex.IsMatch(name, "-(amd|arc|linux)-"))) continue;
                if (Asset(LarpRepo, tag, asset) is not { } a) continue;
                var found = (tag, pre, a.url, a.digest, a.size, $"https://github.com/{LarpRepo}/releases/tag/{tag}");
                if (!pre) return found;
                test ??= found;
            }
        }
        return test;
    }

    public static Offer? Vodka()
    {
        var release = Api(VodkaRepo + "/releases/latest");
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
            if (asset.GetProperty("name").GetString() == "vodka-win64.zip" && Asset(VodkaRepo, tag, asset) is { } a)
                return new Offer("vodka", "VODKA", tag, "nvidia", false, a.url, a.digest, a.size, $"https://github.com/{VodkaRepo}/releases/tag/{tag}", true, false);
        return null;
    }

    // An archive is taken only from the release it belongs to, and only with the SHA-256 GitHub computed for it.
    internal static (string url, string digest, long size)? Asset(string repo, string tag, JsonElement asset)
    {
        string name = asset.GetProperty("name").GetString() ?? "", url = asset.GetProperty("browser_download_url").GetString() ?? "";
        string? digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        long size = asset.GetProperty("size").GetInt64();
        if (url != $"https://github.com/{repo}/releases/download/{tag}/{name}" || digest == null ||
            !Regex.IsMatch(digest, @"\Asha256:[0-9a-f]{64}\z", RegexOptions.IgnoreCase) || size is <= 0 or > 1024L * 1024 * 1024) return null;
        return (url, digest[7..], size);
    }

    // ---------------------------------------------------------------- download and install

    public static void Download(string url, string digest, long size, string destination, Action<int> progress, int minutes = 30)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(minutes));
        using var response = Http.Send(new HttpRequestMessage(HttpMethod.Get, url), HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (!response.IsSuccessStatusCode) throw new AppError("download", $"{(int)response.StatusCode}");
        using var remote = response.Content.ReadAsStream(deadline.Token);
        using var local = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[256 * 1024];
        long total = 0;
        int count, last = -1;
        while ((count = remote.Read(buffer, 0, buffer.Length)) != 0)
        {
            total += count;
            if (total > size) throw new AppError("download", "larger than announced");
            hash.AppendData(buffer, 0, count);
            local.Write(buffer, 0, count);
            int percent = (int)(total * 100 / size);
            if (percent != last) progress(last = percent);
        }
        if (total != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new AppError("download", "the file is not the one published");
    }

    // Unpacks an archive into an empty folder. An archive that is one folder (Larp\...) gives that folder's content.
    // Names that would leave the folder, links and oversized archives are refused.
    public static void Extract(string zip, string target)
    {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > 20_000 || archive.Entries.Sum(e => e.Length) > 4L * 1024 * 1024 * 1024) throw new AppError("archive", "larger than expected");
        var files = archive.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
        // One folder, perhaps with a text note beside it (INSTALL-UPDATE.txt): the folder is the package.
        var folders = files.Where(e => e.FullName.Contains('/')).Select(e => e.FullName.Split('/')[0]).Distinct().ToList();
        var loose = files.Where(e => !e.FullName.Contains('/')).ToList();
        string? prefix = folders.Count == 1 && (loose.Count == 0 || (loose.Count == 1 && loose[0].FullName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
            ? folders[0] + "/" : null;
        Directory.CreateDirectory(target);
        foreach (var entry in files)
        {
            string name = entry.FullName;
            if (name.Contains('\\') || name.Contains(':') || name.Split('/').Any(part => part is "" or "." or "..") ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new AppError("archive", name);
            if (prefix != null) { if (!name.StartsWith(prefix)) continue; name = name[prefix.Length..]; }
            string path = Files.Guarded(target, name.Replace('/', '\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: false);
        }
    }

    // Downloads the port into a new folder under parent and returns that folder.
    public static string Install(Offer offer, string parent, Action<int> progress)
    {
        string target = Path.Combine(parent, offer.Name);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) target = Path.Combine(parent, $"{offer.Name}-{offer.Tag}");
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) throw new AppError("folder_taken", target);
        string zip = Path.Combine(Path.GetTempPath(), $"leonida-{Guid.NewGuid():N}.zip");
        try
        {
            Download(offer.Url, offer.Digest, offer.Size, zip, progress);
            progress(100);
            Extract(zip, target);
        }
        finally { File.Delete(zip); }
        if (Ports.Inspect(target) == null) throw new AppError("archive", "no port inside");
        return target;
    }

    // ---------------------------------------------------------------- optional extras (MFG Unlocker, Intel XeSS)

    public sealed record Extra(string Id, string Label, string Folder, string Url, string ZipSha, long Size, (string Name, string Source, string Sha)[] Files);

    // No port ships these (their licences forbid it): each comes from its publisher's own release, on request.
    // Releases and SHA-256 are the ones VODKA's scripts\get-runtimes.ps1 pins; LarpCity's frame-generation.md names
    // the same MFG Unlocker. The unlocker's DLL is unsigned: its SHA-256 is the only check there is.
    // shortcut: pinned releases (MFG Unlocker 1.7.3, XeSS SDK 3.0.2), change these lines when the ports name newer ones.
    public static readonly Extra Mfg = new("mfg", "MFG Unlocker 1.7.3", "mfg",
        "https://github.com/dashdogy/MFG-Unlocker/releases/download/v1.7.3/MFGUnlocker-v1.7.3.zip",
        "004A22747FD00AA0EA906B5D9A6F2F7EF35578631B7F3849DA73CBA811CD1222", 5_365_303,
        new[] { ("MFGUnlocker.dll", "MFGUnlocker.dll", "AE31D1D40AD47C017E7A61C94B40EE828475EBC544BF4A84711C70B7FA46DB7C") });

    public static readonly Extra Xess = new("xess", "Intel XeSS 3.0.2", "xess",
        "https://github.com/intel/xess/releases/download/v3.0.2/XeSS_SDK_3.0.2.zip",
        "88B8A373F30E33F3558A77A93E634F11B8132FC3047EA1A8EDEEAD32B8471990", 76_839_749,
        new[]
        {
            ("libxess.dll", "bin/libxess.dll", "251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7"),
            ("libxess_fg.dll", "bin/libxess_fg.dll", "EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27"),
            ("libxell.dll", "bin/libxell.dll", "D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7"),
            ("LICENSE.txt", "LICENSE.txt", "784BE42C39A4A4D03CF85D88E15E59D75828FCA773CE45B8DBFFFBD7EAF208DF"),
        });

    // Where the ports look: mfg\ and xess\ beside their program (LarpCity: bin\mfg, VODKA: mfg and xess).
    public static string ExtraDir(PortInfo port, Extra extra) => Path.Combine(Path.GetDirectoryName(port.Core)!, extra.Folder);

    public static bool ExtraInstalled(PortInfo port, Extra extra) => extra.Files.All(f => File.Exists(Path.Combine(ExtraDir(port, extra), f.Name)));

    // shortcut: by name. Only VODKA reads XeSS (upscaler and frame generation); larp.exe 1.3.0 holds no XeSS code.
    public static bool ReadsXess(PortInfo port) => port.Kind == "VODKA";

    public static void InstallExtra(PortInfo port, Extra extra, Action<int> progress, Action<string> log)
    {
        if (ExtraInstalled(port, extra)) return;
        string zip = Path.Combine(Path.GetTempPath(), $"leonida-{Guid.NewGuid():N}.zip"), stage = zip + ".d";
        try
        {
            Download(extra.Url, extra.ZipSha, extra.Size, zip, progress);
            Directory.CreateDirectory(stage);
            using (var archive = ZipFile.OpenRead(zip))
                foreach (var (name, source, sha) in extra.Files)
                {
                    var entry = archive.GetEntry(source) ?? throw new AppError("archive", name);
                    entry.ExtractToFile(Path.Combine(stage, name));
                    if (!Files.Hash(Path.Combine(stage, name)).Equals(sha, StringComparison.OrdinalIgnoreCase)) throw new AppError("archive", name);
                }
            string dir = ExtraDir(port, extra);
            Directory.CreateDirectory(dir);
            foreach (var (name, _, _) in extra.Files) File.Copy(Path.Combine(stage, name), Path.Combine(dir, name), overwrite: true);
            log($"{extra.Label} -> {dir}");
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    // ---------------------------------------------------------------- VI-Ultrawide (menus and HUD on a screen that is not 16:9)

    // outcome's mod, one dxgi.dll beside the port's program (VODKA has it built in). Its repository names no licence,
    // so it is never shipped: it comes from the author's latest release, at the user's request, with GitHub's SHA-256.
    const string UltrawideRepo = "outcome/VI-Ultrawide";
    public static string UltrawideDll(PortInfo port) => Path.Combine(Path.GetDirectoryName(port.Core)!, "dxgi.dll");

    // Off: the DLL steps aside under another name, nothing is deleted. On: the one put aside comes back, whatever
    // its version (it may be the user's own); only without it is the latest release downloaded.
    public static void SetUltrawideDll(PortInfo port, bool on, Action<int> progress, Action<string> log)
    {
        string dll = UltrawideDll(port), aside = dll + ".off";
        if (!on) { if (File.Exists(dll)) File.Move(dll, aside, overwrite: true); return; }
        if (File.Exists(dll)) return;
        if (File.Exists(aside)) { File.Move(aside, dll); return; }
        var release = Api(UltrawideRepo + "/releases/latest");
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
            if (asset.GetProperty("name").GetString() == "dxgi.dll" && Asset(UltrawideRepo, tag, asset) is { } a)
            {
                string part = dll + ".part";
                File.Delete(part);
                try { Download(a.url, a.digest, a.size, part, progress, minutes: 5); File.Move(part, dll); }
                finally { File.Delete(part); }
                log($"VI-Ultrawide {tag} -> {dll}");
                return;
            }
        throw new AppError("download", "VI-Ultrawide");
    }

    // ---------------------------------------------------------------- NVIDIA Streamline (frame generation through Streamline)

    public static string StreamlineDir(PortInfo port) => Path.Combine(Path.GetDirectoryName(port.Core)!, "streamline");

    public static bool StreamlineInstalled(PortInfo port) => StreamlineFiles.All(n => File.Exists(Path.Combine(StreamlineDir(port), n)));

    // The six NVIDIA files, from NVIDIA's own release: no port may ship them. VODKA has its own verified downloader
    // (scripts\get-runtimes.ps1); for the others the launcher takes them out of NVIDIA's Streamline SDK archive.
    public static void InstallStreamline(PortInfo port, Action<int> progress, Action<string> log)
    {
        if (StreamlineInstalled(port)) return;
        if (HasRuntimeScript(port)) { GetRuntimes(port, "Streamline", log); return; }
        var release = Api(StreamlineRepo + "/releases/latest");
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        var sdk = release.GetProperty("assets").EnumerateArray()
            .Where(a => a.GetProperty("name").GetString() == $"streamline-sdk-{tag}.zip")
            .Select(a => Asset(StreamlineRepo, tag, a)).FirstOrDefault(a => a != null) ?? throw new AppError("feed", "Streamline");
        string zip = Path.Combine(Path.GetTempPath(), $"leonida-{Guid.NewGuid():N}.zip"), stage = zip + ".d";
        try
        {
            Download(sdk.url, sdk.digest, sdk.size, zip, progress);
            Directory.CreateDirectory(stage);
            using (var archive = ZipFile.OpenRead(zip))
                foreach (var name in StreamlineFiles)
                {
                    var entry = archive.GetEntry("bin/x64/" + name) ?? throw new AppError("archive", name);
                    string staged = Path.Combine(stage, name);
                    entry.ExtractToFile(staged);
                    // shortcut: the signer's name is read, the signature chain is not verified here (the archive's
                    // SHA-256 was, and larp verifies sl.interposer.dll itself before loading it).
#pragma warning disable SYSLIB0057
                    string signer = "";
                    try { signer = X509Certificate.CreateFromSignedFile(staged).Subject; } catch (CryptographicException) { }
#pragma warning restore SYSLIB0057
                    if (!signer.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) throw new AppError("archive", name + " is not signed by NVIDIA");
                }
            string dir = StreamlineDir(port);
            Directory.CreateDirectory(dir);
            foreach (var name in StreamlineFiles) File.Copy(Path.Combine(stage, name), Path.Combine(dir, name), overwrite: true);
            log($"NVIDIA Streamline {tag} -> {dir}");
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    // ---------------------------------------------------------------- VODKA: its runtimes and its updates

    static string RuntimeScript(PortInfo port) => Path.Combine(Path.GetDirectoryName(port.Core)!, @"scripts\get-runtimes.ps1");
    public static bool HasRuntimeScript(PortInfo port) => File.Exists(RuntimeScript(port));

    // What the launcher asks VODKA's script for, and the main file of each: one of them absent and the port's card
    // offers the download. shortcut: presence only, the script checks the SHA-256 it pins and runs at each install and update.
    public const string BaseRuntimes = "D3D12,DLSS,FSR,SDL3";
    static readonly string[] BaseRuntimeFiles = { @"D3D12\D3D12Core.dll", @"dlss\nvngx_dlss.dll", @"fsr\amd_fidelityfx_upscaler_dx12.dll", "SDL3.dll" };
    public static bool RuntimesMissing(PortInfo port) =>
        HasRuntimeScript(port) && BaseRuntimeFiles.Any(f => !File.Exists(Path.Combine(Path.GetDirectoryName(port.Core)!, f)));

    // VODKA's own downloader: it fetches each runtime from its publisher and checks the SHA-256 it pins for each.
    public static void GetRuntimes(PortInfo port, string components, Action<string> log)
    {
        if (!Regex.IsMatch(components, @"\A[A-Za-z0-9]+(,[A-Za-z0-9]+)*\z")) throw new AppError("bad_path", components);
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            // -Command, not -File: -File hands "A,B" over as one word, which the script's list of components refuses.
            $"-NoProfile -ExecutionPolicy Bypass -Command \"& '{RuntimeScript(port).Replace("'", "''")}' -Components {components}; exit $LASTEXITCODE\"")
        { WorkingDirectory = Path.GetDirectoryName(port.Core)!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var proc = Process.Start(info) ?? throw new AppError("runtimes");
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data.TrimEnd()); };
        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data.TrimEnd()); };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        if (!proc.WaitForExit(30 * 60 * 1000)) { try { proc.Kill(true); } catch { } throw new AppError("runtimes", "timeout"); }
        if (proc.ExitCode != 0) throw new AppError("runtimes", $"exit {proc.ExitCode}");
    }

    // A newer VODKA is its whole package again: each file it brings replaces the one in place, which is kept in
    // backup first; nothing else in the folder is touched (downloaded runtimes, caches, the user's files).
    public static void UpdateOver(PortInfo port, Offer offer, string backups, Action<int> progress)
    {
        string root = Path.GetDirectoryName(port.Core)!, zip = Path.Combine(Path.GetTempPath(), $"leonida-{Guid.NewGuid():N}.zip"), stage = zip + ".d";
        string backup = Path.Combine(backups, $"{port.Kind}-{port.Version}-{DateTime.Now:yyyyMMdd-HHmmss}");
        var replaced = new List<string>();
        try
        {
            Download(offer.Url, offer.Digest, offer.Size, zip, progress);
            Extract(zip, stage);
            if (Ports.Inspect(stage) == null) throw new AppError("archive", "no port inside");
            try
            {
                foreach (var file in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories))
                {
                    string name = Path.GetRelativePath(stage, file), live = Files.Guarded(root, name), kept = Files.Guarded(backup, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                    Directory.CreateDirectory(Path.GetDirectoryName(live)!);
                    if (File.Exists(live)) File.Copy(live, kept);
                    replaced.Add(name);
                    File.Copy(file, live, overwrite: true);
                }
            }
            catch
            {
                // Back to the files as they were: the ones that existed are restored, the new ones removed.
                foreach (var name in replaced)
                {
                    string live = Path.Combine(root, name), kept = Path.Combine(backup, name);
                    if (File.Exists(kept)) File.Copy(kept, live, overwrite: true);
                    else File.Delete(live);
                }
                throw;
            }
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    public static Version ParseVersion(string text)
    {
        var m = Regex.Match(text, @"\d+\.\d+\.\d+");
        return m.Success ? Version.Parse(m.Value) : new Version(0, 0, 0);
    }
}
