using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using DiskDoktor.Scanning;

namespace DiskDoktor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Headless mode for scheduled tasks:  DiskDoktor.exe --rapor [C:\] [çıktı.html]
        if (e.Args.Length > 0 && e.Args[0] is "--rapor" or "--report")
        {
            int code = 0;
            try
            {
                var root = e.Args.Length > 1 ? e.Args[1] : FsUtil.SystemDrive;
                var result = ScanEngine.Run(root, new ScanProgress(), CancellationToken.None);
                ReportWriter.Write(result, e.Args.Length > 2 ? e.Args[2] : null);
            }
            catch { code = 1; }
            Shutdown(code);
            return;
        }

        // Daily background check from Task Scheduler:  DiskDoktor.exe --izle
        if (e.Args.Length > 0 && e.Args[0] is "--izle" or "--monitor")
        {
            int code = 0;
            try
            {
                var alerts = Scanning.Monitor.Check();
                if (alerts.Count > 0) Notify(string.Join("\n", alerts));
            }
            catch { code = 1; }
            Shutdown(code);
            return;
        }

        base.OnStartup(e);
        new MainWindow().Show();
    }

    /// <summary>Shows a Windows notification; clicking it opens Disk Doktor.</summary>
    static void Notify(string text)
    {
        using var icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath),
            Text = "Disk Doktor",
            Visible = true,
        };
        bool done = false;
        icon.BalloonTipClicked += (_, _) => { Sys.Launch(Environment.ProcessPath); done = true; };
        icon.BalloonTipClosed += (_, _) => done = true;
        icon.ShowBalloonTip(15000, "Disk Doktor", text.Length > 250 ? text[..250] : text, System.Windows.Forms.ToolTipIcon.Warning);
        // Keep a message loop alive while the notification is on screen so a click is received.
        var until = DateTime.Now.AddSeconds(20);
        while (!done && DateTime.Now < until)
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(100);
        }
        icon.Visible = false;
    }
}

// Sums CleanItem sizes in a DataGrid group header.
public class GroupSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not IEnumerable items) return "";
        long size = 0;
        int count = 0;
        foreach (var o in items)
            if (o is CleanItem i) { size += i.Size; count++; }
        return $"{count} öğe  •  {Fmt.Size(size)}";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
