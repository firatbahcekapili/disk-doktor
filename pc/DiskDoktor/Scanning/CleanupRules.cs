namespace DiskDoktor.Scanning;

record Rule(
    string Category,
    string Title,
    string Description,
    Safety Safety,
    string[] Patterns,
    CleanAction Action = CleanAction.DeleteContents,
    bool Admin = false,
    int MinAgeDays = 0);

// Known caches and leftovers. Every rule only lists folders whose content the owning program
// recreates by itself; anything that holds user data is reported as information only.
public static class CleanupRules
{
    const string Sys = "Windows ve sistem";
    const string Gfx = "Grafik ve oyun önbellekleri";
    const string Web = "Tarayıcı önbellekleri";
    const string Dev = "Geliştirici önbellekleri";
    const string Apps = "Uygulama önbellekleri";
    public const string Info = "Bilgi ve öneriler";

    static IEnumerable<Rule> Rules(string steam)
    {
        // Windows
        yield return new(Sys, "Geçici dosyalar (kullanıcı)", "%TEMP% içindeki 1 günden eski dosyalar. Kullanımdaki dosyalar atlanır.",
            Safety.Safe, new[] { @"%TEMP%" }, MinAgeDays: 1);
        yield return new(Sys, "Geçici dosyalar (Windows)", "C:\\Windows\\Temp içindeki 1 günden eski dosyalar.",
            Safety.Safe, new[] { @"%WINDIR%\Temp" }, Admin: true, MinAgeDays: 1);
        yield return new(Sys, "Windows Update indirmeleri", "Kurulmuş güncellemelerin indirme dosyaları. Gerekirse Windows tekrar indirir.",
            Safety.Safe, new[] { @"%WINDIR%\SoftwareDistribution\Download" }, Admin: true);
        yield return new(Sys, "Teslim İyileştirme önbelleği", "Güncellemelerin diğer bilgisayarlarla paylaşılan kopyaları.",
            Safety.Safe, new[] { @"%WINDIR%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache" }, Admin: true);
        yield return new(Sys, "Hata raporları ve çökme dökümleri", "Windows Hata Raporlama arşivi ve uygulama çökme dökümleri.",
            Safety.Safe, new[]
            {
                @"%ProgramData%\Microsoft\Windows\WER\ReportArchive", @"%ProgramData%\Microsoft\Windows\WER\ReportQueue",
                @"%LOCALAPPDATA%\CrashDumps", @"%LOCALAPPDATA%\Microsoft\Windows\WER"
            });
        yield return new(Sys, "Sistem bellek dökümleri", "Mavi ekran sonrası oluşan döküm dosyaları.",
            Safety.Safe, new[] { @"%WINDIR%\Minidump", @"%WINDIR%\LiveKernelReports" }, Admin: true);
        yield return new(Sys, "Sistem bellek dökümü (MEMORY.DMP)", "Son çökmenin tam bellek dökümü.",
            Safety.Safe, new[] { @"%WINDIR%\MEMORY.DMP" }, CleanAction.DeletePath, Admin: true);

        // Graphics and games
        yield return new(Gfx, "NVIDIA shader önbelleği", "Oyunlar ilk açılışta biraz takılabilir, sonra yeniden oluşur.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\NVIDIA\DXCache", @"%LOCALAPPDATA%\NVIDIA\GLCache", @"%LOCALAPPDATA%Low\NVIDIA\PerDriverVersion\DXCache" });
        yield return new(Gfx, "AMD shader önbelleği", "Oyunlar ilk açılışta biraz takılabilir, sonra yeniden oluşur.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\AMD\DxCache", @"%LOCALAPPDATA%\AMD\DxcCache", @"%LOCALAPPDATA%\AMD\GLCache", @"%LOCALAPPDATA%\AMD\VkCache" });
        yield return new(Gfx, "DirectX shader önbelleği", "Windows'un DirectX shader önbelleği.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\D3DSCache" });
        yield return new(Gfx, "NVIDIA uygulaması güncelleme kalıntıları", "Kurulmuş sürücü ve uygulama güncellemelerinin indirme paketleri.",
            Safety.Safe, new[]
            {
                @"%ProgramData%\NVIDIA Corporation\NVIDIA app\UpdateFramework\ota-artifacts",
                @"%ProgramData%\NVIDIA Corporation\Downloader"
            }, Admin: true);
        yield return new(Gfx, "NVIDIA kurulum dosyaları", "Sürücü kurulumundan kalan açılmış paketler.",
            Safety.Safe, new[] { @"%SystemDrive%\NVIDIA" }, Admin: true);
        if (steam != null)
        {
            yield return new(Gfx, "Steam shader önbelleği", "Steam oyun açılışında yeniden indirir veya derler.",
                Safety.Safe, new[] { steam + @"\steamapps\shadercache" });
            yield return new(Gfx, "Steam web önbelleği ve kayıtları", "Mağaza/arayüz önbelleği, çökme dökümleri ve kayıt dosyaları.",
                Safety.Safe, new[] { steam + @"\appcache\httpcache", steam + @"\dumps", steam + @"\logs", @"%LOCALAPPDATA%\Steam\htmlcache" });
        }
        yield return new(Gfx, "Epic Games Launcher önbelleği", "Launcher web önbelleği ve kayıtları.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache*", @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\Logs" });

        // Browsers
        foreach (var (name, root) in new[]
                 {
                     ("Google Chrome", @"%LOCALAPPDATA%\Google\Chrome\User Data"),
                     ("Microsoft Edge", @"%LOCALAPPDATA%\Microsoft\Edge\User Data"),
                     ("Brave", @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data"),
                     ("Vivaldi", @"%LOCALAPPDATA%\Vivaldi\User Data"),
                 })
            yield return new(Web, name + " önbelleği", "Tüm profillerin önbelleği. Oturumlar, şifreler ve geçmiş silinmez. En iyi sonuç için tarayıcıyı kapatın.",
                Safety.Safe, new[]
                {
                    root + @"\*\Cache", root + @"\*\Code Cache", root + @"\*\GPUCache",
                    root + @"\ShaderCache", root + @"\GrShaderCache", root + @"\component_crx_cache"
                });
        yield return new(Web, "Opera önbelleği", "Önbellek dosyaları. Oturumlar ve geçmiş silinmez.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\Opera Software\*\Cache", @"%APPDATA%\Opera Software\*\Cache", @"%APPDATA%\Opera Software\*\Code Cache" });
        yield return new(Web, "Firefox önbelleği", "Önbellek dosyaları. Oturumlar ve geçmiş silinmez.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2" });

        // Developer caches
        yield return new(Dev, "npm önbelleği", "İndirilmiş paket önbelleği. Sonraki npm install biraz daha uzun sürer.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\npm-cache" });
        yield return new(Dev, "Yarn önbelleği", "İndirilmiş paket önbelleği. Sonraki yarn install biraz daha uzun sürer.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\Yarn\Cache" });
        yield return new(Dev, "pnpm deposu", "pnpm paket deposu. Projeler tekrar kurulduğunda indirilir.",
            Safety.Caution, new[] { @"%LOCALAPPDATA%\pnpm\store", @"%LOCALAPPDATA%\pnpm-cache" });
        yield return new(Dev, "pip önbelleği", "Python paket indirme önbelleği.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\pip\cache" });
        yield return new(Dev, "Gradle önbelleği", "Android Studio / Gradle'ı kapatın. Sonraki derleme bağımlılıkları yeniden indirir (uzun sürer).",
            Safety.Caution, new[] { @"%USERPROFILE%\.gradle\caches" });
        yield return new(Dev, "Gradle sürüm paketleri", "İndirilmiş Gradle dağıtımları. Projeler gerekeni yeniden indirir.",
            Safety.Caution, new[] { @"%USERPROFILE%\.gradle\wrapper\dists" });
        yield return new(Dev, "Gradle daemon kayıtları", "Gradle arka plan işlem kayıtları.",
            Safety.Safe, new[] { @"%USERPROFILE%\.gradle\daemon" });
        yield return new(Dev, "NuGet paketleri", ".NET projeleri sonraki derlemede paketleri yeniden indirir.",
            Safety.Caution, new[] { @"%USERPROFILE%\.nuget\packages" });
        yield return new(Dev, "NuGet HTTP önbelleği", "NuGet indirme önbelleği.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\NuGet\v3-cache", @"%LOCALAPPDATA%\NuGet\plugins-cache" });
        yield return new(Dev, "Maven deposu", "Java projeleri bağımlılıkları yeniden indirir.",
            Safety.Caution, new[] { @"%USERPROFILE%\.m2\repository" });
        yield return new(Dev, "NetBeans önbelleği", "NetBeans dizin ve Maven indeks önbelleği. Açılışta yeniden oluşturulur.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\NetBeans\Cache" });
        yield return new(Dev, "JetBrains / Android Studio önbellekleri", "IDE dizin önbellekleri. Açılışta yeniden indekslenir.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\JetBrains\*\caches", @"%LOCALAPPDATA%\Google\AndroidStudio*\caches" });
        yield return new(Dev, "VS Code önbellekleri", "VS Code önbellekleri ve eklenti kurulum paketleri.",
            Safety.Safe, new[]
            {
                @"%APPDATA%\Code\Cache", @"%APPDATA%\Code\CachedData", @"%APPDATA%\Code\CachedExtensionVSIXs",
                @"%APPDATA%\Code\Code Cache", @"%APPDATA%\Code\GPUCache", @"%APPDATA%\Code\logs"
            });
        yield return new(Dev, "Playwright tarayıcıları", "Test tarayıcıları. Playwright testleri ilk çalışmada yeniden indirir.",
            Safety.Caution, new[] { @"%LOCALAPPDATA%\ms-playwright", @"%USERPROFILE%\.cache\ms-playwright" });
        yield return new(Dev, "Puppeteer / Electron önbellekleri", "İndirilmiş Chromium ve Electron paketleri.",
            Safety.Safe, new[] { @"%USERPROFILE%\.cache\puppeteer", @"%LOCALAPPDATA%\electron\Cache", @"%LOCALAPPDATA%\electron-builder\Cache" });
        yield return new(Dev, "XAMPP geçici dosyaları", "PHP oturum ve yükleme geçici dosyaları.",
            Safety.Safe, new[] { @"%SystemDrive%\xampp\tmp" });
        yield return new(Dev, "Android emülatör anlık görüntüleri", "Hızlı açılış anlık görüntüleri. Emülatör bir kez normal (soğuk) açılır.",
            Safety.Safe, new[] { @"%USERPROFILE%\.android\avd\*.avd\snapshots" });

        // Applications
        yield return new(Apps, "Discord önbelleği", "Resim ve arayüz önbelleği. Mesajlar etkilenmez.",
            Safety.Safe, new[] { @"%APPDATA%\discord\Cache", @"%APPDATA%\discord\Code Cache", @"%APPDATA%\discord\GPUCache" });
        yield return new(Apps, "Spotify önbelleği", "Çalınan şarkıların önbelleği. İndirilen (çevrimdışı) şarkılar ayrı tutulur.",
            Safety.Safe, new[] { @"%LOCALAPPDATA%\Spotify\Data" });
        yield return new(Apps, "Microsoft Teams önbelleği", "Teams önbelleği. Teams'i kapatın.",
            Safety.Safe, new[] { @"%APPDATA%\Microsoft\Teams\Cache", @"%APPDATA%\Microsoft\Teams\Service Worker\CacheStorage", @"%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache" });
        yield return new(Apps, "Adobe medya önbelleği", "Premiere / After Effects medya önbellek dosyaları.",
            Safety.Safe, new[] { @"%APPDATA%\Adobe\Common\Media Cache Files", @"%APPDATA%\Adobe\Common\Media Cache" });
    }

    static IEnumerable<Rule> InfoRules()
    {
        yield return new(Info, "Docker sanal diski", "Docker Desktop > Troubleshoot > Clean / Purge data veya 'docker system prune -a' ile küçültün.",
            Safety.Info, new[] { @"%LOCALAPPDATA%\Docker\wsl" }, CleanAction.None);
        yield return new(Info, "WSL Linux dağıtımları", "Kullanmadığınız dağıtımı 'wsl --unregister <ad>' ile kaldırabilirsiniz (içindeki her şey silinir).",
            Safety.Info, new[] { @"%LOCALAPPDATA%\Packages\*CanonicalGroup*\LocalState", @"%LOCALAPPDATA%\wsl" }, CleanAction.None);
        yield return new(Info, "Ollama modelleri", "Kullanmadığınız modelleri 'ollama list' ile görüp 'ollama rm <model>' ile kaldırın.",
            Safety.Info, new[] { @"%USERPROFILE%\.ollama\models" }, CleanAction.None);
        yield return new(Info, "Google Drive önbelleği", "Drive ayarlarında 'Dosyaları yansıt' yerine 'Akış' modunu seçin. Klasörü elle silmeyin.",
            Safety.Info, new[] { @"%LOCALAPPDATA%\Google\DriveFS" }, CleanAction.None);
        yield return new(Info, "Android emülatörleri", "Android Studio > Device Manager'dan kullanmadığınız sanal cihazları silin.",
            Safety.Info, new[] { @"%USERPROFILE%\.android\avd" }, CleanAction.None);
        yield return new(Info, "Android SDK sistem imajları", "Android Studio > SDK Manager'dan kullanmadığınız imajları kaldırın.",
            Safety.Info, new[] { @"%LOCALAPPDATA%\Android\Sdk\system-images" }, CleanAction.None);
        yield return new(Info, "NVIDIA Broadcast yapay zeka modelleri", "NVIDIA Broadcast'i kullanmıyorsanız Uygulamalar sekmesinden kaldırın; modeller onunla gider.",
            Safety.Info, new[] { @"%ProgramData%\NVIDIA\NGX\models\nvbcast*" }, CleanAction.None);
        yield return new(Info, "Önceki Windows kurulumu (Windows.old)", "Ayarlar > Sistem > Depolama > Geçici dosyalar > 'Önceki Windows yüklemeleri' ile silin.",
            Safety.Info, new[] { @"%SystemDrive%\Windows.old" }, CleanAction.None);
    }

    public static List<CleanItem> Build(string steam, CancellationToken ct, Action<string> status)
    {
        var items = new List<CleanItem>();
        var covered = new List<string>();
        foreach (var rule in Rules(steam).Concat(InfoRules()).Concat(UserRules.Load()))
        {
            ct.ThrowIfCancellationRequested();
            status(rule.Title);
            var paths = rule.Patterns.SelectMany(FsUtil.Expand)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p => !FsUtil.IsProtected(p))
                .ToList();
            covered.AddRange(paths);
            if (paths.Count == 0) continue;
            long size = paths.Sum(p => FsUtil.Size(p, rule.MinAgeDays, ct));
            if (size < 1L << 20) continue;
            bool regenerable = rule.Safety == Safety.Safe && rule.Action is CleanAction.DeleteContents or CleanAction.DeletePath;
            items.Add(new CleanItem
            {
                Category = rule.Category,
                Title = rule.Title,
                Description = rule.Description,
                Safety = rule.Safety,
                Action = rule.Action,
                NeedsAdmin = rule.Admin,
                MinAgeDays = rule.MinAgeDays,
                Paths = paths,
                Size = size,
                Recommended = regenerable,
                Reason = regenerable ? "Program kendisi yeniden oluşturur"
                    : rule.Safety == Safety.Caution && rule.Action != CleanAction.None ? "Silinirse yeniden indirilir; gerekiyorsa seçin" : "",
            });
        }

        // Caches of programs no rule knows about, found by folder name.
        status("Diğer uygulamaların önbellekleri aranıyor");
        covered.Add(Environment.ExpandEnvironmentVariables("%TEMP%"));
        items.AddRange(CacheDiscovery.Find(covered, ct, status));

        long bin = Native.RecycleBinSize();
        if (bin > 0)
            items.Add(new CleanItem
            {
                Category = Sys, Title = "Geri Dönüşüm Kutusu",
                Description = "Çöpteki dosyalar kalıcı olarak silinir. Önce içine göz atın.",
                Safety = Safety.Caution, Action = CleanAction.EmptyRecycleBin, Size = bin,
            });

        items.AddRange(SystemFiles());
        return items;
    }

    // pagefile / hiberfil / component store: changed through Windows' own tools.
    static IEnumerable<CleanItem> SystemFiles()
    {
        long ram = DiskDoktor.Sys.PhysicalMemory;
        var root = new DirectoryInfo(FsUtil.SystemDrive);
        long Len(string name)
        {
            try { return root.EnumerateFiles(name, FsUtil.Flat).FirstOrDefault()?.Length ?? 0; } catch { return 0; }
        }

        long page = Len("pagefile.sys");
        if (page > ram * 3 / 2 && page > 8L << 30)
            yield return new CleanItem
            {
                Category = Info, Title = "Sanal bellek dosyası (pagefile.sys) çok büyük",
                Description = $"{Fmt.Size(ram)} RAM için {Fmt.Size(Math.Max(ram, 16L << 30))} civarı yeterli. Açılan pencerede Gelişmiş > Sanal bellek > Değiştir ile sabit boyut verin.",
                Safety = Safety.Caution, Action = CleanAction.Command, Size = page - Math.Max(ram, 16L << 30),
                Paths = { Path.Combine(FsUtil.SystemDrive, "pagefile.sys") },
                CommandFile = "SystemPropertiesPerformance.exe",
            };

        long hib = Len("hiberfil.sys");
        if (hib > 1L << 30)
            yield return new CleanItem
            {
                Category = Info, Title = "Hazırda bekletme dosyası (hiberfil.sys)",
                Description = "Hazırda bekletmeyi kapatır ('powercfg /h off'). Hızlı Başlangıç da kapanır, açılış birkaç saniye uzayabilir.",
                Safety = Safety.Caution, Action = CleanAction.Command, NeedsAdmin = true, Size = hib,
                Paths = { Path.Combine(FsUtil.SystemDrive, "hiberfil.sys") },
                CommandFile = "powercfg.exe", CommandArgs = "/h off",
            };

        yield return new CleanItem
        {
            Category = Sys, Title = "Windows bileşen deposu temizliği (DISM)",
            Description = "Eski Windows güncelleme bileşenlerini kaldırır. Birkaç dakika sürer, açılan pencerede ilerlemeyi görürsünüz.",
            Safety = Safety.Safe, Action = CleanAction.Command, NeedsAdmin = true, SizeUnknown = true,
            CommandFile = "cmd.exe", CommandArgs = "/k Dism.exe /Online /Cleanup-Image /StartComponentCleanup",
        };
    }
}
