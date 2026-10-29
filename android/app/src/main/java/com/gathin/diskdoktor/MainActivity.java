package com.gathin.diskdoktor;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.app.usage.StorageStatsManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.StatFs;
import android.os.storage.StorageManager;
import android.provider.Settings;
import android.view.LayoutInflater;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;
import android.widget.Toast;

import java.io.File;
import java.util.Map;

public class MainActivity extends Activity {

    private static final int REQ_LEGACY_PERMISSION = 1;
    private static final int REQ_CLEAR_CACHE = 2;

    private Button scanButton, reportButton, clearCacheButton;
    private TextView progressText;
    private Scanner scanner;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.activity_main);
        scanButton = findViewById(R.id.scanButton);
        reportButton = findViewById(R.id.reportButton);
        clearCacheButton = findViewById(R.id.clearCacheButton);
        progressText = findViewById(R.id.progressText);

        findViewById(R.id.permissionButton).setOnClickListener(v -> requestStorage());
        scanButton.setOnClickListener(v -> {
            if (scanner != null) scanner.cancel();
            else startScan();
        });
        reportButton.setOnClickListener(v -> saveReport());

        // Android 11+ can ask the system to clear every app's cache in one go.
        clearCacheButton.setVisibility(Build.VERSION.SDK_INT >= 30 ? View.VISIBLE : View.GONE);
        clearCacheButton.setOnClickListener(v -> clearAllCaches());

        LinearLayout appsRow = findViewById(R.id.appsRow);
        View row = LayoutInflater.from(this).inflate(R.layout.row_group, appsRow, false);
        ((TextView) row.findViewById(R.id.title)).setText("Uygulamaları boyuta göre listele");
        ((TextView) row.findViewById(R.id.subtitle)).setText("Uygulama, veri ve önbellek boyutu • son kullanım tarihi");
        ((TextView) row.findViewById(R.id.size)).setText("");
        row.setOnClickListener(v -> startActivity(new Intent(this, AppsActivity.class)));
        appsRow.addView(row);

        View unused = LayoutInflater.from(this).inflate(R.layout.row_group, appsRow, false);
        ((TextView) unused.findViewById(R.id.title)).setText("Kullanılmayan uygulamalar");
        ((TextView) unused.findViewById(R.id.subtitle)).setText(AppsActivity.UNUSED_DAYS + " günden uzun süredir açılmayan uygulamalar");
        ((TextView) unused.findViewById(R.id.size)).setText("");
        unused.setOnClickListener(v -> startActivity(new Intent(this, AppsActivity.class).putExtra(AppsActivity.EXTRA_UNUSED, true)));
        appsRow.addView(unused);
    }

    @Override
    protected void onResume() {
        super.onResume();
        findViewById(R.id.permissionCard).setVisibility(hasStorage() ? View.GONE : View.VISIBLE);
        showStorage();
        if (scanner != null) return;
        if (ScanResult.last != null) {
            showResult(ScanResult.last);
            return;
        }
        // Process restarted: bring back the saved scan instead of asking for a new one.
        final boolean canRead = hasStorage();
        new Thread(() -> {
            ScanResult r = Store.get(getApplicationContext(), canRead);
            if (r == null) return;
            if (r.prunedOnLoad > 0) Store.save(getApplicationContext(), r);
            runOnUiThread(() -> {
                if (scanner != null || isFinishing()) return;
                showResult(r);
                scanButton.setText("Yeniden Tara");
                progressText.setText(freshness(r));
            });
        }, "restore").start();
    }

    private static String freshness(ScanResult r) {
        String text = "Son tarama: " + Fmt.dateTime(r.time) + " (" + Fmt.ago(r.time) + ")";
        if (r.prunedOnLoad > 0) text += "\nO zamandan beri silinen " + r.prunedOnLoad + " öğe listeden çıkarıldı.";
        if (System.currentTimeMillis() - r.time > Store.STALE_MS) text += "\nSonuçlar eskidi; yeniden taramanız önerilir.";
        return text;
    }

    // ---- permissions ----

    private boolean hasStorage() {
        if (Build.VERSION.SDK_INT >= 30) return Environment.isExternalStorageManager();
        return checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED;
    }

    private void requestStorage() {
        if (Build.VERSION.SDK_INT >= 30) {
            try {
                startActivity(new Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:" + getPackageName())));
            } catch (Exception e) {
                startActivity(new Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION));
            }
        } else {
            requestPermissions(new String[]{Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE}, REQ_LEGACY_PERMISSION);
        }
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(code, permissions, results);
        findViewById(R.id.permissionCard).setVisibility(hasStorage() ? View.GONE : View.VISIBLE);
    }

    // ---- storage summary ----

    private void showStorage() {
        long total, free;
        try {
            StorageStatsManager ssm = (StorageStatsManager) getSystemService(Context.STORAGE_STATS_SERVICE);
            total = ssm.getTotalBytes(StorageManager.UUID_DEFAULT);
            free = ssm.getFreeBytes(StorageManager.UUID_DEFAULT);
        } catch (Exception e) {
            StatFs fs = new StatFs(Environment.getDataDirectory().getPath());
            total = fs.getTotalBytes();
            free = fs.getAvailableBytes();
        }
        long used = total - free;
        ProgressBar bar = findViewById(R.id.storageBar);
        bar.setProgress(total == 0 ? 0 : (int) (used * 1000 / total));
        // Every visit adds a free-space point (at most every 6 h), so the forecast learns between scans.
        History.recordFree(getApplicationContext(), free);
        ((TextView) findViewById(R.id.storageDetail)).setText(
                Fmt.size(free) + " boş  •  " + Fmt.size(used) + " / " + Fmt.size(total) + " dolu\n"
                        + History.forecastNow(getApplicationContext(), free));
    }

    // ---- scan ----

    private void startScan() {
        if (!hasStorage()) {
            requestStorage();
            return;
        }
        scanButton.setText("Durdur");
        reportButton.setEnabled(false);
        progressText.setText("Tarama başlıyor…");
        final Scanner s = new Scanner(getApplicationContext(), text -> runOnUiThread(() -> progressText.setText(text)));
        scanner = s;
        new Thread(() -> {
            ScanResult r = null;
            String error = null;
            try {
                r = s.run();
                if (r != null) {
                    History.recordScan(getApplicationContext(), r);
                    Store.save(getApplicationContext(), r);
                }
            } catch (Throwable t) {
                error = t.getMessage();
            }
            final ScanResult result = r;
            final String err = error;
            runOnUiThread(() -> {
                scanner = null;
                scanButton.setText("Yeniden Tara");
                if (result != null) {
                    ScanResult.last = result;
                    showResult(result);
                    progressText.setText(String.format("Tarama bitti: %,d dosya, %d sn. Hiçbir şey silinmedi.",
                            result.scannedFiles, result.durationMs / 1000));
                } else {
                    progressText.setText(err != null ? "Tarama hatası: " + err : "Tarama durduruldu.");
                }
            });
        }, "scan").start();
    }

    private void showResult(ScanResult r) {
        findViewById(R.id.resultSection).setVisibility(View.VISIBLE);
        reportButton.setEnabled(true);
        LayoutInflater inf = LayoutInflater.from(this);

        LinearLayout cats = findViewById(R.id.categories);
        cats.removeAllViews();
        long max = 1;
        for (long v : r.categories.values()) max = Math.max(max, v);
        for (Map.Entry<String, Long> e : r.categories.entrySet()) {
            View row = inf.inflate(R.layout.row_category, cats, false);
            ((TextView) row.findViewById(R.id.title)).setText(e.getKey());
            ((TextView) row.findViewById(R.id.size)).setText(Fmt.size(e.getValue()));
            ((ProgressBar) row.findViewById(R.id.bar)).setProgress((int) (e.getValue() * 1000 / max));
            cats.addView(row);
        }

        findViewById(R.id.growthCard).setVisibility(r.growth.isEmpty() ? View.GONE : View.VISIBLE);
        ((TextView) findViewById(R.id.growthText)).setText(android.text.TextUtils.join("\n", r.growth));

        LinearLayout groups = findViewById(R.id.groups);
        groups.removeAllViews();
        for (ScanResult.Group g : r.groups) {
            View row = inf.inflate(R.layout.row_group, groups, false);
            ((TextView) row.findViewById(R.id.title)).setText(g.title);
            int rec = g.recommendedCount();
            ((TextView) row.findViewById(R.id.subtitle)).setText(g.items.isEmpty() ? "Bulunamadı"
                    : g.items.size() + " öğe" + (rec > 0 ? "  •  ★ " + rec + " önerilen" : ""));
            // Nested folders overlap, so their sum means nothing; show only the count there.
            long total = g.deletable ? g.total() : 0;
            ((TextView) row.findViewById(R.id.size)).setText(total == 0 ? "" : Fmt.size(total));
            if (!g.items.isEmpty())
                row.setOnClickListener(v -> startActivity(new Intent(this, ItemsActivity.class).putExtra(ItemsActivity.EXTRA_GROUP, g.key)));
            else
                row.setAlpha(0.55f);
            groups.addView(row);
        }
    }

    // ---- actions ----

    private void clearAllCaches() {
        if (Build.VERSION.SDK_INT < 30) return;
        if (!Environment.isExternalStorageManager()) {
            new AlertDialog.Builder(this)
                    .setMessage("Bu özellik için önce 'Tüm dosyalara erişim' izni gerekiyor.")
                    .setPositiveButton("İzin ver", (d, w) -> requestStorage())
                    .setNegativeButton("Vazgeç", null).show();
            return;
        }
        try {
            // The system shows its own confirmation dialog.
            startActivityForResult(new Intent(StorageManager.ACTION_CLEAR_APP_CACHE), REQ_CLEAR_CACHE);
        } catch (Exception e) {
            Toast.makeText(this, "Bu telefon toplu önbellek temizliğini desteklemiyor. Uygulamalar ekranından tek tek temizleyebilirsiniz.", Toast.LENGTH_LONG).show();
        }
    }

    @Override
    protected void onActivityResult(int code, int result, Intent data) {
        super.onActivityResult(code, result, data);
        if (code == REQ_CLEAR_CACHE) {
            showStorage();
            if (result == RESULT_OK) Toast.makeText(this, "Uygulama önbellekleri temizlendi.", Toast.LENGTH_SHORT).show();
        }
    }

    private void saveReport() {
        ScanResult r = ScanResult.last;
        if (r == null) return;
        try {
            File f = Report.write(r);
            new AlertDialog.Builder(this)
                    .setTitle("Rapor kaydedildi")
                    .setMessage("İndirilenler / Disk Doktor klasörüne kaydedildi:\n\n" + f.getName())
                    .setPositiveButton("Tamam", null).show();
        } catch (Exception e) {
            Toast.makeText(this, "Rapor kaydedilemedi: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    @Override
    protected void onDestroy() {
        if (scanner != null) scanner.cancel();
        super.onDestroy();
    }
}
