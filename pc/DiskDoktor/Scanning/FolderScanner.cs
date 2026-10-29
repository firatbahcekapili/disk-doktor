using System.Collections.Concurrent;

namespace DiskDoktor.Scanning;

// Walks a drive once and produces the folder tree, the list of very large files and the
// candidates for duplicate detection.
public class FolderScanner
{
    public long KeepNodeMin { get; init; } = 50L << 20;
    public int KeepDepth { get; init; } = 8;
    public long BigFileMin { get; init; } = 500L << 20;
    public long DuplicateMin { get; init; } = 20L << 20;

    // Files at least this big are checked for extra hard links so shared data
    // (mod managers, WinSxS-style installs) is counted once.
    const long LinkCheckMin = 16L << 20;

    public readonly ConcurrentBag<FileEntry> BigFiles = new();
    public readonly ConcurrentBag<FileEntry> DuplicateCandidates = new();
    readonly ConcurrentDictionary<(uint, ulong), byte> _links = new();

    public long FilesSeen;
    public long BytesSeen;
    public volatile string Current = "";

    readonly CancellationToken _ct;

    public FolderScanner(CancellationToken ct) => _ct = ct;

    public DirNode Scan(string root)
    {
        var node = ScanDir(new DirectoryInfo(root), 0);
        node.Name = root;
        node.Percent = 100;
        node.IsExpanded = true;
        SetPercent(node);
        return node;
    }

    DirNode ScanDir(DirectoryInfo dir, int depth)
    {
        _ct.ThrowIfCancellationRequested();
        Current = dir.FullName;
        var node = new DirNode { Name = dir.Name, FullPath = dir.FullName };
        var subdirs = new List<DirectoryInfo>();
        long fileBytes = 0, files = 0;

        try
        {
            foreach (var e in dir.EnumerateFileSystemInfos("*", FsUtil.Flat))
            {
                if (e is DirectoryInfo d)
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) == 0) subdirs.Add(d);
                    continue;
                }
                var f = (FileInfo)e;
                if ((f.Attributes & FsUtil.NotOnDisk) != 0) continue;
                long len = f.Length;
                if (len >= LinkCheckMin && IsExtraHardLink(f.FullName)) continue;
                fileBytes += len;
                files++;
                if (len >= DuplicateMin)
                {
                    var entry = new FileEntry { Path = f.FullName, Size = len, Modified = f.LastWriteTime };
                    DuplicateCandidates.Add(entry);
                    if (len >= BigFileMin) BigFiles.Add(entry);
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* access denied or vanished while scanning */ }

        Interlocked.Add(ref FilesSeen, files);
        Interlocked.Add(ref BytesSeen, fileBytes);

        var children = new DirNode[subdirs.Count];
        if (depth <= 1 && subdirs.Count > 1)
            Parallel.For(0, subdirs.Count, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = _ct },
                i => children[i] = ScanDir(subdirs[i], depth + 1));
        else
            for (int i = 0; i < subdirs.Count; i++) children[i] = ScanDir(subdirs[i], depth + 1);

        long total = fileBytes;
        foreach (var c in children) total += c.Size;
        node.Size = total;
        node.Files = files;

        if (depth < KeepDepth)
        {
            foreach (var c in children)
                if (c.Size >= KeepNodeMin) node.Children.Add(c);
            if (fileBytes >= KeepNodeMin && node.Children.Count > 0)
                node.Children.Add(new DirNode
                {
                    Name = "(bu klasördeki dosyalar)", FullPath = dir.FullName,
                    Size = fileBytes, Files = files, IsFilesBucket = true
                });
            node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        }
        return node;
    }

    bool IsExtraHardLink(string path)
    {
        var p = path.Length >= 260 ? @"\\?\" + path : path;
        // No access rights requested: enough for GetFileInformationByHandle, works on most locked files.
        using var h = Native.CreateFile(p, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (h.IsInvalid) return false;
        if (!Native.GetFileInformationByHandle(h, out var info) || info.NumberOfLinks <= 1) return false;
        var key = (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        return !_links.TryAdd(key, 0);
    }

    static void SetPercent(DirNode node)
    {
        foreach (var c in node.Children)
        {
            c.Percent = node.Size == 0 ? 0 : c.Size * 100.0 / node.Size;
            SetPercent(c);
        }
    }
}
