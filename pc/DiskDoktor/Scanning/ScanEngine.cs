using System.Diagnostics;
using System.Text.Json;

namespace DiskDoktor.Scanning;

public class ScanProgress
{
    public volatile string Step = "";
    public volatile string Detail = "";
    public FolderScanner Folders;
}

public static class ScanEngine
{
    static readonly string HistoryPath = Path.Combine(FsUtil.LocalAppData, "DiskDoktor", "gecmis.json");

    record HistoryEntry(DateTime Time, string Drive, long Free, long Total);

    public static List<DriveSummary> Drives() =>
        DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => new DriveSummary
            {
                Name = d.Name.TrimEnd('\\'),
                Label = d.VolumeLabel,
                Total = d.TotalSize,
                Free = d.AvailableFreeSpace
            }).ToList();

    public static ScanResult Run(string root, ScanProgress p, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var result = new ScanResult { Time = DateTime.Now, Root = root, Drives = Drives() };

        p.Step = "Klasörler taranıyor";
        var folders = new FolderScanner(ct);
        p.Folders = folders;
        result.Tree = folders.Scan(root);
        p.Folders = null;

        p.Step = "Uygulamalar listeleniyor";
        p.Detail = "";
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Index(DirNode n)
        {
            if (!n.IsFilesBucket) sizes[n.FullPath.TrimEnd('\\')] = n.Size;
            foreach (var c in n.Children) Index(c);
        }
        Index(result.Tree);
        result.Apps = AppScanner.Scan(path => sizes.TryGetValue(path, out var s) ? s : null, ct);

        p.Step = "Önbellekler ölçülüyor";
        result.Items.AddRange(CleanupRules.Build(AppScanner.SteamPath(), ct, s => p.Detail = s));

        p.Step = "Proje çıktıları aranıyor";
        result.Items.AddRange(ProjectScanner.Scan(ProjectScanner.DefaultRoots(), ct, s => p.Detail = s));

        p.Step = "İndirilenler inceleniyor";
        p.Detail = "";
        result.Items.AddRange(UserFileScanner.ScanDownloads(ct));

        p.Step = "Kopya dosyalar karşılaştırılıyor";
        result.Items.AddRange(UserFileScanner.FindDuplicates(folders.DuplicateCandidates, ct, s => p.Detail = s));
        result.Items.AddRange(UserFileScanner.BigFileItems(folders.BigFiles));

        result.Tips = Tips(result);
        result.Duration = sw.Elapsed;
        SaveHistory(result);
        return result;
    }

    static List<Tip> Tips(ScanResult r)
    {
        var tips = new List<Tip>();
        long safe = r.Items.Where(i => i.Safety == Safety.Safe && i.Action is CleanAction.DeleteContents or CleanAction.DeletePath).Sum(i => i.Size);
        if (safe > 0)
            tips.Add(new() { Title = $"{Fmt.Size(safe)} güvenle temizlenebilir", Text = "Alt bardaki 'Güvenlileri seç' ile önbellekleri ve derleme çıktılarını seçip temizleyebilirsiniz." });

        var unplayed = r.Apps.Where(a => a.Source is "Steam" or "Epic" && a.Size > 10L << 30).ToList();
        if (unplayed.Count > 0)
            tips.Add(new() { Title = $"Oyunlar {Fmt.Size(unplayed.Sum(a => a.Size))} kaplıyor", Text = "Oynamadığınız oyunları Uygulamalar sekmesinden kaldırın. Steam ve Epic oyunları sonra tekrar indirilebilir." });

        var dups = r.Items.Where(i => i.Category == UserFileScanner.Duplicates).ToList();
        if (dups.Count > 0)
            tips.Add(new() { Title = $"{dups.Count} kopya dosya ({Fmt.Size(dups.Sum(i => i.Size))})", Text = "Birebir aynı dosyalar bulundu. Her birinin bir kopyası korunur, fazlası çöpe gider." });

        var info = r.Items.Where(i => i.Category == CleanupRules.Info && i.Size > 5L << 30).OrderByDescending(i => i.Size).Take(3);
        foreach (var i in info) tips.Add(new() { Title = $"{i.Title}: {i.SizeText}", Text = i.Description });

        var sys = r.Drives.FirstOrDefault(d => FsUtil.SystemDrive.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
        if (sys != null && sys.UsedPercent > 90)
            tips.Insert(0, new() { Title = $"{sys.Name} sürücüsü %{sys.UsedPercent:0} dolu", Text = "Windows'un düzgün çalışması için en az %10–15 boş alan bırakın." });
        return tips;
    }

    static void SaveHistory(ScanResult r)
    {
        try
        {
            var drive = r.Drives.FirstOrDefault(d => r.Root.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
            if (drive == null) return;
            var list = File.Exists(HistoryPath)
                ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(HistoryPath)) ?? new()
                : new List<HistoryEntry>();
            var last = list.LastOrDefault(h => h.Drive == drive.Name);
            if (last != null)
            {
                r.PreviousFree = last.Free;
                r.PreviousTime = last.Time;
            }
            list.Add(new(r.Time, drive.Name, drive.Free, drive.Total));
            if (list.Count > 200) list.RemoveRange(0, list.Count - 200);
            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath));
            File.WriteAllText(HistoryPath, JsonSerializer.Serialize(list));
        }
        catch { }
    }
}
