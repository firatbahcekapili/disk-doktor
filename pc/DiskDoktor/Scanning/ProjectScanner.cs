namespace DiskDoktor.Scanning;

// Finds build output and dependency folders inside source projects. A folder only counts when
// its parent holds the matching project file, so an unrelated "build" or "bin" folder is never listed.
public static class ProjectScanner
{
    public const string Category = "Proje çıktıları";
    const long MinSize = 5L << 20;

    record Kind(string Description, Safety Safety);

    static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".idea", "AppData", "Application Data", "OneDrive", "node_modules"
    };

    static readonly HashSet<string> SkipTopLevel = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "$WinREAgent",
        "System Volume Information", "Recovery", "PerfLogs", "Users", "Documents and Settings", "Config.Msi",
        "OneDriveTemp", "Intel", "AMD", "NVIDIA", "XboxGames", "SteamLibrary", "Epic Games", "MSOCache", "ESD"
    };

    public static List<string> DefaultRoots()
    {
        var roots = new List<string> { FsUtil.UserProfile };
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            try
            {
                foreach (var dir in new DirectoryInfo(drive.RootDirectory.FullName).EnumerateDirectories("*", FsUtil.Flat))
                    if (!SkipTopLevel.Contains(dir.Name) && (dir.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0)
                        roots.Add(dir.FullName);
            }
            catch { }
        }
        return roots;
    }

    public static List<CleanItem> Scan(IEnumerable<string> roots, CancellationToken ct, Action<string> status)
    {
        var found = new List<(string path, string project, Kind kind, DateTime modified)>();
        foreach (var root in roots)
            Walk(new DirectoryInfo(root), 0, root.Equals(FsUtil.UserProfile, StringComparison.OrdinalIgnoreCase), found, ct, status);

        var items = new List<CleanItem>();
        var lockObj = new object();
        Parallel.ForEach(found, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, f =>
        {
            long size = FsUtil.Size(f.path, 0, ct);
            if (size < MinSize) return;
            var item = new CleanItem
            {
                Category = Category,
                Title = $"{f.project}  ›  {Path.GetFileName(f.path)}",
                Description = f.kind.Description,
                Safety = f.kind.Safety,
                Action = CleanAction.DeletePath,
                Paths = { f.path },
                Size = size,
                Modified = f.modified,
            };
            lock (lockObj) items.Add(item);
        });
        return items.OrderByDescending(i => i.Size).ToList();
    }

    static void Walk(DirectoryInfo dir, int depth, bool isProfileRoot, List<(string, string, Kind, DateTime)> found,
        CancellationToken ct, Action<string> status)
    {
        if (depth > 14) return;
        ct.ThrowIfCancellationRequested();
        if (depth <= 3) status(dir.FullName);

        List<FileSystemInfo> entries;
        try { entries = dir.EnumerateFileSystemInfos("*", FsUtil.Flat).ToList(); }
        catch { return; }

        var files = new HashSet<string>(entries.OfType<FileInfo>().Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        bool Has(params string[] names) => names.Any(files.Contains);
        bool HasExt(params string[] exts) => files.Any(f => exts.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)));

        foreach (var sub in entries.OfType<DirectoryInfo>())
        {
            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var name = sub.Name;
            var kind = Classify(name.ToLowerInvariant(), Has, HasExt);
            if (kind != null)
            {
                found.Add((sub.FullName, dir.Name, kind, dir.LastWriteTime));
                continue;
            }
            if (SkipNames.Contains(name)) continue;
            if (isProfileRoot && name.StartsWith('.')) continue; // ~/.gradle, ~/.nuget ... are caches, covered by rules
            Walk(sub, depth + 1, false, found, ct, status);
        }
    }

    static Kind Classify(string name, Func<string[], bool> has, Func<string[], bool> hasExt)
    {
        bool Has(params string[] n) => has(n);
        bool Ext(params string[] e) => hasExt(e);
        bool Gradle() => Has("build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts");

        switch (name)
        {
            case "node_modules" when Has("package.json"):
                return new("npm paketleri. 'npm install' ile geri gelir.", Safety.Safe);
            case ".next" or ".nuxt" or ".angular" or ".svelte-kit" or ".parcel-cache" or ".turbo" or ".expo" when Has("package.json"):
                return new("Web derleme önbelleği. Sonraki derlemede yeniden oluşur.", Safety.Safe);
            case "dist" or "out" when Has("package.json"):
                return new("Derleme çıktısı. 'npm run build' ile yeniden oluşur; yayın için kullandıysanız kontrol edin.", Safety.Caution);
            case "bin" or "obj" when Ext(".csproj", ".fsproj", ".vbproj"):
                return new(".NET derleme çıktısı. Sonraki derlemede yeniden oluşur.", Safety.Safe);
            case ".vs" when Ext(".sln", ".slnx"):
                return new("Visual Studio önbelleği (IntelliSense, pencere düzeni).", Safety.Caution);
            case "build" when Gradle():
                return new("Gradle/Android derleme çıktısı. Sonraki derlemede yeniden oluşur.", Safety.Safe);
            case ".gradle" or ".cxx" or ".kotlin" when Gradle() || Has("gradlew"):
                return new("Proje içi Gradle önbelleği. Sonraki derlemede yeniden oluşur.", Safety.Safe);
            case "target" when Has("pom.xml", "Cargo.toml"):
                return new("Maven/Cargo derleme çıktısı. Sonraki derlemede yeniden oluşur.", Safety.Safe);
            case "__pycache__" or ".pytest_cache" or ".mypy_cache" or ".ruff_cache":
                return new("Python önbelleği. Otomatik yeniden oluşur.", Safety.Safe);
            case "venv" or ".venv" or "env" when Has("requirements.txt", "pyproject.toml", "setup.py", "Pipfile"):
                return new("Python sanal ortamı. Silerseniz paketleri yeniden kurmanız gerekir.", Safety.Caution);
            case "vendor" when Has("composer.json"):
                return new("Composer paketleri. 'composer install' ile geri gelir.", Safety.Caution);
            default:
                return null;
        }
    }
}
