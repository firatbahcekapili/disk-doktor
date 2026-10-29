using System.ComponentModel;
using System.Runtime.CompilerServices;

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

    long _size;
    public long Size { get => _size; set { _size = value; On(); On(nameof(SizeText)); } }
    public string SizeText => SizeUnknown ? "?" : Fmt.Size(Size);

    public string PathText => Paths.Count switch { 0 => "", 1 => Paths[0], _ => $"{Paths[0]}  (+{Paths.Count - 1} konum)" };
    public string PathTooltip => Paths.Count == 0 ? null : string.Join("\n", Paths);
    public bool CanClean => Action != CleanAction.None;
    public bool IsInfoGroup => Category == Scanning.CleanupRules.Info;
    public string ModifiedText => Modified is DateTime d ? Fmt.Date(d) : "";

    public string SafetyText => Safety switch { Safety.Safe => "Güvenli", Safety.Caution => "Dikkat", _ => "Bilgi" };
    public string SafetyColor => Safety switch { Safety.Safe => "#16A34A", Safety.Caution => "#D97706", _ => "#64748B" };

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
    public bool IsSelected
    {
        get => _selected;
        set { if (_selected == value || (value && !CanClean)) return; _selected = value; On(); }
    }

    string _status = "";
    public string Status { get => _status; set { _status = value; On(); } }

    public event PropertyChangedEventHandler PropertyChanged;
    void On([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class AppEntry
{
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Source { get; set; } = "";
    public long Size { get; set; }
    public string SizeText => Size > 0 ? Fmt.Size(Size) : "—";
    public string InstallDate { get; set; } = "";
    public string LastUsed { get; set; } = "";
    public string Location { get; set; } = "";
    public string Uninstall { get; set; } = "";
    public bool CanUninstall => !string.IsNullOrWhiteSpace(Uninstall);
    public bool HasLocation => !string.IsNullOrWhiteSpace(Location) && Directory.Exists(Location);
}

public class DirNode
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public long Size { get; set; }
    public long Files { get; set; }
    public bool IsFilesBucket { get; set; }
    public bool IsExpanded { get; set; }
    public double Percent { get; set; }
    public List<DirNode> Children { get; set; } = new();
    public string SizeText => Fmt.Size(Size);
    public string PercentText => Percent.ToString("0.0") + " %";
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
    public long Used => Total - Free;
    public double UsedPercent => Total == 0 ? 0 : Used * 100.0 / Total;
    public string Title => string.IsNullOrEmpty(Label) ? Name : $"{Name}  {Label}";
    public string Detail => $"{Fmt.Size(Free)} boş  •  {Fmt.Size(Used)} / {Fmt.Size(Total)} dolu";
    public string BarColor => UsedPercent >= 90 ? "#DC2626" : UsedPercent >= 75 ? "#D97706" : "#2563EB";
}

public class Tip
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
}

public class ScanResult
{
    public DateTime Time { get; set; }
    public string Root { get; set; } = "";
    public TimeSpan Duration { get; set; }
    public List<DriveSummary> Drives { get; set; } = new();
    public DirNode Tree { get; set; }
    public List<AppEntry> Apps { get; set; } = new();
    public List<CleanItem> Items { get; set; } = new();
    public List<Tip> Tips { get; set; } = new();
    public long? PreviousFree { get; set; }
    public DateTime? PreviousTime { get; set; }
}
