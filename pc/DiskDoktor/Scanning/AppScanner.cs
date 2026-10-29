using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DiskDoktor.Scanning;

// Installed programs from the Uninstall registry keys plus Steam and Epic libraries,
// which often do not register a size (or register none at all).
public static class AppScanner
{
    // treeSize returns the hard-link-aware size of a folder from the drive scan, or null when the
    // folder was not part of it.
    public static List<AppEntry> Scan(Func<string, long?> treeSize, CancellationToken ct)
    {
        var apps = new List<AppEntry>();
        apps.AddRange(Steam());
        apps.AddRange(Epic());
        var registry = Registry_();
        var known = new HashSet<string>(apps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        apps.AddRange(registry.Where(a => !known.Contains(a.Name)));

        // Measure the install folder when it belongs to this entry alone; registry sizes are often stale.
        // A folder shared by several entries, or one that holds other apps (a launcher's game library), keeps the registry size.
        var locations = apps.Where(a => a.HasLocation).Select(a => a.Location.TrimEnd('\\')).ToList();
        bool Exclusive(string loc) =>
            locations.Count(l => l.Equals(loc, StringComparison.OrdinalIgnoreCase)) == 1 &&
            !locations.Any(l => FsUtil.IsUnder(l, loc));

        Parallel.ForEach(apps.Where(a => a.Source == "Windows" && a.HasLocation),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            a =>
            {
                var loc = a.Location.TrimEnd('\\');
                if (loc.Length <= 3 || FsUtil.IsProtected(loc) || !Exclusive(loc)) return;
                long measured = treeSize(loc) ?? FsUtil.Size(loc, 0, ct);
                if (measured > 0) a.Size = measured;
            });

        ApplyLaunchRecord(apps);
        return apps.OrderByDescending(a => a.Size).ToList();
    }

    // ---- last use: Windows' UserAssist launch record ----

    // Known-folder GUIDs Windows writes in place of the folder path.
    static readonly Dictionary<string, Environment.SpecialFolder> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.SpecialFolder.ProgramFiles,
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.SpecialFolder.ProgramFilesX86,
        ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.SpecialFolder.Windows,
        ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.SpecialFolder.System,
        ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.SpecialFolder.SystemX86,
        ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = Environment.SpecialFolder.LocalApplicationData,
        ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = Environment.SpecialFolder.ApplicationData,
        ["{5E6C858F-0E22-4760-9AFE-EA3317B67173}"] = Environment.SpecialFolder.UserProfile,
        ["{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}"] = Environment.SpecialFolder.DesktopDirectory,
        ["{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}"] = Environment.SpecialFolder.Programs,
        ["{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}"] = Environment.SpecialFolder.CommonPrograms,
    };

    // Taskbar pins are recorded under this GUID.
    const string UserPinnedGuid = "{9E3995AB-1F9C-4F13-B827-48B24B6C7174}";
    static readonly string UserPinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned");

    /// <summary>Target of a .lnk shortcut, through the Windows Script Host shell object.</summary>
    static string ShortcutTarget(dynamic shell, string lnk)
    {
        try { return File.Exists(lnk) ? (string)shell.CreateShortcut(lnk).TargetPath : null; }
        catch { return null; }
    }

    /// <summary>Executable path → last time the user started it (from Explorer, Start or the taskbar).</summary>
    static Dictionary<string, DateTime> LaunchRecord()
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var ua = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
            if (ua == null) return map;
            foreach (var guid in ua.GetSubKeyNames())
            {
                using var count = ua.OpenSubKey(guid + @"\Count");
                if (count == null) continue;
                foreach (var valueName in count.GetValueNames())
                {
                    if (count.GetValue(valueName) is not byte[] data || data.Length < 68) continue;
                    long ft = BitConverter.ToInt64(data, 60);
                    if (ft <= 0) continue;
                    var path = Rot13(valueName);
                    if (path.StartsWith(UserPinnedGuid, StringComparison.OrdinalIgnoreCase))
                        path = UserPinned + path[UserPinnedGuid.Length..];
                    foreach (var (g, folder) in KnownFolders)
                        if (path.StartsWith(g, StringComparison.OrdinalIgnoreCase))
                        {
                            path = Environment.GetFolderPath(folder) + path[g.Length..];
                            break;
                        }
                    if (!path.Contains(":\\")) continue;
                    DateTime when;
                    try { when = DateTime.FromFileTime(ft); } catch { continue; }
                    if (!map.TryGetValue(path, out var prev) || when > prev) map[path] = when;
                }
            }
        }
        catch { }
        return map;
    }

    static string Rot13(string s) => new(s.Select(c => c switch
    {
        >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
        >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
        _ => c
    }).ToArray());

    /// <summary>Exe name → last run, from Windows' Prefetch folder (readable only with administrator rights).</summary>
    static Dictionary<string, DateTime> Prefetch()
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var f in new DirectoryInfo(Path.Combine(FsUtil.WinDir, "Prefetch")).EnumerateFiles("*.pf"))
            {
                int dash = f.Name.LastIndexOf('-');
                if (dash <= 0) continue;
                var exe = f.Name[..dash];
                if (!map.TryGetValue(exe, out var t) || f.LastWriteTime > t) map[exe] = f.LastWriteTime;
            }
        }
        catch { /* not elevated */ }
        return map;
    }

    /// <summary>Executable path (without drive) → last run, from the Background Activity Moderator (administrator only, ~a week).</summary>
    static Dictionary<string, DateTime> Bam()
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            foreach (var root in new[] { "bam", "bam\\State" })
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{root}\UserSettings\{sid}");
                if (k == null) continue;
                foreach (var name in k.GetValueNames())
                {
                    if (!name.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) || k.GetValue(name) is not byte[] d || d.Length < 8) continue;
                    int cut = name.IndexOf('\\', @"\Device\".Length);
                    if (cut < 0) continue;
                    map[name[cut..]] = DateTime.FromFileTime(BitConverter.ToInt64(d, 0));
                }
            }
        }
        catch { }
        return map;
    }

    static void ApplyLaunchRecord(List<AppEntry> apps)
    {
        ApplyStrongSources(apps);
        ApplyDataFolderActivity(apps);
        var record = LaunchRecord();
        if (record.Count == 0) return;

        // Most launches are recorded as Start menu or taskbar shortcuts: follow them to the program.
        var launches = new List<(string exe, string key, DateTime when)>();
        dynamic shell = null;
        try { shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); } catch { }
        foreach (var (path, when) in record)
        {
            var exe = path;
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                exe = shell != null ? ShortcutTarget(shell, path) ?? "" : "";
            // Shortcut names ("Discord.lnk") name the program even when the target cannot be read.
            var key = UserFileScanner.ProgramKey(Path.GetFileName(path));
            launches.Add((exe, key, when));
        }

        foreach (var a in apps.Where(a => a.Source == "Windows"))
        {
            var dirs = new[] { a.Location, a.ExeDir }.Where(d => !string.IsNullOrWhiteSpace(d) && d.TrimEnd('\\').Length > 3)
                .Select(d => d.TrimEnd('\\')).Where(d => !FsUtil.IsProtected(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var appKey = UserFileScanner.ProgramKey(a.Name);
            DateTime? last = null;
            foreach (var (exe, key, when) in launches)
            {
                bool byFolder = exe.Length > 0 && dirs.Any(d => FsUtil.IsUnder(exe, d));
                bool byName = appKey.Length >= 4 && key.Length >= 4 && UserFileScanner.SameProgram(key, appKey);
                if ((byFolder || byName) && (last == null || when > last)) last = when;
            }
            if (last != null && (a.LastUsedDate == null || a.LastUsedEstimated || last > a.LastUsedDate))
            {
                a.LastUsedDate = last;
                a.LastUsedEstimated = false;
            }
        }
    }

    static List<string> AppDirs(AppEntry a) =>
        new[] { a.Location, a.ExeDir }.Where(d => !string.IsNullOrWhiteSpace(d) && d.TrimEnd('\\').Length > 3)
            .Select(d => d.TrimEnd('\\')).Where(d => Directory.Exists(d) && !FsUtil.IsProtected(d))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Prefetch and BAM: exact last-run times, available when Disk Doktor runs as administrator.</summary>
    static void ApplyStrongSources(List<AppEntry> apps)
    {
        var prefetch = Prefetch();
        var bam = Bam();
        if (prefetch.Count == 0 && bam.Count == 0) return;
        foreach (var a in apps.Where(a => a.Source == "Windows"))
        {
            DateTime? last = null;
            foreach (var dir in AppDirs(a))
            {
                IEnumerable<string> exes;
                try { exes = Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).Take(200).ToList(); }
                catch { continue; }
                foreach (var exe in exes)
                {
                    var name = Path.GetFileName(exe);
                    if (name.Contains("unins", StringComparison.OrdinalIgnoreCase) || name.Contains("update", StringComparison.OrdinalIgnoreCase)) continue;
                    if (prefetch.TryGetValue(name, out var t) && (last == null || t > last)) last = t;
                    var noDrive = exe.Length > 2 && exe[1] == ':' ? exe[2..] : exe;
                    if (bam.TryGetValue(noDrive, out var b) && (last == null || b > last)) last = b;
                }
            }
            if (last != null) a.LastUsedDate = last;
        }
    }

    /// <summary>
    /// Fallback that works on any machine: programs write settings, logs and caches to their AppData
    /// folder while running, so the newest change there approximates the last use.
    /// </summary>
    static void ApplyDataFolderActivity(List<AppEntry> apps)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FsUtil.LocalAppData,
            Path.Combine(FsUtil.UserProfile, "AppData", "LocalLow"),
        };
        var folders = new List<(string key, DirectoryInfo dir)>();
        foreach (var root in roots.Where(Directory.Exists))
            try
            {
                foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", FsUtil.Flat))
                {
                    folders.Add((UserFileScanner.ProgramKey(d.Name), d));
                    // Vendor\Product layouts ("JetBrains\PyCharm…", "Adobe\Photoshop…")
                    try { foreach (var s in d.EnumerateDirectories("*", FsUtil.Flat)) folders.Add((UserFileScanner.ProgramKey(d.Name + " " + s.Name), s)); }
                    catch { }
                }
            }
            catch { }

        foreach (var a in apps.Where(a => a.Source == "Windows" && a.LastUsedDate == null))
        {
            var key = UserFileScanner.ProgramKey(a.Name);
            if (key.Length < 4) continue;
            DateTime? last = null;
            foreach (var (fk, dir) in folders)
            {
                if (fk.Length < 4 || !UserFileScanner.SameProgram(fk, key)) continue;
                DateTime newest = dir.LastWriteTime;
                try
                {
                    foreach (var e in dir.EnumerateFileSystemInfos("*", FsUtil.Flat))
                        if (e.LastWriteTime > newest) newest = e.LastWriteTime;
                }
                catch { }
                if (last == null || newest > last) last = newest;
            }
            if (last != null && last <= DateTime.Now)
            {
                a.LastUsedDate = last;
                a.LastUsedEstimated = true;
            }
        }
    }

    static string ExeDirFromIcon(string icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return "";
        var p = icon.Trim().Trim('"');
        int comma = p.LastIndexOf(',');
        if (comma > 2) p = p[..comma];
        p = p.Trim().Trim('"');
        if (!p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "";
        var dir = Path.GetDirectoryName(p);
        // The uninstaller's or Windows' own folder says nothing about the program.
        return dir == null || dir.StartsWith(FsUtil.WinDir, StringComparison.OrdinalIgnoreCase) ||
               dir.Contains("Installer", StringComparison.OrdinalIgnoreCase) ? "" : dir;
    }

    static List<AppEntry> Registry_()
    {
        var list = new List<AppEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new (RegistryKey hive, string path)[]
        {
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (hive, path) in roots)
        {
            using var root = hive.OpenSubKey(path);
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(sub);
                    if (k == null) continue;
                    var name = (k.GetValue("DisplayName") as string)?.Trim();
                    if (string.IsNullOrEmpty(name)) continue;
                    if (Int(k.GetValue("SystemComponent")) == 1 || k.GetValue("ParentKeyName") != null) continue;
                    var uninstall = (k.GetValue("UninstallString") as string) ?? "";
                    if (uninstall.Length == 0) continue;
                    var version = k.GetValue("DisplayVersion") as string ?? "";
                    if (!seen.Add(name + "|" + version)) continue;

                    list.Add(new AppEntry
                    {
                        Name = name,
                        Publisher = k.GetValue("Publisher") as string ?? "",
                        Source = "Windows",
                        Size = Int(k.GetValue("EstimatedSize")) * 1024L,
                        InstallDate = Date(k.GetValue("InstallDate") as string),
                        Location = (k.GetValue("InstallLocation") as string ?? "").Trim('"', ' '),
                        ExeDir = ExeDirFromIcon(k.GetValue("DisplayIcon") as string),
                        Uninstall = uninstall,
                    });
                }
                catch { }
            }
        }
        return list;
    }

    public static string SteamPath()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string p && Directory.Exists(p)) return p.Replace('/', '\\');
        }
        catch { }
        var def = @"C:\Program Files (x86)\Steam";
        return Directory.Exists(def) ? def : null;
    }

    static IEnumerable<AppEntry> Steam()
    {
        var steam = SteamPath();
        if (steam == null) yield break;
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));

        foreach (var lib in libraries)
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(acf); } catch { continue; }
                string V(string key) => Regex.Match(text, $"\"{key}\"\\s+\"([^\"]*)\"").Groups[1].Value;
                var appId = V("appid");
                if (appId == "228980") continue; // Steamworks Common Redistributables
                long.TryParse(V("SizeOnDisk"), out var size);
                long.TryParse(V("LastPlayed"), out var played);
                yield return new AppEntry
                {
                    Name = V("name"),
                    Publisher = "Steam",
                    Source = "Steam",
                    Size = size,
                    LastUsedDate = played > 0 ? DateTimeOffset.FromUnixTimeSeconds(played).LocalDateTime : null,
                    Location = Path.Combine(apps, "common", V("installdir")),
                    Uninstall = "steam://uninstall/" + appId,
                };
            }
        }
    }

    static IEnumerable<AppEntry> Epic()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) yield break;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Directory.EnumerateFiles(dir, "*.item"))
        {
            AppEntry entry = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(item));
                var r = doc.RootElement;
                string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
                long size = r.TryGetProperty("InstallSize", out var s) && s.TryGetInt64(out var l) ? l : 0;
                entry = new AppEntry
                {
                    Name = S("DisplayName"),
                    Publisher = "Epic Games",
                    Source = "Epic",
                    Size = size,
                    Location = S("InstallLocation").Replace('/', '\\'),
                    // Epic has no uninstall URI; open the library so the game can be removed there.
                    Uninstall = "com.epicgames.launcher://store/library",
                };
            }
            catch { }
            // Manifests outlive moved or deleted games; only report what is on disk, once per folder.
            if (entry != null && entry.Name.Length > 0 && entry.HasLocation && seen.Add(entry.Location.TrimEnd('\\')))
                yield return entry;
        }
    }

    public static void Uninstall(AppEntry app)
    {
        var cmd = app.Uninstall.Trim();
        if (cmd.Contains("://"))
        {
            Sys.Launch(cmd);
            return;
        }
        var (file, args) = Sys.SplitCommand(cmd);
        Sys.Launch(file, args);
    }

    static long Int(object v)
    {
        try { return v == null ? 0 : Convert.ToInt64(v); } catch { return 0; }
    }

    static string Date(string raw)
    {
        if (raw != null && raw.Length == 8 && DateTime.TryParseExact(raw, "yyyyMMdd", null,
                System.Globalization.DateTimeStyles.None, out var d))
            return Fmt.Date(d);
        return raw ?? "";
    }
}
