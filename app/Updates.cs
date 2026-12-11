using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeonidaLauncher;

// Updates of LarpCity, which publishes UPDATE archives (a SHA-256 for each on GitHub) for its NVIDIA and AMD packages.
// The logic is the one of the LarpCity Launcher this program replaces: download checked against the published
// digest, every replaced file saved first, an interrupted install undone at the next start, one step back.

sealed record Release(string Tag, Uri Page, Uri Archive, string Digest, long Size);

static class ReleaseFeed
{
    public const string ReleasesPage = "https://github.com/larpcity/larp/releases";
    const long MaxArchive = 512L * 1024 * 1024;
    static readonly HttpClient Http = Client();

    static HttpClient Client()
    {
        var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(35) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LeonidaLauncher/1.0");
        return http;
    }

    public static bool IsStableTag(string? tag) => tag is not null && Regex.IsMatch(tag, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z");

    public static async Task<Release> LatestAsync(string variant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/larpcity/larp/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        string? tag = root.GetProperty("tag_name").GetString();
        if (!IsStableTag(tag) || root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new AppError("update_feed", "not a stable release");

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            string? name = asset.GetProperty("name").GetString();
            bool ours = variant == "amd" ? name == $"larp-{tag}-amd-windows-amd-UPDATE.zip"
                : name == $"larp-{tag}-windows-UPDATE.zip" || name == $"larp-{tag}-windows-nvidia-UPDATE.zip";
            if (!ours) continue;
            string expected = $"{ReleasesPage}/download/{tag}/{name}";
            string? digest = asset.GetProperty("digest").GetString();
            long size = asset.GetProperty("size").GetInt64();
            if (asset.GetProperty("browser_download_url").GetString() != expected || digest is null ||
                !Regex.IsMatch(digest, @"\Asha256:[0-9a-f]{64}\z", RegexOptions.IgnoreCase) || size is <= 0 or > MaxArchive)
                throw new AppError("update_feed", "the UPDATE archive has no usable digest");
            return new Release(tag!, new Uri($"{ReleasesPage}/tag/{tag}"), new Uri(expected), digest[7..], size);
        }
        throw new AppError("update_feed", $"{tag} has no UPDATE archive");
    }

    public static async Task DownloadAsync(Release release, string destination)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        using var response = await Http.GetAsync(release.Archive, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        await using var remote = await response.Content.ReadAsStreamAsync(deadline.Token);
        await using var local = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long total = 0;
        int count;
        while ((count = await remote.ReadAsync(buffer, deadline.Token)) != 0)
        {
            total += count;
            if (total > release.Size) throw new AppError("update_download");
            hash.AppendData(buffer, 0, count);
            await local.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
        }
        if (total != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
            throw new AppError("update_download");
    }
}

sealed record Change(string Name, string? Before, string? After);
sealed record Snapshot(string Id, string From, string To, List<Change> Files, Dictionary<string, string> PreviousScripts);
sealed record UpdateState(string? Committed, string? LastBackup, string? HeldTag, Dictionary<string, string> Scripts);
sealed record BuildInfo(string Tag, string ExeHash, string Variant);

sealed class UpdateInstaller(string root, string store, Func<bool> isGameRunning)
{
    const string Exe = @"bin\larp.exe";
    const string Build = "BUILD.txt";
    // The user's own: an archive that carries one of these never replaces it.
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "data", "cache", "logs", "mods", "controls.ini", "options.ini", "game-dir.txt", "settings.ini", "user.ps1", "user.env"
    };
    // The scripts of the stock v1.3.0 package: a script that differs from the last one installed is the user's and stops the update.
    static readonly Dictionary<string, string> Stock130Scripts = new(StringComparer.OrdinalIgnoreCase)
    {
        [@"bin\launch.ps1"] = "C872E9D2D4F1FA6C5E4B82ABDDC3EE48DF928258699A9C418159EC27A8093349",
        [@"bin\configure.ps1"] = "5CFB68A20F34416CB2BB33F03393FCE859C23B1EAD58F7756EB234C47DC923B2",
        ["series-x.cmd"] = "3221E56BA893CDAC952EFAE1DB69B3C244C3E1F25CFE10EAB7DFEFDDB1BD8A76",
        ["series-s.cmd"] = "7785AEB45523472B8C6395719C03300FF982D46A8AF34CDB64F02CA2FC331E72",
        ["configure.cmd"] = "F0BD89AA878BAE1410E2938BE00BE10EDF12578CCEF50C8656CEFABD0AB6E1B3",
        ["update-from-old-folder.cmd"] = "0328456D984FB48EDB1EBC61A83517456E5E763E06FDEC72B6D4C3F34D92420E",
        ["2b-Optional-Defender-Exclusion-RunAsAdmin.bat"] = "CD70429BDDB75BC5BAB978384AE793BC16C5DC845315D1A98EBE0B3377D550BC"
    };

    string StateFile => Path.Combine(store, "versions.json");
    string Journal => Path.Combine(store, "update-in-progress.json");
    public string BackupsFolder => Path.Combine(store, "Backups");
    public bool RecoveryPending => File.Exists(Journal);

    public BuildInfo Current() => ReadBuild(Files.Guarded(root, Build));

    public UpdateState State() => File.Exists(StateFile)
        ? Files.ReadJson<UpdateState>(StateFile)
        : new(null, null, null, new(Stock130Scripts, StringComparer.OrdinalIgnoreCase));

    // After a fresh install by the launcher: the package's scripts, as installed, are the stock ones to compare with later.
    public void Adopt()
    {
        var scripts = Directory.EnumerateFiles(root).Select(f => Path.GetFileName(f)!).Where(n => !Protected.Contains(n))
            .Append(@"bin\launch.ps1").Append(@"bin\configure.ps1").Where(IsScript)
            .Where(n => File.Exists(Files.Guarded(root, n))).ToDictionary(n => n, n => Files.Hash(Files.Guarded(root, n)), StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(store);
        Files.WriteJson(StateFile, new UpdateState(null, null, null, scripts));
    }

    public string CreateStage()
    {
        string stage = Files.Guarded(store, $"stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        return stage;
    }

    public void CleanStage(string stage)
    {
        if (stage == Files.Guarded(store, Path.GetFileName(stage)) &&
            Regex.IsMatch(Path.GetFileName(stage), @"\Astage-[0-9a-f]{32}\z") && Directory.Exists(stage))
            Directory.Delete(stage, recursive: true);
    }

    public void Recover()
    {
        if (!RecoveryPending) return;
        EnsureStopped();
        var pending = Files.ReadJson<Snapshot>(Journal);
        if (State().Committed != pending.Id) Restore(pending);
        File.Delete(Journal);
    }

    public void Install(Release release, string zip, string stage, Action? afterFirstWrite = null)
    {
        Recover();
        EnsureStopped();
        var current = Current();
        if (Version.Parse(release.Tag[1..]) <= Version.Parse(current.Tag[1..])) throw new AppError("update_not_newer", release.Tag);
        RequireHash(Files.Guarded(root, Exe), current.ExeHash);
        if (new FileInfo(zip).Length != release.Size || !string.Equals(Files.Hash(zip), release.Digest, StringComparison.OrdinalIgnoreCase))
            throw new AppError("update_download");

        string package = Path.Combine(stage, "package");
        Directory.CreateDirectory(package);
        var names = Extract(zip, package);
        if (!names.Contains(Build) || !names.Contains(Exe)) throw new AppError("update_archive", "no BUILD.txt or bin\\larp.exe");
        var published = ReadBuild(Files.Guarded(package, Build));
        if (published.Tag != release.Tag || published.Variant != current.Variant) throw new AppError("update_archive", "the version inside differs from the one announced");
        RequireHash(Files.Guarded(package, Exe), published.ExeHash);

        var state = State();
        var updatedScripts = new Dictionary<string, string>(state.Scripts, StringComparer.OrdinalIgnoreCase);
        var files = new List<Change>();
        foreach (var name in names.OrderBy(n => n.Equals(Build, StringComparison.OrdinalIgnoreCase) ? 2 :
                     n.Equals(Exe, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        {
            string? before = HashIfExists(Files.Guarded(root, name));
            string after = Files.Hash(Files.Guarded(package, name));
            if (IsScript(name))
            {
                if (before is not null && before != after && (!updatedScripts.TryGetValue(name, out var stock) || before != stock))
                    throw new AppError("update_custom_script", name);
                updatedScripts[name] = after;
            }
            if (before != after) files.Add(new Change(name, before, after));
        }

        var snapshot = Backup(current.Tag, release.Tag, files, state.Scripts, includeData: true);
        Transact(snapshot, package, new(snapshot.Id, snapshot.Id, null, updatedScripts), afterFirstWrite);
    }

    public string Rollback()
    {
        Recover();
        EnsureStopped();
        var state = State();
        if (state.LastBackup is null) throw new AppError("update_no_previous");
        var previous = Files.ReadJson<Snapshot>(Path.Combine(SnapshotFolder(state.LastBackup), "transaction.json"));
        var current = Current();
        if (current.Tag != previous.To) throw new AppError("update_changed", current.Tag);

        var files = previous.Files.Select(c => new Change(c.Name, c.After, c.Before)).ToList();
        var snapshot = Backup(current.Tag, previous.From, files, state.Scripts, includeData: false);
        Transact(snapshot, Originals(previous), new(snapshot.Id, null, current.Tag, previous.PreviousScripts));
        return previous.From;
    }

    Snapshot Backup(string from, string to, List<Change> files, Dictionary<string, string> scripts, bool includeData)
    {
        EnsureStopped();
        var snapshot = new Snapshot(Guid.NewGuid().ToString("N"), from, to, files, scripts);
        string folder = SnapshotFolder(snapshot.Id), originals = Originals(snapshot);
        Directory.CreateDirectory(originals);
        foreach (var change in files)
        {
            string live = UpdatePath(root, change.Name);
            RequireHash(live, change.Before);
            if (change.Before is not null) CopyVerified(live, Files.Guarded(originals, change.Name), change.Before);
        }

        if (includeData)
        {
            // Every data folder (data, data-*) and the user's own files, as they were before the update.
            string backup = Path.Combine(folder, "saves-and-settings");
            Directory.CreateDirectory(backup);
            foreach (var data in Directory.EnumerateDirectories(root, "data*").Select(Path.GetFileName).OfType<string>()
                         .Where(n => Regex.IsMatch(n, @"\Adata(-[\w.-]+)?\z")))
                CopyTree(Files.Guarded(root, data), Files.Guarded(backup, data));
            foreach (var name in new[] { "game-dir.txt", "controls.ini", "options.ini" })
            {
                string live = Files.Guarded(root, name);
                if (File.Exists(live)) CopyVerified(live, Files.Guarded(backup, name), Files.Hash(live));
            }
        }

        Files.WriteJson(Path.Combine(folder, "transaction.json"), snapshot);
        return snapshot;
    }

    void Transact(Snapshot snapshot, string source, UpdateState committed, Action? afterFirstWrite = null)
    {
        EnsureStopped();
        Files.WriteJson(Journal, snapshot);
        try
        {
            foreach (var change in snapshot.Files)
            {
                EnsureStopped();
                string target = UpdatePath(root, change.Name);
                RequireHash(target, change.Before);
                Replace(change, source, target);
                afterFirstWrite?.Invoke();
                afterFirstWrite = null;
            }
            var installed = Current();
            if (installed.Tag != snapshot.To) throw new AppError("update_archive", "the installed version is not the one expected");
            RequireHash(Files.Guarded(root, Exe), installed.ExeHash);
            Files.WriteJson(StateFile, committed);
        }
        catch
        {
            Recover();
            throw;
        }
        File.Delete(Journal);
    }

    void Restore(Snapshot snapshot)
    {
        foreach (var change in snapshot.Files.AsEnumerable().Reverse())
        {
            string target = UpdatePath(root, change.Name);
            string? current = HashIfExists(target);
            if (current == change.Before) continue;
            if (current != change.After) throw new AppError("update_restore", change.Name);
            Replace(new Change(change.Name, change.After, change.Before), Originals(snapshot), target);
        }
    }

    static void Replace(Change change, string source, string destination)
    {
        if (change.After is null) File.Delete(destination);
        else CopyVerified(Files.Guarded(source, change.Name), destination, change.After);
        RequireHash(destination, change.After);
    }

    void EnsureStopped()
    {
        if (isGameRunning()) throw new AppError("game_running");
    }

    string SnapshotFolder(string id) =>
        Regex.IsMatch(id, @"\A[0-9a-f]{32}\z") ? Files.Guarded(store, $@"Backups\{id}") : throw new AppError("bad_path", id);

    string Originals(Snapshot snapshot) => Files.Guarded(SnapshotFolder(snapshot.Id), "files");

    static void CopyTree(string source, string target)
    {
        if (!Directory.Exists(source)) return;
        Directory.CreateDirectory(target);
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            string name = Path.GetFileName(path), from = Files.Guarded(source, name), to = Files.Guarded(target, name);
            if (Directory.Exists(from)) CopyTree(from, to);
            else CopyVerified(from, to, Files.Hash(from));
        }
    }

    static HashSet<string> Extract(string zip, string target)
    {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > 10_000 || archive.Entries.Sum(e => e.Length) > 2L * 1024 * 1024 * 1024)
            throw new AppError("update_archive", "larger than expected");

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            string name = entry.FullName;
            if (name.Equals("INSTALL-UPDATE.txt", StringComparison.OrdinalIgnoreCase) || name.Equals("Larp/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.StartsWith("Larp/", StringComparison.OrdinalIgnoreCase) || name.Contains('\\') ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new AppError("update_archive", name);

            string relative = name[5..].TrimEnd('/').Replace('/', '\\');
            Files.Guarded(target, relative);
            if (Protected.Contains(relative.Split('\\')[0]) || IsStreamlinePath(relative)) continue;
            string path = UpdatePath(target, relative, directory: name.EndsWith('/'));
            if (name.EndsWith('/')) continue;
            if (!files.Add(relative)) throw new AppError("update_archive", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
        }
        return files;
    }

    // Only the port's own files are ever replaced: the files at its root (each release may bring new ones: v1.3.1
    // added user.example.ps1, which a fixed list refused) and what is under bin (Streamline aside). Any other folder is refused.
    static string UpdatePath(string folder, string name, bool directory = false)
    {
        if (IsStreamlinePath(name) || !((!directory && !name.Contains('\\')) || name.StartsWith(@"bin\", StringComparison.OrdinalIgnoreCase) ||
              (directory && name.Equals("bin", StringComparison.OrdinalIgnoreCase))))
            throw new AppError("update_archive", name);
        return Files.Guarded(folder, name);
    }

    static bool IsStreamlinePath(string path) =>
        path.Equals(@"bin\streamline", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"bin\streamline\", StringComparison.OrdinalIgnoreCase);

    static bool IsScript(string name) => Path.GetExtension(name).ToLowerInvariant() is ".ps1" or ".cmd" or ".bat";

    public static BuildInfo ReadBuild(string file)
    {
        var lines = File.ReadAllLines(file);
        // "LarpCity v1.3.0 - Windows NVIDIA (UPDATE)", "LarpCity v1.3.0-amd - Windows AMD (FULL)". Test builds (-rc.N) are left alone.
        var version = Regex.Match(lines.FirstOrDefault() ?? "", @"\ALarpCity (v\d+\.\d+\.\d+)(?:-amd)? - Windows (NVIDIA|AMD)\b");
        var hash = lines.Select(line => Regex.Match(line, @"\Alarp\.exe SHA-256:\s*([a-fA-F0-9]{64})\s*\z")).FirstOrDefault(m => m.Success);
        if (!version.Success || !ReleaseFeed.IsStableTag(version.Groups[1].Value) || hash is null) throw new AppError("update_unknown_build");
        return new(version.Groups[1].Value, hash.Groups[1].Value.ToUpperInvariant(), version.Groups[2].Value.ToLowerInvariant());
    }

    static string? HashIfExists(string file) => File.Exists(file) ? Files.Hash(file) : null;

    static void RequireHash(string file, string? expected)
    {
        if (HashIfExists(file) != expected) throw new AppError("update_file_changed", file);
    }

    static void CopyVerified(string source, string target, string hash)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temporary = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            RequireHash(temporary, hash);
            File.Move(temporary, target, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
