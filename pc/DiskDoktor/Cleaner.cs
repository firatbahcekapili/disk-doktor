using System.Runtime.InteropServices;

namespace DiskDoktor;

public static class Cleaner
{
    static readonly string LogPath = Path.Combine(FsUtil.LocalAppData, "DiskDoktor", "temizlik.log");

    public record Outcome(long Freed, int Failed, string Message);

    public static Outcome Clean(CleanItem item, CancellationToken ct)
    {
        Outcome result;
        try
        {
            if (item.Paths.Any(FsUtil.IsProtected) && item.Action is CleanAction.DeleteContents or CleanAction.DeletePath or CleanAction.RecycleBin)
                result = new(0, 1, "Korumalı klasör, atlandı");
            else if (item.KeepPath != null && !File.Exists(item.KeepPath))
                result = new(0, 1, "Asıl kopya artık yok, atlandı");
            else
                result = item.Action switch
                {
                    CleanAction.DeleteContents => Sum(item.Paths.Select(p => DeleteContents(p, item.MinAgeDays, ct))),
                    CleanAction.DeletePath => Sum(item.Paths.Select(p => DeletePath(p, ct))),
                    CleanAction.RecycleBin => Recycle(item.Paths),
                    CleanAction.EmptyRecycleBin => EmptyBin(),
                    CleanAction.Command => RunCommand(item),
                    _ => new(0, 0, "İşlem yok"),
                };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { result = new(0, 1, "Hata: " + ex.Message); }

        Log($"{item.Action}\t{item.Title}\t{Fmt.Size(result.Freed)}\t{result.Failed} hata\t{string.Join(" | ", item.Paths)}");
        return result;
    }

    static Outcome Sum(IEnumerable<Outcome> parts)
    {
        var list = parts.ToList();
        long freed = list.Sum(p => p.Freed);
        int failed = list.Sum(p => p.Failed);
        return new(freed, failed, failed == 0
            ? $"✓ {Fmt.Size(freed)} boşaldı"
            : $"✓ {Fmt.Size(freed)} boşaldı, {failed} dosya kullanımda/erişilemedi");
    }

    // Empties a cache folder but keeps the folder itself so the owning program finds it again.
    static Outcome DeleteContents(string dir, int minAgeDays, CancellationToken ct)
    {
        if (File.Exists(dir)) return DeleteFile(new FileInfo(dir));
        if (!Directory.Exists(dir)) return new(0, 0, "");
        var root = new DirectoryInfo(dir);
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return new(0, 1, "Bağlantı klasörü atlandı");

        var cutoff = DateTime.UtcNow.AddDays(-minAgeDays);
        long freed = 0;
        int failed = 0, n = 0;
        foreach (var f in root.EnumerateFiles("*", FsUtil.Recursive))
        {
            if ((++n & 255) == 0) ct.ThrowIfCancellationRequested();
            if (minAgeDays > 0 && f.LastWriteTimeUtc > cutoff) continue;
            var r = DeleteFile(f);
            freed += r.Freed;
            failed += r.Failed;
        }
        RemoveEmptyDirs(root, keepRoot: true);
        return new(freed, failed, "");
    }

    static Outcome DeletePath(string path, CancellationToken ct)
    {
        if (File.Exists(path)) return DeleteFile(new FileInfo(path));
        var r = DeleteContents(path, 0, ct);
        if (Directory.Exists(path)) RemoveEmptyDirs(new DirectoryInfo(path), keepRoot: false);
        return r;
    }

    static Outcome DeleteFile(FileInfo f)
    {
        try
        {
            long len = f.Length;
            if (f.IsReadOnly) f.IsReadOnly = false;
            f.Delete();
            return new(len, 0, "");
        }
        catch { return new(0, 1, ""); }
    }

    static void RemoveEmptyDirs(DirectoryInfo root, bool keepRoot)
    {
        try
        {
            // Deepest first; Delete(false) only succeeds on empty folders, and removes a junction without following it.
            var dirs = root.EnumerateDirectories("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            }).Select(d => d.FullName).OrderByDescending(p => p.Length).ToList();
            foreach (var d in dirs)
                try { Directory.Delete(d, false); } catch { }
            if (!keepRoot) Directory.Delete(root.FullName, false);
        }
        catch { }
    }

    static Outcome Recycle(List<string> paths)
    {
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        if (existing.Count == 0) return new(0, 0, "Zaten yok");
        long before = existing.Sum(p => FsUtil.Size(p));
        var op = new Native.SHFILEOPSTRUCT
        {
            wFunc = Native.FO_DELETE,
            pFrom = string.Join("\0", existing) + "\0\0",
            // Windows asks before deleting permanently when something does not fit in the Recycle Bin.
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_WANTNUKEWARNING),
        };
        int rc = Native.SHFileOperation(ref op);
        long left = existing.Where(p => File.Exists(p) || Directory.Exists(p)).Sum(p => FsUtil.Size(p));
        long moved = before - left;
        if (rc != 0 || op.fAnyOperationsAborted)
            return new(moved, 1, moved > 0 ? $"Kısmen çöpe taşındı ({Fmt.Size(moved)})" : $"Taşınamadı (kod {rc})");
        return new(moved, 0, $"✓ Çöp kutusuna taşındı ({Fmt.Size(moved)})");
    }

    static Outcome EmptyBin()
    {
        long size = Native.RecycleBinSize();
        int rc = Native.SHEmptyRecycleBin(IntPtr.Zero, null,
            Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND);
        long left = Native.RecycleBinSize();
        return rc == 0 || left < size
            ? new(size - left, 0, $"✓ {Fmt.Size(size - left)} boşaldı")
            : new(0, 1, $"Boşaltılamadı (kod {rc})");
    }

    static Outcome RunCommand(CleanItem item)
    {
        try
        {
            Sys.Launch(item.CommandFile, item.CommandArgs, item.NeedsAdmin);
            return new(0, 0, "✓ Başlatıldı");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(0, 1, "Yönetici izni verilmedi");
        }
    }

    static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{line}{Environment.NewLine}");
        }
        catch { }
    }
}
