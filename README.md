<div align="center">

# 🩺 Disk Doktor

**Bilgisayarında ve telefonunda neyin yer kapladığını bul, gereksizleri güvenle temizle.**

Windows masaüstü uygulaması + Android uygulaması · Tamamen çevrimdışı · Önce tarar, sonra *sen* seçersin

![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?logo=windows&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)
![Android](https://img.shields.io/badge/Android-8.0%2B-3DDC84?logo=android&logoColor=white)
![Java](https://img.shields.io/badge/Java-17-ED8B00?logo=openjdk&logoColor=white)

</div>

---

Disk doldu, ama ne doldurdu? Disk Doktor sürücüyü baştan sona tarar, yer kaplayan klasörleri, uygulamaları,
önbellekleri, unutulmuş proje çıktılarını ve kopya dosyaları tek ekranda gösterir. **Tarama hiçbir şey silmez.**
Silinecek her öğeyi sen işaretlersin ve uygulama ne yapacağını söyleyip onayını ister.

## 🖥️ Windows uygulaması

<p align="center">
  <img src="docs/pc-temizlik.png" width="860" alt="Disk Doktor Windows - Temizlik ekranı">
</p>

| Sekme | Ne gösterir |
|---|---|
| **Özet** | Sürücü doluluğu, güvenle temizlenebilir toplam, öneriler, en büyük klasörler, son taramadan beri değişim |
| **Temizlik** | Windows geçici dosyaları, Windows Update artıkları, tarayıcı önbellekleri, NVIDIA/AMD shader önbellekleri, Steam/Epic, npm · Yarn · pnpm · pip · Gradle · NuGet · Maven, VS Code, JetBrains, Discord, Teams… |
| **Proje çıktıları** | `node_modules`, `bin/obj`, `build`, `.next`, `target`, `__pycache__`… (yalnızca yanında proje dosyası olanlar) |
| **İndirilenler ve kopyalar** | İndirilenler klasörü ve SHA-256 ile doğrulanmış birebir aynı kişisel dosyalar |
| **Büyük dosyalar** | 500 MB üstü dosyalar |
| **Klasörler** | Tüm sürücünün boyuta göre sıralı klasör ağacı |
| **Uygulamalar** | Kurulu programlar ve **Steam / Epic** oyunları; boyut, son oynanma tarihi, tek tıkla kaldırma |

**Her açılışta baştan taramaz**

- Son tarama kaydedilir; uygulama açıldığında sonuçlar **anında** gelir.
- Arka planda **hızlı yenileme** (yaklaşık 30 sn) önbellekleri, uygulamaları ve İndirilenler'i yeniden ölçer, o arada silinmiş dosyaları listeden çıkarır. Tam tarama birkaç dakika sürer ve sadece gerektiğinde yapılır; klasör ağacı 7 günden eskiyse uygulama bunu önerir.
- Özetteki kartlar, öneriler ve "En büyük klasörler" satırları tıklanabilir; ilgili sekmeye ya da klasör ağacında doğrudan o klasöre götürür.
- Bir kopya dosyanın asıl nüshası sonradan silinmişse, o "kopya" artık tek nüsha olduğu için listeden çıkar ve silinmez.

**Akıllı özellikler**

- **★ Akıllı seçim:** Silinmesi gerçekten mantıklı olanları seçer ve her satırda nedenini yazar ("Program kendisi yeniden oluşturur", "Proje 143 gündür değişmedi", "Program zaten kurulu: Ollama", "Birebir aynısı başka yerde duruyor"). Kişisel dosyalara dokunmaz.
- **Neler büyüdü?** Her tarama kaydedilir ve öncekiyle karşılaştırılır. Son taramadan beri en çok büyüyen klasörler ve önbellekler listelenir.
- **Dolma tahmini:** Boş alanın değişiminden "bu hızla ≈ 42 gün içinde dolacak" gibi bir tahmin yapılır. Temizliklerle açılan yer hesaba katılmaz.
- **Kullanılmayan uygulamalar:** Steam'in son oynanma tarihi, Windows'un açılış kaydı, yönetici modunda Prefetch/BAM ve uygulamanın kendi veri klasöründeki son değişiklik birleştirilir. 90 günden uzun süredir açılmayanlar işaretlenir.
- **İndirilenler analizi:** Kurulum dosyası kurulu programlarla eşleştirilir. Aynı programın eski sürümleri ve zaten açılmış arşivler bulunur.
- **Günlük otomatik kontrol (isteğe bağlı):** Windows Görev Zamanlayıcı her gün arka planda hızlı bir kontrol yapar. Disk %90'ı geçtiyse, 30 günden kısa sürede dolacaksa ya da bir şey 5 GB'tan fazla büyüdüyse bildirim gösterir. Hiçbir şey silmez.

**Her bilgisayarda çalışır, sadece bilinenlerle sınırlı değil**

- Bilinen araçların (npm, Gradle, NuGet, tarayıcılar, Steam…) kuralları sadece o araç kuruluysa devreye girer.
- Kuralda olmayan programlar için AppData ve kullanıcı klasöründeki `Cache`, `Code Cache`, `GPUCache`, `ShaderCache`, `Temp`, `Logs`, `Crashpad` gibi klasörler adlarından tanınır ve sahibi olan programın adıyla gösterilir. Electron/Chromium uygulamaları, oyun başlatıcılar ve Microsoft Store uygulamaları buna dahildir.
- Proje çıktıları 20'den fazla ekosistemde tanınır: Node, .NET, Gradle/Android, Maven, Cargo, Python, Flutter, Unity, Unreal, Godot, Elixir, Swift, Haskell, Zig, Terraform, CMake, Ruby, PHP… Bir klasör ancak yanında o ekosistemin proje dosyası varsa listelenir.
- Kendi kuralını eklemek için `%LOCALAPPDATA%\DiskDoktor\kurallar.json` dosyası oluşturman yeterli:

```json
[
  { "Title": "Oyun X önbelleği", "Paths": ["%LOCALAPPDATA%\\OyunX\\cache"], "Safety": "Safe" },
  { "Title": "Eski yedekler", "Paths": ["D:\\Yedek\\*.bak"], "Action": "RecycleBin" }
]
```

**Güvenlik kuralları**

- Önbellekler ve derleme çıktıları kalıcı silinir; bunları programlar kendileri yeniden oluşturur. Kullanımdaki dosyalar atlanır.
- Kişisel dosyalar **Geri Dönüşüm Kutusuna** gider, geri alınabilir.
- Windows, Program Files, Belgeler, Masaüstü gibi klasörlerin kendisi hiçbir koşulda silinmez. Bağlantı klasörleri (junction) takip edilmez.
- Sabit bağlantılar (hard link) bir kez sayılır. Mod yöneticileri gibi veriyi paylaşan kurulumlar iki kat görünmez.
- Docker diski, Google Drive önbelleği, Ollama modelleri gibi şeyler **silinmez**; nasıl küçültüleceği anlatılır.
- Her işlem `%LOCALAPPDATA%\DiskDoktor\temizlik.log` dosyasına yazılır.

**Rapor:** Tek dosyalık, telefonda da açılan bir HTML rapor kaydeder. Pencere açmadan da rapor alınabilir
(Görev Zamanlayıcı için ideal):

```bash
DiskDoktor.exe --rapor C:\ D:\raporlar\disk.html
```

## 📱 Android uygulaması

<p align="center">
  <img src="docs/android-ozet.png" width="200" alt="Depolama özeti">
  <img src="docs/android-gruplar.png" width="200" alt="Temizlenebilecekler">
  <img src="docs/android-onay.png" width="200" alt="Silme onayı">
  <img src="docs/android-uygulamalar.png" width="200" alt="Uygulamalar">
</p>

- **Ne yer kaplıyor?** Görsel, video, ses, belge, APK ve arşiv dağılımı
- **Önbellek ve çöp:** küçük resim önbellekleri, `.tmp`/`.log` dosyaları, çöp kutusunda bekleyen medya
- **Kopya dosyalar:** önce hızlı parmak izi, sonra tam MD5; orijinal (DCIM, Pictures…) her zaman korunur
- **Büyük dosyalar, İndirilenler, APK kurulum dosyaları, boş klasörler**
- **WhatsApp / Telegram medyası:** klasörlerin içi boşaltılır, sohbet geçmişine dokunulmaz
- **Uygulamalar:** uygulama + veri + önbellek boyutu ve **son kullanım tarihi**. Uzun süredir açılmayan uygulamaları bulmak kolaylaşır
- **Tüm uygulama önbelleklerini temizle** (Android 11+, sistemin kendi onayıyla)
- **HTML rapor:** `İndirilenler/Disk Doktor/`
- **Son tarama kaydedilir:** uygulama kapanıp açılınca sonuçlar hemen gelir; o arada silinen dosyalar listeden otomatik çıkar
- **Her uygulamanın medyası:** sadece WhatsApp/Telegram değil, `Android/media` altındaki tüm uygulamaların klasörleri, uygulama adıyla
- **Her yerdeki önbellekler:** paylaşılan depolamadaki `cache`, `temp`, `logs` klasörleri sahibinin adıyla
- **Kurulu APK tespiti:** APK'nın paket bilgisi okunur; uygulama zaten kuruluysa (aynı ya da daha yeni sürüm) gereksiz olarak önerilir
- **Kullanılmayan uygulamalar:** 90 günden uzun süredir açılmayan, en az 50 MB yer kaplayan uygulamalar
- **Neler büyüdü? ve dolma tahmini:** taramalar arası değişim ve "bu hızla ≈ N gün içinde dolar"
- **★ Önerilenleri seç:** her grupta, nedeni yazan akıllı seçim

Uygulama **internet izni istemez**. Gereken izinler: *Tüm dosyalara erişim* (tarama ve silme) ve *Kullanım erişimi*
(uygulama boyutları ve son kullanım için).

## 📦 Kurulum

Hazır dosyalar [**Releases**](../../releases) sayfasında:

| Dosya | Gereksinim |
|---|---|
| `DiskDoktor.exe` | Windows 10/11 x64, [.NET 8 Masaüstü Çalışma Zamanı](https://dotnet.microsoft.com/download/dotnet/8.0) |
| `DiskDoktor.apk` | Android 8.0+ |

APK'yı telefona kopyalayıp açabilir ya da USB hata ayıklama açıkken şu komutu kullanabilirsin:

```bash
adb install -r DiskDoktor.apk
```

## 🛠️ Kaynaktan derleme

```
disk-doktor/
├── pc/DiskDoktor/     C# · WPF · .NET 8
├── pc/tools/          ikon üretme betiği
└── android/           Java · Android SDK (minSdk 26, targetSdk 34), harici bağımlılık yok
```

**Windows**

```bash
dotnet publish pc/DiskDoktor -c Release -p:PublishSingleFile=true -o cikti
```

**Android** (JDK 17; `android/local.properties` içine `sdk.dir=...` yazın)

```bash
cd android
./gradlew assembleRelease
```

## ⚠️ Not

Silinen önbellekler programların bir sonraki açılışında yeniden oluşur; bu yüzden ilk açılışlar biraz yavaş olabilir.
Telefonda geri dönüşüm kutusu olmadığından oradaki silme işlemleri kalıcıdır. Uygulama her seferinde bunu açıkça sorar.
