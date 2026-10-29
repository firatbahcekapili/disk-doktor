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

        return apps.OrderByDescending(a => a.Size).ToList();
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
                    LastUsed = played > 0 ? Fmt.Date(DateTimeOffset.FromUnixTimeSeconds(played).LocalDateTime) : "",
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
