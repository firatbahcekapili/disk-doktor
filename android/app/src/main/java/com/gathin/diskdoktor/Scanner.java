package com.gathin.diskdoktor;

import android.app.usage.StorageStatsManager;
import android.content.Context;
import android.os.Environment;
import android.os.StatFs;
import android.os.storage.StorageManager;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.RandomAccessFile;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

/** Walks shared storage once and sorts what it finds into groups. Never deletes anything. */
final class Scanner {

    interface Progress {
        void update(String text);
    }

    static final String JUNK = "junk", DUPLICATES = "dup", BIG = "big", DOWNLOADS = "downloads",
            APKS = "apk", MESSAGING = "messaging", EMPTY = "empty", FOLDERS = "folders";

    private static final long BIG_FILE = 50L << 20;
    private static final long DUP_MIN = 1L << 20;
    private static final long BIG_FOLDER = 50L << 20;

    private static final Set<String> IMAGES = set("jpg", "jpeg", "png", "gif", "webp", "heic", "heif", "bmp", "dng", "raw");
    private static final Set<String> VIDEOS = set("mp4", "mkv", "avi", "mov", "3gp", "webm", "m4v", "ts", "flv", "wmv");
    private static final Set<String> AUDIO = set("mp3", "m4a", "aac", "wav", "flac", "ogg", "opus", "amr", "wma");
    private static final Set<String> DOCS = set("pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "epub", "odt", "csv");
    private static final Set<String> ARCHIVES = set("zip", "rar", "7z", "tar", "gz", "tgz", "xz", "bz2", "iso", "img");
    private static final Set<String> JUNK_EXT = set("tmp", "temp", "log", "dmp");

    /** Folders directly under the storage root that must never be removed themselves. */
    private static final Set<String> STANDARD_DIRS = set("android", "dcim", "download", "downloads", "pictures", "movies",
            "music", "documents", "alarms", "notifications", "podcasts", "ringtones", "recordings", "audiobooks", "screenshots");

    private final Context context;
    private final Progress progress;
    private volatile boolean cancelled;

    private final File root = Environment.getExternalStorageDirectory();
    private final ScanResult result = new ScanResult();
    private final List<ScanResult.FileItem> bigFiles = new ArrayList<>();
    private final List<ScanResult.FileItem> apks = new ArrayList<>();
    private final List<ScanResult.FileItem> junk = new ArrayList<>();
    private final List<ScanResult.FileItem> empty = new ArrayList<>();
    private final List<ScanResult.FileItem> folders = new ArrayList<>();
    private final List<File> dupCandidates = new ArrayList<>();
    private long lastReport;

    Scanner(Context context, Progress progress) {
        this.context = context;
        this.progress = progress;
    }

    void cancel() {
        cancelled = true;
    }

    static boolean isStandardDir(File f) {
        File storage = Environment.getExternalStorageDirectory();
        File parent = f.getParentFile();
        return f.equals(storage) || (parent != null && parent.equals(storage)
                && STANDARD_DIRS.contains(f.getName().toLowerCase(Locale.ROOT)));
    }

    ScanResult run() {
        long start = System.currentTimeMillis();
        result.time = start;
        readTotals();
        for (String c : new String[]{"Görseller", "Videolar", "Ses", "Belgeler", "APK", "Arşivler", "Diğer"})
            result.categories.put(c, 0L);

        progress.update("Dosyalar taranıyor…");
        walk(root, 0);
        if (cancelled) return null;

        ScanResult.Group g;

        g = add(JUNK, "Önbellek ve çöp", "Küçük resim önbellekleri, geçici dosyalar ve kayıt dosyaları, çöp kutusunda bekleyen medya. Telefon gerekeni yeniden oluşturur.", true);
        g.items.addAll(sorted(junk));

        progress.update("Kopya dosyalar karşılaştırılıyor…");
        g = add(DUPLICATES, "Kopya dosyalar", "Birebir aynı dosyalar. Her birinin bir kopyası korunur, fazlaları listelenir.", true);
        g.items.addAll(findDuplicates());
        if (cancelled) return null;

        g = add(BIG, "Büyük dosyalar", "50 MB üstü dosyalar, büyükten küçüğe.", true);
        g.items.addAll(sorted(bigFiles));

        g = add(DOWNLOADS, "İndirilenler", "İndirilenler klasöründeki dosyalar. Eski kurulum dosyaları ve arşivler çoğu zaman gereksizdir.", true);
        g.items.addAll(downloads());

        g = add(APKS, "APK kurulum dosyaları", "Uygulama yükleme dosyaları. Uygulama kuruluysa APK'ya ihtiyaç yoktur.", true);
        g.items.addAll(sorted(apks));

        progress.update("Mesajlaşma uygulamaları inceleniyor…");
        g = add(MESSAGING, "WhatsApp / Telegram medyası", "Sohbetlerde gelen fotoğraf, video, ses ve belgeler. Klasörün içi boşaltılır; sohbet geçmişi silinmez.", true);
        g.items.addAll(messaging());

        g = add(EMPTY, "Boş klasörler", "İçinde hiç dosya olmayan klasörler.", true);
        g.items.addAll(empty);

        g = add(FOLDERS, "Büyük klasörler", "En çok yer kaplayan klasörler (yalnızca bilgi).", false);
        g.items.addAll(sorted(folders));

        result.durationMs = System.currentTimeMillis() - start;
        return result;
    }

    private void readTotals() {
        try {
            StorageStatsManager ssm = (StorageStatsManager) context.getSystemService(Context.STORAGE_STATS_SERVICE);
            result.totalBytes = ssm.getTotalBytes(StorageManager.UUID_DEFAULT);
            result.freeBytes = ssm.getFreeBytes(StorageManager.UUID_DEFAULT);
        } catch (Exception e) {
            StatFs fs = new StatFs(Environment.getDataDirectory().getPath());
            result.totalBytes = fs.getTotalBytes();
            result.freeBytes = fs.getAvailableBytes();
        }
    }

    private ScanResult.Group add(String key, String title, String description, boolean deletable) {
        ScanResult.Group g = new ScanResult.Group(key, title, description, deletable);
        result.groups.add(g);
        return g;
    }

    /** Returns the size of {@code dir}; records files and folders of interest on the way. */
    private long walk(File dir, int depth) {
        if (cancelled) return 0;
        File[] children = dir.listFiles();
        if (children == null) return 0; // Android/data, Android/obb and other private folders
        long total = 0;
        boolean hasFile = false;
        for (File f : children) {
            if (cancelled) return total;
            if (Files.isSymbolicLink(f.toPath())) continue;
            String name = f.getName();
            if (f.isDirectory()) {
                if (name.equals(".thumbnails")) {
                    long s = sizeOf(f);
                    total += s;
                    if (s > 0) {
                        hasFile = true;
                        junk.add(item(f, "Küçük resim önbelleği", s, true, rel(f)));
                    }
                    continue;
                }
                long s = walk(f, depth + 1);
                total += s;
                if (s > 0) hasFile = true;
                if (depth <= 2 && s >= BIG_FOLDER) folders.add(item(f, rel(f), s, false, ""));
                continue;
            }
            hasFile = true;
            long len = f.length();
            total += len;
            result.scannedFiles++;
            result.scannedBytes += len;
            String ext = ext(name);
            String category = category(ext);
            result.categories.put(category, result.categories.get(category) + len);

            if (name.startsWith(".trashed-")) {
                junk.add(item(f, "Çöpteki medya: " + name.replaceFirst("^\\.trashed-\\d+-", ""), len, false, rel(f.getParentFile())));
            } else if (JUNK_EXT.contains(ext)) {
                junk.add(item(f, name, len, false, rel(f.getParentFile())));
            } else if (ext.equals("apk") || ext.equals("xapk") || ext.equals("apks")) {
                apks.add(item(f, name, len, false, Fmt.ago(f.lastModified()) + " • " + rel(f.getParentFile())));
            }
            if (len >= BIG_FILE)
                bigFiles.add(item(f, name, len, false, Fmt.date(f.lastModified()) + " • " + rel(f.getParentFile())));
            if (len >= DUP_MIN && !category.equals("Diğer")) dupCandidates.add(f);
        }
        if (!hasFile && depth > 0 && !isStandardDir(dir) && children.length == 0)
            empty.add(item(dir, rel(dir), 0, false, Fmt.date(dir.lastModified())));

        long now = System.currentTimeMillis();
        if (now - lastReport > 250) {
            lastReport = now;
            progress.update(String.format(Locale.ROOT, "%,d dosya • %s\n%s", result.scannedFiles, Fmt.size(result.scannedBytes), rel(dir)));
        }
        return total;
    }

    private List<ScanResult.FileItem> downloads() {
        List<ScanResult.FileItem> list = new ArrayList<>();
        File dir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
        File[] files = dir.listFiles();
        if (files == null) return list;
        for (File f : files) {
            long s = f.isDirectory() ? sizeOf(f) : f.length();
            if (s < 256 * 1024) continue;
            String kind = f.isDirectory() ? "Klasör" : kind(ext(f.getName()));
            list.add(item(f, f.getName(), s, false, kind + " • " + Fmt.ago(f.lastModified())));
        }
        return sorted(list);
    }

    private List<ScanResult.FileItem> messaging() {
        List<ScanResult.FileItem> list = new ArrayList<>();
        String[][] bases = {
                {"WhatsApp", "Android/media/com.whatsapp/WhatsApp/Media"},
                {"WhatsApp", "WhatsApp/Media"},
                {"WhatsApp Business", "Android/media/com.whatsapp.w4b/WhatsApp Business/Media"},
                {"Telegram", "Android/media/org.telegram.messenger/Telegram"},
                {"Telegram", "Telegram"},
        };
        for (String[] b : bases) {
            File base = new File(root, b[1]);
            File[] subs = base.listFiles();
            if (subs == null) continue;
            for (File s : subs) {
                if (!s.isDirectory()) continue;
                // "Sent" and "Private" inside each media folder are reported with their parent.
                long size = sizeOf(s);
                if (size < 1L << 20) continue;
                String label = s.getName().equals(".Statuses") ? "Durum (Status) videoları" : s.getName();
                ScanResult.FileItem i = item(s, b[0] + " • " + label, size, true, rel(s));
                list.add(i);
            }
        }
        return sorted(list);
    }

    private List<ScanResult.FileItem> findDuplicates() {
        List<ScanResult.FileItem> out = new ArrayList<>();
        Map<Long, List<File>> bySize = new HashMap<>();
        for (File f : dupCandidates) bySize.computeIfAbsent(f.length(), k -> new ArrayList<>()).add(f);
        int done = 0;
        for (List<File> same : bySize.values()) {
            if (cancelled) return out;
            if (same.size() < 2) continue;
            // Cheap fingerprint first (head + tail), then a full hash for files that still match.
            Map<String, List<File>> byQuick = new HashMap<>();
            for (File f : same) {
                String q = hash(f, true);
                if (q != null) byQuick.computeIfAbsent(q, k -> new ArrayList<>()).add(f);
            }
            for (List<File> candidates : byQuick.values()) {
                if (candidates.size() < 2) continue;
                Map<String, List<File>> byFull = new HashMap<>();
                for (File f : candidates) {
                    progress.update("Kopyalar karşılaştırılıyor…\n" + f.getName());
                    String h = hash(f, false);
                    if (h != null) byFull.computeIfAbsent(h, k -> new ArrayList<>()).add(f);
                }
                for (List<File> dups : byFull.values()) {
                    if (dups.size() < 2) continue;
                    dups.sort(Comparator.comparingInt(Scanner::keepRank).thenComparingLong(File::lastModified));
                    File keep = dups.get(0);
                    for (int i = 1; i < dups.size(); i++) {
                        File d = dups.get(i);
                        ScanResult.FileItem dup = item(d, d.getName(), d.length(), false, "Aynısı: " + rel(keep) + "\nBu kopya: " + rel(d.getParentFile()));
                        dup.keepPath = keep.getAbsolutePath();
                        out.add(dup);
                    }
                }
            }
            done++;
        }
        return sorted(out);
    }

    /** Lower is a better place to keep the original. */
    private static int keepRank(File f) {
        String p = f.getAbsolutePath().toLowerCase(Locale.ROOT);
        if (p.contains("/dcim/") || p.contains("/pictures/") || p.contains("/movies/") || p.contains("/music/") || p.contains("/documents/")) return 0;
        if (p.contains("/download")) return 3;
        if (p.contains("whatsapp") || p.contains("telegram")) return 2;
        return 1;
    }

    private String hash(File f, boolean quick) {
        try {
            MessageDigest md = MessageDigest.getInstance("MD5");
            byte[] buf = new byte[256 * 1024];
            if (quick) {
                try (RandomAccessFile raf = new RandomAccessFile(f, "r")) {
                    long len = raf.length();
                    int n = raf.read(buf, 0, (int) Math.min(65536, len));
                    if (n > 0) md.update(buf, 0, n);
                    if (len > 131072) {
                        raf.seek(len - 65536);
                        n = raf.read(buf, 0, 65536);
                        if (n > 0) md.update(buf, 0, n);
                    }
                }
            } else {
                try (InputStream in = new FileInputStream(f)) {
                    int n;
                    while ((n = in.read(buf)) > 0) {
                        if (cancelled) return null;
                        md.update(buf, 0, n);
                    }
                }
            }
            StringBuilder sb = new StringBuilder();
            for (byte b : md.digest()) sb.append(String.format("%02x", b));
            return sb.toString();
        } catch (Exception e) {
            return null;
        }
    }

    static long sizeOf(File f) {
        if (f.isFile()) return f.length();
        File[] kids = f.listFiles();
        if (kids == null) return 0;
        long s = 0;
        for (File k : kids) {
            try {
                if (Files.isSymbolicLink(k.toPath())) continue;
            } catch (Exception ignored) {
            }
            s += k.isDirectory() ? sizeOf(k) : k.length();
        }
        return s;
    }

    private ScanResult.FileItem item(File f, String title, long size, boolean contentsOnly, String subtitle) {
        ScanResult.FileItem i = new ScanResult.FileItem(f.getAbsolutePath(), title, size, f.lastModified(), f.isDirectory(), contentsOnly);
        i.subtitle = subtitle;
        return i;
    }

    private String rel(File f) {
        if (f == null) return "";
        String p = f.getAbsolutePath();
        String r = root.getAbsolutePath();
        return p.startsWith(r) ? (p.length() == r.length() ? "/" : p.substring(r.length() + 1)) : p;
    }

    private static List<ScanResult.FileItem> sorted(List<ScanResult.FileItem> list) {
        list.sort((a, b) -> Long.compare(b.size, a.size));
        return list;
    }

    private static String ext(String name) {
        int dot = name.lastIndexOf('.');
        return dot < 0 ? "" : name.substring(dot + 1).toLowerCase(Locale.ROOT);
    }

    private static String category(String ext) {
        if (IMAGES.contains(ext)) return "Görseller";
        if (VIDEOS.contains(ext)) return "Videolar";
        if (AUDIO.contains(ext)) return "Ses";
        if (DOCS.contains(ext)) return "Belgeler";
        if (ext.equals("apk") || ext.equals("xapk") || ext.equals("apks")) return "APK";
        if (ARCHIVES.contains(ext)) return "Arşivler";
        return "Diğer";
    }

    private static String kind(String ext) {
        switch (category(ext)) {
            case "APK": return "Kurulum dosyası";
            case "Arşivler": return "Arşiv";
            case "Videolar": return "Video";
            case "Görseller": return "Görsel";
            case "Ses": return "Ses";
            case "Belgeler": return "Belge";
            default: return "Dosya";
        }
    }

    private static Set<String> set(String... v) {
        return new HashSet<>(Arrays.asList(v));
    }
}
