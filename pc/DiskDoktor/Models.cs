using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace DiskDoktor;

public enum Safety { Safe, Caution, Info }

public enum CleanAction
{
    None,            // information only
    DeleteContents,  // regenerable cache: empty the folder, keep the folder itself
    DeletePath,      // regenerable build output: remove the folder/file entirely
    RecycleBin,      // user files: send to the Recycle Bin so they can be restored
    EmptyRecycleBin,
    Command          // run a system tool (powercfg, DISM, settings dialog)
}

/// <summary>Where a summary card or tip leads in the window.</summary>
public enum Destination { None, Clean, Projects, Files, Big, Folders, Apps }

// Computed and UI-only members are [JsonIgnore]: the scan is saved to disk and reloaded at startup.
public class CleanItem : INotifyPropertyChanged
{
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Paths { get; set; } = new();
    public string Description { get; set; } = "";
    public Safety Safety { get; set; }
    public CleanAction Action { get; set; }
    public bool NeedsAdmin { get; set; }
    public int MinAgeDays { get; set; }
    public string CommandFile { get; set; }
    public string CommandArgs { get; set; }
    public DateTime? Modified { get; set; }
    public bool SizeUnknown { get; set; }
    /// <summary>For a duplicate: the identical copy that stays. Without it the duplicate is no longer removable.</summary>
    public string KeepPath { get; set; }
    /// <summary>Picked by "Akıllı seçim"; <see cref="Reason"/> says why (or why not).</summary>
    public bool Recommended { get; set; }
    public string Reason { get; set; } = "";
    [JsonIgnore] public string ReasonText => Recommended ? "★ " + Reason : Reason;

    long _size;
    public long Size { get => _size; set { _size = value; On(); On(nameof(SizeText)); } }
    [JsonIgnore] public string SizeText => SizeUnknown ? "?" : Fmt.Size(Size);

    [JsonIgnore] public string PathText => Paths.Count switch { 0 => "", 1 => Paths[0], _ => $"{Paths[0]}  (+{Paths.Count - 1} konum)" };
    [JsonIgnore] public string PathTooltip => Paths.Count == 0 ? null : string.Join("\n", Paths);
    [JsonIgnore] public bool CanClean => Action != CleanAction.None;
    [JsonIgnore] public bool IsInfoGroup => Category == Scanning.CleanupRules.Info;
    [JsonIgnore] public string ModifiedText => Modified is DateTime d ? Fmt.Date(d) : "";

    [JsonIgnore] public string SafetyText => Safety switch { Safety.Safe => "Güvenli", Safety.Caution => "Dikkat", _ => "Bilgi" };
    [JsonIgnore] public string SafetyColor => Safety switch { Safety.Safe => "#16A34A", Safety.Caution => "#D97706", _ => "#64748B" };

    [JsonIgnore]
    public string ActionText => Action switch
    {
        CleanAction.DeleteContents => NeedsAdmin ? "Kalıcı sil (yönetici)" : "Kalıcı sil",
        CleanAction.DeletePath => "Kalıcı sil",
        CleanAction.RecycleBin => "Çöp kutusuna",
        CleanAction.EmptyRecycleBin => "Çöpü boşalt",
        CleanAction.Command => NeedsAdmin ? "Komut (yönetici)" : "Aç",
        _ => "—"
    };

    bool _selected;
    [JsonIgnore]
    public bool IsSelected
    {
        get => _selected;
        set { if (_selected == value || (value && !CanClean)) return; _selected = value; On(); }
    }

    string _status = "";
    [JsonIgnore] public string Status { get => _status; set { _status = value; On(); } }

    public event PropertyChangedEventHandler PropertyChanged;
    void On([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class AppEntry
{
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Source { get; set; } = "";
    public long Size { get; set; }
    [JsonIgnore] public string SizeText => Size > 0 ? Fmt.Size(Size) : "—";
    public string InstallDate { get; set; } = "";
    /// <summary>From Windows' own launch record (UserAssist) or Steam; null when unknown.</summary>
    public DateTime? LastUsedDate { get; set; }
    /// <summary>True when the date comes from the app's own data folder rather than a launch record.</summary>
    public bool LastUsedEstimated { get; set; }
    [JsonIgnore] public string LastUsed => LastUsedDate is DateTime d ? Fmt.Date(d) + (LastUsedEstimated ? " ~" : "") : "";
    public const int UnusedDays = 90;
    [JsonIgnore] public int? IdleDays => LastUsedDate is DateTime d ? (int)(DateTime.Now - d).TotalDays : null;
    [JsonIgnore] public bool IsUnused => IdleDays >= UnusedDays && Size >= 200L << 20;
    [JsonIgnore] public string UsageText => IdleDays switch
    {
        null => "",
        >= UnusedDays => $"{IdleDays} gündür kullanılmıyor" + (LastUsedEstimated ? " (tahmini)" : ""),
        0 => "Bugün kullanıldı",
        var d => $"{d} gün önce kullanıldı" + (LastUsedEstimated ? " (tahmini)" : ""),
    };
    public string Location { get; set; } = "";
    /// <summary>Folder of the program's executable (from DisplayIcon), used to match launch records.</summary>
    public string ExeDir { get; set; } = "";
    public string Uninstall { get; set; } = "";
    [JsonIgnore] public bool CanUninstall => !string.IsNullOrWhiteSpace(Uninstall);
    [JsonIgnore] public bool HasLocation => !string.IsNullOrWhiteSpace(Location) && Directory.Exists(Location);
}

public class DirNode : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public long Size { get; set; }
    public long Files { get; set; }
    public bool IsFilesBucket { get; set; }
    public double Percent { get; set; }
    public List<DirNode> Children { get; set; } = new();
    [JsonIgnore] public string SizeText => Fmt.Size(Size);
    [JsonIgnore] public string PercentText => Percent.ToString("0.0") + " %";

    bool _expanded, _selected;
    [JsonIgnore] public bool IsExpanded { get => _expanded; set { _expanded = value; On(); } }
    [JsonIgnore] public bool IsSelected { get => _selected; set { _selected = value; On(); } }

    public event PropertyChangedEventHandler PropertyChanged;
    void On([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class FileEntry
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; set; }
}

public class DriveSummary
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public long Total { get; set; }
    public long Free { get; set; }
    [JsonIgnore] public long Used => Total - Free;
    [JsonIgnore] public double UsedPercent => Total == 0 ? 0 : Used * 100.0 / Total;
    [JsonIgnore] public string Title => string.IsNullOrEmpty(Label) ? Name : $"{Name}  {Label}";
    [JsonIgnore] public string Detail => $"{Fmt.Size(Free)} boş  •  {Fmt.Size(Used)} / {Fmt.Size(Total)} dolu";
    [JsonIgnore] public string BarColor => UsedPercent >= 90 ? "#DC2626" : UsedPercent >= 75 ? "#D97706" : "#2563EB";
    /// <summary>The drive whose results are on screen; set before the list is shown.</summary>
    [JsonIgnore] public bool IsCurrent { get; set; }
}

public class Tip
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public Destination Target { get; set; }
    [JsonIgnore] public bool IsLink => Target != Destination.None;
    [JsonIgnore] public string LinkText => IsLink ? "Göster ›" : "";
}

public class ScanResult
{
    /// <summary>Bumped when the saved format changes; older files are ignored.</summary>
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;

    /// <summary>When the full drive walk ran.</summary>
    public DateTime Time { get; set; }
    /// <summary>When caches, apps and the item list were last re-measured without walking the drive.</summary>
    public DateTime? RefreshTime { get; set; }
    public string Root { get; set; } = "";
    public TimeSpan Duration { get; set; }
    public List<DriveSummary> Drives { get; set; } = new();
    public DirNode Tree { get; set; }
    public List<AppEntry> Apps { get; set; } = new();
    public List<CleanItem> Items { get; set; } = new();
    public List<Tip> Tips { get; set; } = new();
    public long? PreviousFree { get; set; }
    public DateTime? PreviousTime { get; set; }
    public List<Scanning.GrowthEntry> Growth { get; set; } = new();
    public Scanning.Forecast Forecast { get; set; }

    [JsonIgnore] public DateTime LastUpdate => RefreshTime is DateTime r && r > Time ? r : Time;
}
