using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiskDoktor.Scanning;

public class GrowthEntry
{
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public long Current { get; set; }
    public long Delta { get; set; }
    public DateTime Since { get; set; }
    [JsonIgnore] public string DeltaText => (Delta >= 0 ? "+" : "−") + Fmt.Size(Math.Abs(Delta));
    [JsonIgnore] public string Detail => $"{Fmt.Size(Current)} • {Since:dd.MM} tarihinden beri";
}

public class Forecast
{
    public string Headline { get; set; } = "";
    public string Detail { get; set; } = "";
    public double? DaysToFull { get; set; }
    public long BytesPerDay { get; set; }
}

// Remembers each scan and refresh (free space per drive, cache sizes, big folder sizes) and compares
// them: what grew since last time, and how many days are left at the current rate of use.
public static class Insights
{
    static readonly string FilePath = Path.Combine(FsUtil.LocalAppData, "DiskDoktor", "izleme.json");
    static readonly string OldHistory = Path.Combine(FsUtil.LocalAppData, "DiskDoktor", "gecmis.json");
    static readonly object Gate = new();
    const int KeepSnapshots = 400, KeepFolderSnapshots = 12, FolderDepth = 4;
    const long FolderMin = 200L << 20, FolderGrowthMin = 500L << 20, ItemGrowthMin = 300L << 20;

    class Snapshot
    {
        public DateTime Time { get; set; }
        /// <summary>Drive the items and folders belong to; missing in records of earlier versions (Windows drive).</summary>
        public string Root { get; set; }
        public bool Full { get; set; }
        public Dictionary<string, long> Free { get; set; } = new();
        public Dictionary<string, long> Items { get; set; } = new();
        public Dictionary<string, long> Folders { get; set; }
    }

    record OldEntry(DateTime Time, string Drive, long Free, long Total);

    /// <summary>Fills <see cref="ScanResult.Growth"/> and <see cref="ScanResult.Forecast"/>, then stores this scan for next time.</summary>
    public static void Update(ScanResult r, bool full)
    {
        lock (Gate)
        {
            var history = Load();
            var now = full ? r.Time : r.RefreshTime ?? DateTime.Now;
            r.Growth = Growth(r, history, now);
            r.Forecast = Predict(r, history, now);

            history.Add(new Snapshot
            {
                Time = now,
                Root = r.Root,
                Full = full,
                Free = r.Drives.ToDictionary(d => d.Name, d => d.Free),
                Items = ItemSizes(r),
                Folders = full ? FolderSizes(r.Tree) : null,
            });
            Save(history);
        }
    }

    /// <summary>Records free space only (background check, after a clean) and recomputes the forecast.</summary>
    public static void RecordFree(ScanResult r)
    {
        lock (Gate)
        {
            var history = Load();
            history.Add(new Snapshot { Time = DateTime.Now, Free = r.Drives.ToDictionary(d => d.Name, d => d.Free) });
            r.Forecast = Predict(r, history, DateTime.Now);
            Save(history);
        }
    }

    static Dictionary<string, long> ItemSizes(ScanResult r) =>
        r.Items.Where(i => !i.SizeUnknown && i.Category is not (ProjectScanner.Category or UserFileScanner.Downloads
                or UserFileScanner.Duplicates or UserFileScanner.BigFiles))
            .GroupBy(Key).ToDictionary(g => g.Key, g => g.Sum(i => i.Size));

    static string Key(CleanItem i) => i.Category + "|" + i.Title;

    static Dictionary<string, long> FolderSizes(DirNode tree)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Walk(DirNode n, int depth)
        {
            if (!n.IsFilesBucket && n.Size >= FolderMin) map[n.FullPath] = n.Size;
            if (depth < FolderDepth) foreach (var c in n.Children) Walk(c, depth + 1);
        }
        if (tree != null) Walk(tree, 0);
        return map;
    }

    static List<GrowthEntry> Growth(ScanResult r, List<Snapshot> history, DateTime now)
    {
        var list = new List<GrowthEntry>();
        // Only records of the same drive are comparable.
        history = history.Where(s => ScanEngine.OnDrive(s.Root ?? FsUtil.SystemDrive, r.Root)).ToList();

        // Folders: against the previous full scan.
        var baseFull = history.Where(s => s.Full && s.Folders != null && s.Time < r.Time.AddHours(-1)).OrderBy(s => s.Time).LastOrDefault();
        if (baseFull != null)
        {
            var current = FolderSizes(r.Tree);
            var grown = current
                .Select(kv => (path: kv.Key, size: kv.Value, delta: kv.Value - baseFull.Folders.GetValueOrDefault(kv.Key)))
                .Where(x => x.delta >= FolderGrowthMin).ToList();
            // Keep the most specific folder: drop a parent when one child explains most of its growth.
            foreach (var g in grown.OrderByDescending(x => x.delta))
            {
                bool explainedByChild = grown.Any(c => FsUtil.IsUnder(c.path, g.path) && c.delta >= g.delta * 0.8);
                if (explainedByChild) continue;
                list.Add(new GrowthEntry
                {
                    Title = g.path, Path = g.path, IsFolder = true, Current = g.size, Delta = g.delta, Since = baseFull.Time,
                });
            }
        }

        // Caches: against the newest record at least ~a day old (or the oldest one there is).
        var older = history.Where(s => s.Items.Count > 0 && s.Time < now.AddHours(-1)).OrderBy(s => s.Time).ToList();
        var baseItems = older.LastOrDefault(s => s.Time <= now.AddHours(-20)) ?? older.FirstOrDefault();
        if (baseItems != null)
            foreach (var (key, size) in ItemSizes(r))
            {
                if (!baseItems.Items.TryGetValue(key, out var before)) continue;
                if (size - before < ItemGrowthMin) continue;
                var item = r.Items.First(i => Key(i) == key);
                list.Add(new GrowthEntry
                {
                    Title = item.Title, Path = item.Paths.FirstOrDefault() ?? "", Current = size, Delta = size - before, Since = baseItems.Time,
                });
            }

        return list.OrderByDescending(g => g.Delta).Take(10).ToList();
    }

    static Forecast Predict(ScanResult r, List<Snapshot> history, DateTime now)
    {
        var drive = r.Drives.FirstOrDefault(d => r.Root.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
        if (drive == null) return new Forecast { Headline = "—" };

        var points = history.Where(s => s.Free.ContainsKey(drive.Name) && s.Time >= now.AddDays(-60) && s.Time < now)
            .Select(s => (s.Time, free: s.Free[drive.Name])).OrderBy(p => p.Time).ToList();
        points.Add((now, drive.Free));
        double days = (points[^1].Time - points[0].Time).TotalDays;
        if (points.Count < 3 || days < 2)
            return new Forecast
            {
                Headline = "Veri toplanıyor",
                Detail = "Tahmin için en az 2 günlük kayıt gerekiyor. Günlük otomatik kontrol açıksa kendiliğinden birikir.",
            };

        // Only decreases count: a clean frees space but does not change how fast the disk fills up.
        long used = 0;
        for (int i = 1; i < points.Count; i++)
            used += Math.Max(0, points[i - 1].free - points[i].free);
        long perDay = (long)(used / days);
        if (perDay < 50L << 20)
            return new Forecast { Headline = "Dolmuyor", Detail = $"Son {days:0} günde boş alan neredeyse hiç azalmadı.", BytesPerDay = perDay };

        double left = drive.Free / (double)perDay;
        return new Forecast
        {
            Headline = left >= 365 ? "1 yıldan fazla" : $"≈ {left:0} gün",
            Detail = $"Günde ortalama {Fmt.Size(perDay)} azalıyor (son {days:0} gün, temizlikler hariç).",
            DaysToFull = left,
            BytesPerDay = perDay,
        };
    }

    static List<Snapshot> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<Snapshot>>(File.ReadAllText(FilePath)) ?? new();
            // First run of this version: start from the free-space history of earlier versions.
            if (File.Exists(OldHistory))
                return (JsonSerializer.Deserialize<List<OldEntry>>(File.ReadAllText(OldHistory)) ?? new())
                    .Select(o => new Snapshot { Time = o.Time, Full = true, Free = { [o.Drive] = o.Free } }).ToList();
        }
        catch { }
        return new();
    }

    static void Save(List<Snapshot> history)
    {
        try
        {
            history.Sort((a, b) => a.Time.CompareTo(b.Time));
            if (history.Count > KeepSnapshots) history.RemoveRange(0, history.Count - KeepSnapshots);
            // Folder maps are the bulky part; only the recent full scans keep theirs.
            foreach (var s in history.Where(s => s.Folders != null).Reverse().Skip(KeepFolderSnapshots)) s.Folders = null;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(history));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }
}
