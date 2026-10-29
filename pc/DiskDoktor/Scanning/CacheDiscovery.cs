namespace DiskDoktor.Scanning;

// Finds caches of programs the rule list does not know, on any machine: walks AppData (and the user's
// dot-folders) looking for folders whose name marks them as cache, temp, logs or crash reports, the
// conventions Chromium/Electron apps, game launchers and most desktop programs follow. Folders already
// covered by a rule, and everything below a match, are skipped so nothing is counted twice.
public static class CacheDiscovery
{
    public const string Category = "Diğer uygulama önbellekleri (otomatik bulundu)";
    const long MinSize = 50L << 20;
    const int MaxDepth = 6;

    enum Kind { Cache, Temp, Logs, Crash, StoreCache }

    static readonly Dictionary<string, Kind> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cache"] = Kind.Cache, ["Caches"] = Kind.Cache, ["Code Cache"] = Kind.Cache, ["GPUCache"] = Kind.Cache,
        ["ShaderCache"] = Kind.Cache, ["GrShaderCache"] = Kind.Cache, ["GraphiteDawnCache"] = Kind.Cache,
        ["DawnCache"] = Kind.Cache, ["DawnGraphiteCache"] = Kind.Cache, ["DawnWebGPUCache"] = Kind.Cache,
        ["CacheStorage"] = Kind.Cache, ["Cache_Data"] = Kind.Cache, ["webcache"] = Kind.Cache, ["httpcache"] = Kind.Cache,
        ["htmlcache"] = Kind.Cache, ["INetCache"] = Kind.Cache, ["Media Cache Files"] = Kind.Cache, ["blob_cache"] = Kind.Cache,
        ["Temp"] = Kind.Temp, ["tmp"] = Kind.Temp, ["TempState"] = Kind.Temp,
        ["Logs"] = Kind.Logs, ["Log"] = Kind.Logs,
        ["Crashpad"] = Kind.Crash, ["CrashDumps"] = Kind.Crash, ["CrashReports"] = Kind.Crash, ["Crash Reports"] = Kind.Crash,
        ["Dumps"] = Kind.Crash,
        ["LocalCache"] = Kind.StoreCache,
    };

    // Path segments that only describe a profile, not the program, and are left out of titles.
    static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "User Data", "Default", "Local", "Roaming", "LocalLow", "AppData", "Packages", "AC", "Service Worker", "Network",
    };

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "site-packages", "Lib", "Include", "Scripts",
    };

    public static List<CleanItem> Find(IReadOnlyCollection<string> covered, CancellationToken ct, Action<string> status)
    {
        var roots = new List<string>
        {
            FsUtil.LocalAppData,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(FsUtil.UserProfile, "AppData", "LocalLow"),
        };
        // Tool folders in the profile: ~/.cache, ~/.someTool/cache ...
        try
        {
            roots.AddRange(new DirectoryInfo(FsUtil.UserProfile).EnumerateDirectories(".*", FsUtil.Flat)
                .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName));
        }
        catch { }

        var hits = new List<(string path, string owner, Kind kind)>();
        foreach (var root in roots.Where(Directory.Exists))
            Walk(new DirectoryInfo(root), root, 0, covered, hits, ct, status);

        // One row per program, all of its cache folders together.
        var items = new List<CleanItem>();
        foreach (var g in hits.GroupBy(h => (h.owner, h.kind)))
        {
            ct.ThrowIfCancellationRequested();
            var paths = g.Select(h => h.path).ToList();
            int minAge = g.Key.kind == Kind.Temp ? 1 : 0;
            long size = paths.Sum(p => FsUtil.Size(p, minAge, ct));
            if (size < MinSize) continue;
            var (what, desc, safety) = g.Key.kind switch
            {
                Kind.Cache => ("önbelleği", "Programın önbelleği; gerektiğinde yeniden oluşturulur. Program açıksa kullanılan dosyalar atlanır.", Safety.Safe),
                Kind.Temp => ("geçici dosyaları", "Programın 1 günden eski geçici dosyaları.", Safety.Safe),
                Kind.Logs => ("kayıt dosyaları", "Programın kayıt (log) dosyaları. Sorun gidermede işe yarar, programın çalışması için gerekmez.", Safety.Safe),
                Kind.Crash => ("çökme raporları", "Gönderilmiş ya da bekleyen çökme raporları ve dökümleri.", Safety.Safe),
                _ => ("yerel önbelleği", "Microsoft Store uygulamasının yerel önbelleği. Bazı uygulamalar burada oturum bilgisi tutar; silerseniz yeniden giriş istenebilir.", Safety.Caution),
            };
            items.Add(new CleanItem
            {
                Category = Category,
                Title = $"{g.Key.owner} {what}",
                Description = desc,
                Safety = safety,
                Action = CleanAction.DeleteContents,
                MinAgeDays = minAge,
                Paths = paths,
                Size = size,
                Recommended = safety == Safety.Safe,
                Reason = safety == Safety.Safe ? "Otomatik bulundu: program yeniden oluşturur" : "",
            });
        }
        return items.OrderByDescending(i => i.Size).ToList();
    }

    static void Walk(DirectoryInfo dir, string root, int depth, IReadOnlyCollection<string> covered,
        List<(string, string, Kind)> hits, CancellationToken ct, Action<string> status)
    {
        if (depth > MaxDepth) return;
        ct.ThrowIfCancellationRequested();
        if (depth <= 1) status(dir.FullName);
        IEnumerable<DirectoryInfo> subs;
        try { subs = dir.EnumerateDirectories("*", FsUtil.Flat).ToList(); }
        catch { return; }

        foreach (var sub in subs)
        {
            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0 || SkipDirs.Contains(sub.Name)) continue;
            var full = sub.FullName;
            // Already handled by a rule (or reported as information): leave it to the rule.
            if (covered.Any(c => full.Equals(c, StringComparison.OrdinalIgnoreCase) || FsUtil.IsUnder(full, c))) continue;
            if (FsUtil.IsProtected(full)) continue;

            if (depth >= 1 && Names.TryGetValue(sub.Name, out var kind))
            {
                // Temp/Logs directly under AppData\Local are Windows' own and covered elsewhere.
                var owner = Owner(root, full);
                if (owner != null) hits.Add((full, owner, kind));
                continue;
            }
            Walk(sub, root, depth + 1, covered, hits, ct, status);
        }
    }

    /// <summary>"Slack", "Microsoft Teams", "Brave-Browser" … taken from the folders between the root and the match.</summary>
    static string Owner(string root, string match)
    {
        var rel = match[(root.TrimEnd('\\').Length + 1)..];
        var parts = rel.Split('\\').SkipLast(1).Where(p => !Noise.Contains(p) && !p.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)).ToList();
        if (parts.Count == 0)
        {
            // ~/.cache itself, or a folder directly inside a dot-folder root
            var name = Path.GetFileName(root.TrimEnd('\\'));
            return name.StartsWith('.') ? name : null;
        }
        // Store apps: Microsoft.WindowsTerminal_8wekyb3d8bbwe -> Microsoft.WindowsTerminal
        var first = parts[0];
        int us = first.LastIndexOf('_');
        if (us > 0 && first.Length - us == 14) first = first[..us];
        var owner = parts.Count > 1 && parts[1].Length > 0 && !parts[1].Equals(first, StringComparison.OrdinalIgnoreCase)
            ? $"{first} {parts[1]}" : first;
        return owner.Length > 60 ? owner[..60] : owner;
    }
}
