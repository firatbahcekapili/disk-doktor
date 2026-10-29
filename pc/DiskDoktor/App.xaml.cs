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

        base.OnStartup(e);
        new MainWindow().Show();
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
