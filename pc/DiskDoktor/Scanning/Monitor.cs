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
        // Every drive that has a saved scan is refreshed; without any, only free space is recorded.
        var results = ScanStore.SavedRoots().Select(ScanStore.Load).Where(s => s != null)
            .Select(s => ScanEngine.Refresh(s, new ScanProgress(), CancellationToken.None)).ToList();
        if (results.Count == 0)
        {
            var r0 = new ScanResult { Time = DateTime.Now, Root = FsUtil.SystemDrive, Drives = ScanEngine.Drives() };
            Insights.RecordFree(r0);
            results.Add(r0);
        }

        var alerts = new List<string>();
        foreach (var r in results)
        {
            var found = new List<string>();
            var drive = r.Drives.FirstOrDefault(d => ScanEngine.OnDrive(d.Name + "\\", r.Root));
            if (drive != null && drive.UsedPercent >= 90)
                found.Add($"{drive.Name} sürücüsü %{drive.UsedPercent:0} dolu ({Fmt.Size(drive.Free)} boş).");
            string on = results.Count > 1 ? $"{r.Root.TrimEnd('\\')}: " : "";
            if (r.Forecast?.DaysToFull is double days && days < 30)
                found.Add($"{on}Bu hızla yaklaşık {days:0} gün içinde dolacak.");
            var grew = r.Growth.FirstOrDefault(g => g.Delta >= 5L << 30);
            if (grew != null)
                found.Add($"{on}{Path.GetFileName(grew.Title.TrimEnd('\\'))} {grew.DeltaText} büyüdü.");
            long picked = r.Items.Where(i => i.Recommended && i.CanClean).Sum(i => i.Size);
            if (found.Count > 0 && picked > 1L << 30)
                found.Add($"{on}Akıllı seçim {Fmt.Size(picked)} temizlemeyi öneriyor.");
            alerts.AddRange(found);
        }
        return alerts;
    }
}
