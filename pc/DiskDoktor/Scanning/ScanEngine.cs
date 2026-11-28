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

    /// <summary>After this long the folder tree is old enough that a full scan is suggested.</summary>
    public static readonly TimeSpan FullScanAge = TimeSpan.FromDays(7);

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

    /// <summary>Full scan: walks the whole drive, then everything else. Minutes.</summary>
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
        result.Apps = AppScanner.Scan(TreeSizes(result.Tree), ct);

        p.Step = "Önbellekler ölçülüyor";
        result.Items.AddRange(CleanupRules.Build(AppScanner.SteamPath(), ct, s => p.Detail = s));

        p.Step = "Proje çıktıları aranıyor";
        result.Items.AddRange(ProjectScanner.Scan(ProjectScanner.DefaultRoots().Where(d => OnDrive(d, root)).ToList(), ct, s => p.Detail = s));

        p.Step = "İndirilenler inceleniyor";
        p.Detail = "";
        result.Items.AddRange(UserFileScanner.ScanDownloads(result.Apps, ct));

        p.Step = "Kopya dosyalar karşılaştırılıyor";
        result.Items.AddRange(UserFileScanner.FindDuplicates(folders.DuplicateCandidates, ct, s => p.Detail = s));
        result.Items.AddRange(UserFileScanner.BigFileItems(folders.BigFiles));
        KeepDrive(result);

        result.Duration = sw.Elapsed;
        SaveHistory(result);
        Insights.Update(result, full: true);
        result.Tips = Tips(result);
        ScanStore.Save(result);
        return result;
    }

    /// <summary>
    /// Quick refresh of a saved scan without walking the drive: re-measures caches, apps and Downloads,
    /// and drops project outputs, duplicates and big files that no longer exist. Seconds, not minutes.
    /// The folder tree is kept from the last full scan.
    /// </summary>
    public static ScanResult Refresh(ScanResult old, ScanProgress p, CancellationToken ct)
    {
        var r = new ScanResult
        {
            Time = old.Time, Root = old.Root, Duration = old.Duration, Tree = old.Tree,
            PreviousFree = old.PreviousFree, PreviousTime = old.PreviousTime,
            Drives = Drives(), RefreshTime = DateTime.Now,
        };

        p.Step = "Önbellekler ölçülüyor";
        r.Items.AddRange(CleanupRules.Build(AppScanner.SteamPath(), ct, s => p.Detail = s));

        p.Step = "Silinen dosyalar ayıklanıyor";
        p.Detail = "";
        foreach (var i in old.Items.Where(i => i.Category is ProjectScanner.Category or UserFileScanner.Duplicates or UserFileScanner.BigFiles))
        {
            ct.ThrowIfCancellationRequested();
            if (!i.Paths.All(Exists)) continue;
            // A duplicate is only safe to remove while the copy it duplicates is still there.
            if (i.KeepPath != null && !File.Exists(i.KeepPath)) continue;
            if (i.Paths.Count == 1 && File.Exists(i.Paths[0])) i.Size = new FileInfo(i.Paths[0]).Length;
            i.Status = "";
            r.Items.Add(i);
        }

        p.Step = "Uygulamalar güncelleniyor";
        r.Apps = AppScanner.Scan(TreeSizes(r.Tree), ct);

        p.Step = "İndirilenler inceleniyor";
        r.Items.AddRange(UserFileScanner.ScanDownloads(r.Apps, ct));
        KeepDrive(r);

        Insights.Update(r, full: false);
        r.Tips = Tips(r);
        ScanStore.Save(r);
        return r;
    }

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// <summary>True when <paramref name="path"/> lies on the drive of <paramref name="root"/>.</summary>
    public static bool OnDrive(string path, string root) =>
        !string.IsNullOrEmpty(path) && string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase);

    public static bool IsSystemDrive(string root) => OnDrive(FsUtil.SystemDrive, root);

    // Caches, apps and Downloads are found machine-wide; each scan keeps only what lives on its own drive.
    // Things without a location (Recycle Bin, Windows tools, registry-only apps) belong to the Windows drive.
    static void KeepDrive(ScanResult r)
    {
        bool system = IsSystemDrive(r.Root);
        r.Items.RemoveAll(i => !(i.Paths.Count > 0 ? i.Paths.Any(p => OnDrive(p, r.Root)) : system));
        r.Apps.RemoveAll(a =>
        {
            var place = !string.IsNullOrWhiteSpace(a.Location) ? a.Location : a.ExeDir;
            return !(string.IsNullOrWhiteSpace(place) ? system : OnDrive(place, r.Root));
        });
    }

    static Func<string, long?> TreeSizes(DirNode tree)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Index(DirNode n)
        {
            if (!n.IsFilesBucket) sizes[n.FullPath.TrimEnd('\\')] = n.Size;
            foreach (var c in n.Children) Index(c);
        }
        if (tree != null) Index(tree);
        return path => sizes.TryGetValue(path, out var s) ? s : null;
    }

    public static List<Tip> Tips(ScanResult r)
    {
        var tips = new List<Tip>();
        var f = r.Forecast;
        if (f?.DaysToFull is double days && days < 90)
            tips.Add(new() { Title = $"Bu hızla disk yaklaşık {days:0} gün içinde dolacak", Text = f.Detail + " Neyin büyüdüğünü 'Neler büyüdü?' bölümünde görün.", Target = Destination.Folders });

        var top = r.Growth.FirstOrDefault();
        if (top != null)
            tips.Add(new() { Title = $"En çok büyüyen: {Path.GetFileName(top.Title.TrimEnd('\\'))} ({top.DeltaText})", Text = $"{top.Since:dd.MM.yyyy} tarihinden beri. {(top.IsFolder ? top.Path : "Önbellek, Temizlik sekmesinde")}.", Target = top.IsFolder ? Destination.Folders : Destination.Clean });

        var picked = r.Items.Where(i => i.Recommended && i.CanClean).ToList();
        if (picked.Count > 0)
            tips.Add(new() { Title = $"Akıllı seçim {Fmt.Size(picked.Sum(i => i.Size))} öneriyor", Text = "Önbellekler, uzun süredir dokunulmayan projelerin çıktıları, zaten kurulu programların kurulum dosyaları ve kopyalar. Alt bardaki 'Akıllı seçim' ile seçip nedenlerini görebilirsiniz.", Target = Destination.Clean });

        var unused = r.Apps.Where(a => a.IsUnused).ToList();
        if (unused.Count > 0)
            tips.Add(new() { Title = $"{unused.Count} uygulama {AppEntry.UnusedDays}+ gündür kullanılmıyor ({Fmt.Size(unused.Sum(a => a.Size))})", Text = string.Join(", ", unused.OrderByDescending(a => a.Size).Take(4).Select(a => a.Name)) + (unused.Count > 4 ? "…" : ""), Target = Destination.Apps });
        else
        {
            var games = r.Apps.Where(a => a.Source is "Steam" or "Epic" && a.Size > 10L << 30).ToList();
            if (games.Count > 0)
                tips.Add(new() { Title = $"Oyunlar {Fmt.Size(games.Sum(a => a.Size))} kaplıyor", Text = "Oynamadığınız oyunları Uygulamalar sekmesinden kaldırın. Steam ve Epic oyunları sonra tekrar indirilebilir.", Target = Destination.Apps });
        }

        var installers = r.Items.Where(i => i.Category == UserFileScanner.Downloads && i.Recommended).ToList();
        if (installers.Count > 0)
            tips.Add(new() { Title = $"İndirilenler'de {installers.Count} gereksiz dosya ({Fmt.Size(installers.Sum(i => i.Size))})", Text = "Programı zaten kurulu olan kurulum dosyaları, eski sürümler ve açılmış arşivler.", Target = Destination.Files });

        var dups = r.Items.Where(i => i.Category == UserFileScanner.Duplicates).ToList();
        if (dups.Count > 0)
            tips.Add(new() { Title = $"{dups.Count} kopya dosya ({Fmt.Size(dups.Sum(i => i.Size))})", Text = "Birebir aynı dosyalar bulundu. Her birinin bir kopyası korunur, fazlası çöpe gider.", Target = Destination.Files });

        var projects = r.Items.Where(i => i.Category == ProjectScanner.Category).ToList();
        if (projects.Sum(i => i.Size) > 1L << 30)
            tips.Add(new() { Title = $"Proje çıktıları {Fmt.Size(projects.Sum(i => i.Size))}", Text = "node_modules, bin/obj ve build klasörleri derleyince geri gelir. Üzerinde çalışmadığınız projelerinkini silebilirsiniz.", Target = Destination.Projects });

        var info = r.Items.Where(i => i.Category == CleanupRules.Info && i.Size > 5L << 30).OrderByDescending(i => i.Size).Take(3);
        foreach (var i in info) tips.Add(new() { Title = $"{i.Title}: {i.SizeText}", Text = i.Description, Target = Destination.Clean });

        var drive = r.Drives.FirstOrDefault(d => OnDrive(d.Name + "\\", r.Root));
        if (drive != null && drive.UsedPercent > 90)
            tips.Insert(0, new() { Title = $"{drive.Name} sürücüsü %{drive.UsedPercent:0} dolu", Text = (IsSystemDrive(r.Root) ? "Windows'un düzgün çalışması için en az %10–15 boş alan bırakın." : "Sürücü dolunca yeni dosya kaydedilemez; en az %10 boş alan bırakın.") + " Yeri neyin kapladığını Klasörler sekmesinde görün.", Target = Destination.Folders });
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
