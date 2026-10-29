using System.Diagnostics;

namespace DiskDoktor.Scanning;

// Optional daily background check through Windows Task Scheduler (current user, no admin rights):
// runs "DiskDoktor.exe --izle", which refreshes the saved scan, records history for the forecast and
// shows a notification only when something needs attention.
public static class Monitor
{
    const string TaskName = "DiskDoktor-Kontrol";

    public static bool IsEnabled() => Schtasks($"/query /tn \"{TaskName}\"") == 0;

    public static bool Enable() =>
        Schtasks($"/create /tn \"{TaskName}\" /tr \"\\\"{Environment.ProcessPath}\\\" --izle\" /sc daily /st 13:00 /f") == 0;

    public static bool Disable() => Schtasks($"/delete /tn \"{TaskName}\" /f") == 0;

    static int Schtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            p.WaitForExit(15000);
            return p.ExitCode;
        }
        catch { return -1; }
    }

    /// <summary>The headless check. Returns the alert lines; empty when all is well.</summary>
    public static List<string> Check()
    {
        ScanResult r;
        var saved = ScanStore.Load();
        if (saved != null)
            r = ScanEngine.Refresh(saved, new ScanProgress(), CancellationToken.None);
        else
        {
            r = new ScanResult { Time = DateTime.Now, Root = FsUtil.SystemDrive, Drives = ScanEngine.Drives() };
            Insights.RecordFree(r);
        }

        var alerts = new List<string>();
        var sys = r.Drives.FirstOrDefault(d => FsUtil.SystemDrive.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
        if (sys != null && sys.UsedPercent >= 90)
            alerts.Add($"{sys.Name} sürücüsü %{sys.UsedPercent:0} dolu ({Fmt.Size(sys.Free)} boş).");
        if (r.Forecast?.DaysToFull is double days && days < 30)
            alerts.Add($"Bu hızla yaklaşık {days:0} gün içinde dolacak.");
        var grew = r.Growth.FirstOrDefault(g => g.Delta >= 5L << 30);
        if (grew != null)
            alerts.Add($"{Path.GetFileName(grew.Title.TrimEnd('\\'))} {grew.DeltaText} büyüdü.");
        long picked = r.Items.Where(i => i.Recommended && i.CanClean).Sum(i => i.Size);
        if (alerts.Count > 0 && picked > 1L << 30)
            alerts.Add($"Akıllı seçim {Fmt.Size(picked)} temizlemeyi öneriyor.");
        return alerts;
    }
}
