using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using DiskDoktor.Scanning;

namespace DiskDoktor;

public partial class MainWindow : Window
{
    ScanResult _result;
    CancellationTokenSource _cts;
    readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };
    ScanProgress _progress;
    bool _busy;
    DirNode _selectedNode;

    public MainWindow()
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        if (area.Width < Width + 40 || area.Height < Height + 40) WindowState = WindowState.Maximized;
        var drives = ScanEngine.Drives();
        DriveList.ItemsSource = drives;
        DriveBox.ItemsSource = drives.Select(d => d.Name + "\\").ToList();
        DriveBox.SelectedItem = FsUtil.SystemDrive;
        if (DriveBox.SelectedIndex < 0) DriveBox.SelectedIndex = 0;

        if (Sys.IsAdmin)
        {
            AdminBtn.Visibility = Visibility.Collapsed;
            AdminBadge.Visibility = Visibility.Visible;
        }
        _ticker.Tick += (_, _) => ShowProgress();
        // Scroll the folder tree to a node selected from the overview.
        FolderTree.AddHandler(TreeViewItem.SelectedEvent, new RoutedEventHandler((_, e) => (e.OriginalSource as TreeViewItem)?.BringIntoView()));
        Loaded += async (_, _) => await RestoreAsync();
    }

    // ---- last scan: restore, refresh, full scan ----

    /// <summary>Opens on the most recently scanned drive; until this finishes, drive changes are ignored.</summary>
    bool _restoring = true;

    async Task RestoreAsync()
    {
        StatusText.Text = "Son tarama yükleniyor…";
        _monitorBusy = true;
        MonitorBox.IsChecked = await Task.Run(Scanning.Monitor.IsEnabled);
        _monitorBusy = false;
        var roots = await Task.Run(ScanStore.SavedRoots);
        var root = roots.FirstOrDefault(DriveBox.Items.Contains) ?? DriveBox.SelectedItem as string;
        DriveBox.SelectedItem = root;
        _restoring = false;
        await OpenDriveAsync(root, refresh: true);
    }

    async void DriveBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoring || _busy || DriveBox.SelectedItem is not string root || _result?.Root == root) return;
        await OpenDriveAsync(root, refresh: false);
    }

    /// <summary>
    /// Shows the saved scan of a drive at once, then brings caches, apps and removed files up to date in the background
    /// (always at start-up, on a drive change only when the results are older than half an hour).
    /// </summary>
    async Task OpenDriveAsync(string root, bool refresh)
    {
        if (root == null) return;
        StatusText.Text = $"{root} son taraması yükleniyor…";
        var saved = await Task.Run(() => ScanStore.Load(root));
        if (DriveBox.SelectedItem as string != root) return; // another drive was picked meanwhile
        if (saved == null)
        {
            ShowUnscanned(root);
            return;
        }
        Bind(saved);
        ShowFreshness();
        if (refresh || DateTime.Now - saved.LastUpdate > TimeSpan.FromMinutes(30))
            await RefreshAsync(automatic: true);
    }

    /// <summary>Empties every page for a drive that has no saved scan yet.</summary>
    void ShowUnscanned(string root)
    {
        if (_result != null)
            foreach (var i in _result.Items) i.PropertyChanged -= Item_PropertyChanged;
        _result = null;
        _selectedNode = null;

        var drives = ScanEngine.Drives();
        foreach (var d in drives) d.IsCurrent = ScanEngine.OnDrive(d.Name + "\\", root);
        DriveList.ItemsSource = drives;
        SummaryPanel.Visibility = Visibility.Collapsed;
        StaleBanner.Visibility = Visibility.Collapsed;
        EmptyHint.Visibility = Visibility.Visible;
        bool any = ScanStore.SavedRoots().Count > 0;
        EmptyDrive.Text = $"{root} sürücüsü henüz taranmadı. 'Tam Tarama' ile bu sürücüyü tarayın.";
        EmptyDrive.Visibility = any ? Visibility.Visible : Visibility.Collapsed;

        var none = Enumerable.Empty<CleanItem>();
        var notScanned = $"{root} sürücüsü henüz taranmadı. Üstteki 'Tam Tarama' ile tarayın.";
        CleanGrid.Show(none, group: true, notScanned);
        ProjectGrid.Show(none, group: false, notScanned);
        FilesGrid.Show(none, group: true, notScanned);
        BigGrid.Show(none, group: false, notScanned);
        FolderTree.ItemsSource = null;
        AppGrid.ItemsSource = null;
        StatusText.Text = $"{root} sürücüsü için kayıtlı tarama yok. Taramak için 'Tam Tarama'ya tıklayın. Tarama hiçbir şeyi silmez.";
        SetBusy(_busy);
        UpdateSelection();
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(automatic: false);

    async Task RefreshAsync(bool automatic)
    {
        if (_busy || _result == null) return;
        SetBusy(true);
        _cts = new CancellationTokenSource();
        _progress = new ScanProgress();
        _ticker.Start();
        try
        {
            var r = await Task.Run(() => ScanEngine.Refresh(_result, _progress, _cts.Token));
            Bind(r);
            ShowFreshness(automatic ? "Önbellekler ve uygulamalar güncellendi." : "Hızlı yenileme bitti.");
        }
        catch (OperationCanceledException)
        {
            ShowFreshness("Yenileme durduruldu.");
        }
        catch (Exception ex)
        {
            ShowFreshness("Yenileme hatası: " + ex.Message);
        }
        finally
        {
            _ticker.Stop();
            SetBusy(false);
        }
    }

    async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var root = DriveBox.SelectedItem as string ?? FsUtil.SystemDrive;
        SetBusy(true);
        _cts = new CancellationTokenSource();
        _progress = new ScanProgress();
        _ticker.Start();
        try
        {
            var result = await Task.Run(() => ScanEngine.Run(root, _progress, _cts.Token));
            Bind(result);
            ShowFreshness($"Tam tarama bitti ({result.Duration:mm\\:ss}), {result.Items.Count} öğe bulundu.");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Tarama durduruldu.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Tarama hatası: " + ex.Message;
        }
        finally
        {
            _ticker.Stop();
            SetBusy(false);
        }
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "az önce";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} dk önce";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} saat önce";
        return $"{(int)d.TotalDays} gün önce";
    }

    void ShowFreshness(string prefix = null)
    {
        if (_result == null) return;
        var parts = new List<string>();
        if (prefix != null) parts.Add(prefix);
        parts.Add($"Son tam tarama: {_result.Time:dd.MM.yyyy HH:mm} ({Ago(_result.Time)})");
        if (_result.RefreshTime is DateTime rt && rt > _result.Time) parts.Add($"önbellekler {Ago(rt)} güncellendi");
        StatusText.Text = string.Join("  •  ", parts);

        bool stale = DateTime.Now - _result.Time > ScanEngine.FullScanAge;
        StaleBanner.Visibility = stale ? Visibility.Visible : Visibility.Collapsed;
        StaleText.Text = $"Klasör ağacı ve büyük dosya listesi {Ago(_result.Time)} yapılan tam taramadan geliyor. " +
                         "Önbellekler her açılışta güncellenir; klasörler için yeni bir tam tarama önerilir.";
        FolderHint.Text = $"50 MB üstü klasörler, büyükten küçüğe ({_result.Time:dd.MM.yyyy HH:mm} tam taramasından). Çift tıklayınca klasör açılır.";
    }

    void ShowProgress()
    {
        var p = _progress;
        if (p == null) return;
        var f = p.Folders;
        StatusText.Text = f != null
            ? $"{p.Step}…  {f.FilesSeen:N0} dosya, {Fmt.Size(f.BytesSeen)}  —  {f.Current}"
            : $"{p.Step}…  {p.Detail}";
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    void SetBusy(bool busy)
    {
        _busy = busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        ScanBtn.IsEnabled = !busy;
        DriveBox.IsEnabled = !busy;
        CancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        bool has = !busy && _result != null;
        RefreshBtn.IsEnabled = has;
        ReportBtn.IsEnabled = has;
        SelectSafeBtn.IsEnabled = has;
        ClearSelBtn.IsEnabled = has;
        CleanBtn.IsEnabled = has && Selected().Any();
    }

    // ---- binding ----

    void Bind(ScanResult r)
    {
        if (_result != null)
            foreach (var i in _result.Items) i.PropertyChanged -= Item_PropertyChanged;
        _result = r;
        foreach (var i in r.Items) i.PropertyChanged += Item_PropertyChanged;

        EmptyHint.Visibility = Visibility.Collapsed;
        EmptyDrive.Visibility = Visibility.Collapsed;
        SummaryPanel.Visibility = Visibility.Visible;
        UpdateSummary();

        string[] cacheCats = r.Items.Select(i => i.Category)
            .Where(c => c is not (ProjectScanner.Category or UserFileScanner.Downloads or UserFileScanner.Duplicates or UserFileScanner.BigFiles))
            .Distinct().ToArray();
        string drive = r.Root.TrimEnd('\\');
        string sys = FsUtil.SystemDrive.TrimEnd('\\');
        bool onSystem = ScanEngine.IsSystemDrive(r.Root);
        CleanGrid.Show(r.Items.Where(i => cacheCats.Contains(i.Category)), group: true, onSystem
            ? "Temizlenecek önbellek ya da geçici dosya bulunamadı."
            : $"{drive} sürücüsünde program önbelleği ya da geçici dosya yok. Programlar önbelleklerini Windows sürücüsünde ({sys}) tutar; " +
              $"onları görmek için üstteki sürücü kutusundan {sys} seçin.\n\nBu sürücünün büyük dosyaları, kopyaları ve proje çıktıları kendi sekmelerinde.");
        ProjectGrid.Show(r.Items.Where(i => i.Category == ProjectScanner.Category), group: false,
            $"{drive} sürücüsünde silinebilecek proje çıktısı (node_modules, bin/obj, build…) bulunamadı.");
        FilesGrid.Show(r.Items.Where(i => i.Category is UserFileScanner.Downloads or UserFileScanner.Duplicates), group: true, onSystem
            ? "Gereksiz indirilen dosya ya da kopya bulunamadı."
            : $"{drive} sürücüsünde kopya dosya ya da gereksiz indirilen dosya bulunamadı.");
        BigGrid.Show(r.Items.Where(i => i.Category == UserFileScanner.BigFiles), group: false,
            $"{drive} sürücüsünde büyük dosya bulunamadı.");

        r.Tree.IsExpanded = true;
        FolderTree.ItemsSource = new[] { r.Tree };

        var apps = new ListCollectionView(r.Apps);
        apps.SortDescriptions.Add(new SortDescription(nameof(AppEntry.Size), ListSortDirection.Descending));
        AppGrid.ItemsSource = apps;
        AppFilter.Text = "";
        UpdateSelection();
    }

    /// <summary>Overview cards and tips; cheap, so it is also re-run after a clean.</summary>
    void UpdateSummary()
    {
        var r = _result;
        foreach (var d in r.Drives) d.IsCurrent = ScanEngine.OnDrive(d.Name + "\\", r.Root);
        DriveList.ItemsSource = null;
        DriveList.ItemsSource = r.Drives;

        // Same rule as "Akıllı seçim".
        SafeTotal.Text = Fmt.Size(r.Items.Where(Smart).Sum(i => i.Size));
        CautionTotal.Text = Fmt.Size(r.Items.Where(i => i.CanClean && i.Action != CleanAction.Command && !i.Recommended).Sum(i => i.Size));
        AppsTotal.Text = Fmt.Size(r.Apps.Sum(a => a.Size));
        var unused = r.Apps.Where(a => a.IsUnused).ToList();
        AppsHint.Text = unused.Count > 0 ? $"{unused.Count} tanesi {AppEntry.UnusedDays}+ gündür kullanılmıyor ›" : "Uygulamaları göster ›";

        var f = r.Forecast;
        ForecastTotal.Text = f?.Headline ?? "—";
        ForecastTotal.Foreground = (System.Windows.Media.Brush)FindResource(f?.DaysToFull < 60 ? "Danger" : "Ink");
        ChangeLabel.Text = f?.Detail ?? "";
        ChangeLabel.ToolTip = f?.Detail;

        GrowthList.ItemsSource = r.Growth;
        GrowthEmpty.Visibility = r.Growth.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GrowthEmpty.Text = r.PreviousTime == null && r.RefreshTime == null
            ? "Karşılaştırma için bir sonraki taramayı bekliyor. Günlük otomatik kontrol açıksa kendiliğinden birikir."
            : "Son kayıttan beri dikkat çekecek kadar büyüyen bir şey yok.";
        TipList.ItemsSource = r.Tips;
        TopFolderList.ItemsSource = ReportWriter.TopFolders(r.Tree, 12).ToList();
    }

    // ---- navigation from the overview ----

    void Go(Destination d)
    {
        TabItem tab = d switch
        {
            Destination.Clean => TabClean,
            Destination.Projects => TabProjects,
            Destination.Files => TabFiles,
            Destination.Big => TabBig,
            Destination.Folders => TabFolders,
            Destination.Apps => TabApps,
            _ => null
        };
        if (tab != null) Tabs.SelectedItem = tab;
    }

    void Card_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<Destination>(tag, out var d)) Go(d);
    }

    /// <summary>Another drive's card switches to that drive; the current one opens its folders.</summary>
    void Drive_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is DriveSummary { IsCurrent: false } d && !_busy)
        {
            var root = d.Name + "\\";
            if (DriveBox.Items.Contains(root)) { DriveBox.SelectedItem = root; return; }
        }
        if (_result != null) Go(Destination.Folders);
    }

    void Tip_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Tip t) Go(t.Target);
    }

    void TopFolder_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is DirNode n) ShowInTree(n);
    }

    /// <summary>Opens the Folders tab with every parent of the node expanded and the node selected.</summary>
    void ShowInTree(DirNode target)
    {
        if (_result?.Tree == null) return;
        var node = _result.Tree;
        node.IsExpanded = true;
        while (node != target)
        {
            var next = node.Children.FirstOrDefault(c => !c.IsFilesBucket &&
                (c == target || FsUtil.IsUnder(target.FullPath, c.FullPath)));
            if (next == null) break;
            if (next != target) next.IsExpanded = true;
            node = next;
        }
        if (_selectedNode != null) _selectedNode.IsSelected = false;
        target.IsSelected = true;
        _selectedNode = target;
        Go(Destination.Folders);
    }

    // ---- selection and cleaning ----

    void Item_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanItem.IsSelected)) UpdateSelection();
    }

    IEnumerable<CleanItem> Selected() => _result?.Items.Where(i => i.IsSelected) ?? Enumerable.Empty<CleanItem>();

    void UpdateSelection()
    {
        var sel = Selected().ToList();
        if (sel.Count == 0)
        {
            SelectionText.Text = "Seçili öğe yok";
            SelectionDetail.Text = "";
        }
        else
        {
            SelectionText.Text = $"{sel.Count} öğe seçili  •  {Fmt.Size(sel.Sum(i => i.Size))}";
            long recycle = sel.Where(i => i.Action == CleanAction.RecycleBin).Sum(i => i.Size);
            SelectionDetail.Text = recycle > 0 ? $"({Fmt.Size(recycle)} Geri Dönüşüm Kutusuna gidecek)" : "";
        }
        CleanBtn.IsEnabled = !_busy && sel.Count > 0;
    }

    static bool Smart(CleanItem i) => i.Recommended && i.CanClean && (!i.NeedsAdmin || Sys.IsAdmin);

    void SelectSafe_Click(object sender, RoutedEventArgs e)
    {
        if (_result == null) return;
        var picked = _result.Items.Where(Smart).ToList();
        foreach (var i in picked) i.IsSelected = true;
        StatusText.Text = $"Akıllı seçim: {picked.Count} öğe, {Fmt.Size(picked.Sum(i => i.Size))}. Her birinin nedeni 'Neden' sütununda; istemediklerinizin işaretini kaldırabilirsiniz.";
    }

    // ---- background check and growth ----

    bool _monitorBusy;

    async void Monitor_Click(object sender, RoutedEventArgs e)
    {
        if (_monitorBusy) return;
        _monitorBusy = true;
        bool want = MonitorBox.IsChecked == true;
        bool ok = await Task.Run(() => want ? Scanning.Monitor.Enable() : Scanning.Monitor.Disable());
        if (!ok)
        {
            MonitorBox.IsChecked = !want;
            MessageBox.Show(this, "Görev Zamanlayıcı ayarı değiştirilemedi.", "Disk Doktor");
        }
        else
            StatusText.Text = want
                ? "Günlük otomatik kontrol açıldı: her gün 13:00'te arka planda kontrol edilir, gerekirse bildirim gelir."
                : "Günlük otomatik kontrol kapatıldı.";
        _monitorBusy = false;
    }

    void Growth_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not GrowthEntry g || _result == null) return;
        if (!g.IsFolder) { Go(Destination.Clean); return; }
        var node = Find(_result.Tree, g.Path);
        if (node != null) ShowInTree(node); else Go(Destination.Folders);
    }

    static DirNode Find(DirNode n, string path)
    {
        if (n.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase) && !n.IsFilesBucket) return n;
        foreach (var c in n.Children)
            if (!c.IsFilesBucket && (c.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase) || FsUtil.IsUnder(path, c.FullPath)))
                return Find(c, path);
        return null;
    }

    void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in Selected().ToList()) i.IsSelected = false;
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected().ToList();
        if (sel.Count == 0 || _busy) return;

        long permanent = sel.Where(i => i.Action is CleanAction.DeleteContents or CleanAction.DeletePath).Sum(i => i.Size);
        long recycle = sel.Where(i => i.Action == CleanAction.RecycleBin).Sum(i => i.Size);
        bool emptyBin = sel.Any(i => i.Action == CleanAction.EmptyRecycleBin);
        var commands = sel.Where(i => i.Action == CleanAction.Command).ToList();
        var needAdmin = sel.Where(i => i.NeedsAdmin && i.Action != CleanAction.Command).ToList();

        var msg = $"{sel.Count} öğe temizlenecek:\n\n";
        if (permanent > 0) msg += $"•  {Fmt.Size(permanent)} önbellek / derleme çıktısı KALICI silinecek (programlar yeniden oluşturur)\n";
        if (recycle > 0) msg += $"•  {Fmt.Size(recycle)} kişisel dosya Geri Dönüşüm Kutusuna taşınacak\n";
        if (emptyBin) msg += "•  Geri Dönüşüm Kutusu KALICI olarak boşaltılacak\n";
        foreach (var c in commands) msg += $"•  Açılacak: {c.Title}\n";
        if (needAdmin.Count > 0 && !Sys.IsAdmin)
            msg += $"\n{needAdmin.Count} öğe yönetici izni istiyor; uygulama yönetici olarak açılmadığı için bunlar kısmen temizlenebilir.\n";
        msg += "\nKullanımdaki dosyalar atlanır. Devam edilsin mi?";

        if (MessageBox.Show(this, msg, "Temizliği onayla", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        SetBusy(true);
        _cts = new CancellationTokenSource();
        var drives = _result.Drives.ToDictionary(d => d.Name, d => d.Free);
        long freedTotal = 0;
        try
        {
            int n = 0;
            foreach (var item in sel)
            {
                n++;
                StatusText.Text = $"Temizleniyor ({n}/{sel.Count}): {item.Title}";
                item.Status = "Temizleniyor…";
                var outcome = await Task.Run(() => Cleaner.Clean(item, _cts.Token));
                item.Status = outcome.Message;
                freedTotal += outcome.Freed;
                if (outcome.Freed > 0 && item.Action != CleanAction.Command) item.Size = Math.Max(0, item.Size - outcome.Freed);
                item.IsSelected = false;
            }
            var now = ScanEngine.Drives();
            long gained = now.Sum(d => drives.TryGetValue(d.Name, out var before) ? d.Free - before : 0);
            _result.Drives = now;
            _result.Tips = ScanEngine.Tips(_result);
            UpdateSummary();
            var snapshot = _result;
            _ = Task.Run(() =>
            {
                Insights.RecordFree(snapshot);
                ScanStore.Save(snapshot);
            });
            StatusText.Text = $"Temizlik bitti. Silinen/taşınan: {Fmt.Size(freedTotal)}  •  Sürücülerde kazanılan boş alan: {Fmt.Size(Math.Max(0, gained))}";
            MessageBox.Show(this,
                $"Temizlik tamamlandı.\n\nSilinen / çöpe taşınan: {Fmt.Size(freedTotal)}\nKazanılan boş alan: {Fmt.Size(Math.Max(0, gained))}" +
                (recycle > 0 ? "\n\nÇöpe taşınan dosyalar Geri Dönüşüm Kutusu boşaltılınca yer açar." : ""),
                "Disk Doktor", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Temizlik durduruldu.";
        }
        finally
        {
            SetBusy(false);
            UpdateSelection();
        }
    }

    // ---- other actions ----

    void Report_Click(object sender, RoutedEventArgs e)
    {
        if (_result == null) return;
        try
        {
            var path = ReportWriter.Write(_result);
            StatusText.Text = "Rapor kaydedildi: " + path;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Rapor kaydedilemedi: " + ex.Message, "Disk Doktor");
        }
    }

    void Admin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Sys.Launch(Environment.ProcessPath, "", elevate: true);
            Close();
        }
        catch (Win32Exception) { /* UAC declined */ }
    }

    void FolderTree_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FolderTree.SelectedItem is DirNode n) FsUtil.Reveal(n.FullPath);
        e.Handled = true;
    }

    void AppFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (AppGrid.ItemsSource is not ListCollectionView view) return;
        var q = AppFilter.Text.Trim();
        view.Filter = q.Length == 0 ? null : o => o is AppEntry a &&
            (a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || a.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase));
    }

    void AppLocation_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is AppEntry a) FsUtil.Reveal(a.Location);
    }

    void AppUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not AppEntry a) return;
        var where = a.Source switch
        {
            "Steam" => "Steam kaldırma penceresi açılacak.",
            "Epic" => "Epic Games kütüphanesi açılacak; oyunu oradan '…' > Kaldır ile silin.",
            _ => "Programın kendi kaldırıcısı açılacak."
        };
        if (MessageBox.Show(this, $"{a.Name} ({a.SizeText}) kaldırılsın mı?\n\n{where}\n\nKaldırma bitince 'Hızlı Yenile' ile listeyi güncelleyin.", "Uygulamayı kaldır",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { AppScanner.Uninstall(a); }
        catch (Exception ex) { MessageBox.Show(this, "Kaldırıcı başlatılamadı: " + ex.Message, "Disk Doktor"); }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _cts?.Cancel();
        base.OnClosing(e);
    }
}
