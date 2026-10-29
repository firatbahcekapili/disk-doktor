using System.Security.Cryptography;

namespace DiskDoktor.Scanning;

// Personal files: old downloads, exact duplicates and very large files. All of these go to the
// Recycle Bin when cleaned, and none is pre-selected.
public static class UserFileScanner
{
    public const string Downloads = "İndirilenler";
    public const string Duplicates = "Kopya dosyalar";
    public const string BigFiles = "Büyük dosyalar";

    static readonly string[] Installers = { ".exe", ".msi", ".msix", ".appx", ".apk", ".xapk" };
    static readonly string[] Archives = { ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".xz", ".bz2" };
    static readonly string[] Images = { ".iso", ".img", ".vhd", ".vhdx", ".vmdk", ".dmg" };

    static string TypeOf(string path, bool isDir)
    {
        if (isDir) return "Klasör";
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (Installers.Contains(ext)) return "Kurulum dosyası";
        if (Archives.Contains(ext)) return "Arşiv";
        if (Images.Contains(ext)) return "Disk görüntüsü";
        if (ext is ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm") return "Video";
        return "Dosya";
    }

    public static List<CleanItem> ScanDownloads(CancellationToken ct)
    {
        var items = new List<CleanItem>();
        var dir = KnownFolders.Downloads;
        if (!Directory.Exists(dir)) return items;
        foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", FsUtil.Flat))
        {
            ct.ThrowIfCancellationRequested();
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            bool isDir = e is DirectoryInfo;
            long size = isDir ? FsUtil.Size(e.FullName, 0, ct) : ((FileInfo)e).Length;
            if (size < 5L << 20) continue;
            var type = TypeOf(e.FullName, isDir);
            int age = (int)(DateTime.Now - e.LastWriteTime).TotalDays;
            items.Add(new CleanItem
            {
                Category = Downloads,
                Title = e.Name,
                Description = $"{type} • {age} gün önce",
                Safety = Safety.Caution,
                Action = CleanAction.RecycleBin,
                Paths = { e.FullName },
                Size = size,
                Modified = e.LastWriteTime,
            });
        }
        return items.OrderByDescending(i => i.Size).ToList();
    }

    // Personal area: outside Windows, program folders, AppData and game libraries.
    public static bool IsUserArea(string path)
    {
        var lower = path.ToLowerInvariant();
        if (lower.Contains(@"\appdata\") || lower.Contains(@"\steamapps\") || lower.Contains(@"\$recycle.bin\") ||
            lower.Contains(@"\system volume information\")) return false;
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData
                 })
            if (FsUtil.IsUnder(path, Environment.GetFolderPath(f))) return false;
        var name = Path.GetFileName(path).ToLowerInvariant();
        if (name is "pagefile.sys" or "hiberfil.sys" or "swapfile.sys") return false;
        // Inside the profile, dot-folders hold tool data (.android, .ollama, .gradle ...).
        if (FsUtil.IsUnder(path, FsUtil.UserProfile))
        {
            var rel = path[(FsUtil.UserProfile.Length + 1)..];
            if (rel.StartsWith('.')) return false;
        }
        return true;
    }

    public static List<CleanItem> BigFileItems(IEnumerable<FileEntry> files)
    {
        return files.OrderByDescending(f => f.Size).Take(300).Select(f =>
        {
            bool user = IsUserArea(f.Path);
            return new CleanItem
            {
                Category = BigFiles,
                Title = Path.GetFileName(f.Path),
                Description = user
                    ? TypeOf(f.Path, false) + " • kişisel alan"
                    : "Program, oyun veya sistem dosyası. Gerekirse sahibi olan uygulamayı kaldırın.",
                Safety = user ? Safety.Caution : Safety.Info,
                Action = user ? CleanAction.RecycleBin : CleanAction.None,
                Paths = { f.Path },
                Size = f.Size,
                Modified = f.Modified,
            };
        }).ToList();
    }

    // Only personal file types count as duplicates; libraries and build files are often copied on
    // purpose between projects, and removing one copy breaks that project.
    static readonly HashSet<string> PersonalTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".ts", ".3gp",
        ".jpg", ".jpeg", ".png", ".heic", ".gif", ".bmp", ".tif", ".tiff", ".raw", ".cr2", ".nef", ".dng", ".psd",
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".epub",
        ".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".img",
        ".exe", ".msi", ".apk", ".xapk",
    };

    static readonly string[] BuildSegments =
    {
        @"\node_modules\", @"\bin\", @"\obj\", @"\build\", @"\dist\", @"\.gradle\", @"\intermediates\",
        @"\vendor\", @"\packages\", @"\.metadata\", @"\target\", @"\.venv\", @"\venv\", @"\site-packages\"
    };

    static readonly Dictionary<string, bool> RepoCache = new(StringComparer.OrdinalIgnoreCase);

    static bool InsideRepository(string file)
    {
        var dir = Path.GetDirectoryName(file);
        var visited = new List<string>();
        bool result = false;
        while (!string.IsNullOrEmpty(dir))
        {
            if (RepoCache.TryGetValue(dir, out var known)) { result = known; break; }
            visited.Add(dir);
            if (Directory.Exists(Path.Combine(dir, ".git"))) { result = true; break; }
            dir = Path.GetDirectoryName(dir);
        }
        foreach (var v in visited) RepoCache[v] = result;
        return result;
    }

    static bool IsDuplicateCandidate(string path) =>
        PersonalTypes.Contains(Path.GetExtension(path)) &&
        IsUserArea(path) &&
        !BuildSegments.Any(s => path.Contains(s, StringComparison.OrdinalIgnoreCase)) &&
        !InsideRepository(path);

    public static List<CleanItem> FindDuplicates(IEnumerable<FileEntry> candidates, CancellationToken ct, Action<string> status)
    {
        var items = new List<CleanItem>();
        RepoCache.Clear();
        var groups = candidates.Where(c => IsDuplicateCandidate(c.Path))
            .GroupBy(c => c.Size).Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Key).ToList();

        foreach (var g in groups)
        {
            ct.ThrowIfCancellationRequested();
            var byHash = new Dictionary<string, List<FileEntry>>();
            foreach (var f in g)
            {
                status(Path.GetFileName(f.Path));
                var h = Hash(f.Path, ct);
                if (h == null) continue;
                if (!byHash.TryGetValue(h, out var list)) byHash[h] = list = new();
                list.Add(f);
            }
            foreach (var same in byHash.Values.Where(l => l.Count > 1))
            {
                var keep = same.OrderBy(Rank).ThenBy(f => f.Modified).ThenBy(f => f.Path.Length).First();
                foreach (var dup in same.Where(f => f != keep))
                    items.Add(new CleanItem
                    {
                        Category = Duplicates,
                        Title = Path.GetFileName(dup.Path),
                        Description = "Birebir aynısı burada duruyor: " + keep.Path,
                        Safety = Safety.Safe,
                        Action = CleanAction.RecycleBin,
                        Paths = { dup.Path },
                        KeepPath = keep.Path,
                        Size = dup.Size,
                        Modified = dup.Modified,
                    });
            }
        }
        return items;
    }

    // Lower rank = better place to keep the original.
    static int Rank(FileEntry f)
    {
        var p = f.Path;
        foreach (var keepIn in new[]
                 {
                     Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyPictures,
                     Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyDocuments
                 })
            if (FsUtil.IsUnder(p, Environment.GetFolderPath(keepIn))) return 0;
        if (FsUtil.IsUnder(p, KnownFolders.Downloads)) return 3;
        if (FsUtil.IsUnder(p, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))) return 2;
        return 1;
    }

    static string Hash(string path, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            int read;
            while ((read = stream.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, read);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}
