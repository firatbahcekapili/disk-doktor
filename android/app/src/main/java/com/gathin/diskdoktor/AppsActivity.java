package com.gathin.diskdoktor;

import android.app.Activity;
import android.app.AppOpsManager;
import android.app.usage.StorageStats;
import android.app.usage.StorageStatsManager;
import android.app.usage.UsageStats;
import android.app.usage.UsageStatsManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.graphics.drawable.Drawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Process;
import android.os.storage.StorageManager;
import android.provider.Settings;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.ImageView;
import android.widget.ListView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** Installed apps by size with last-used dates; opens the system screens to clear or uninstall. */
public class AppsActivity extends Activity {

    private static final class AppRow {
        String pkg, label;
        Drawable icon;
        long app, data, cache, lastUsed, installed;
        long total() { return app + data + cache; }

        /** Not opened for UNUSED_DAYS (or ever in the last year) and installed longer than that. */
        boolean unused(long now) {
            long limit = now - UNUSED_DAYS * 86_400_000L;
            return installed < limit && (lastUsed <= 0 || lastUsed < limit) && total() >= (50L << 20);
        }
    }

    static final String EXTRA_UNUSED = "unused";
    static final int UNUSED_DAYS = 90;

    private final List<AppRow> rows = new ArrayList<>();
    private Adapter adapter;
    private TextView summary;
    private boolean loading;
    private boolean onlyUnused;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.activity_list);
        onlyUnused = getIntent().getBooleanExtra(EXTRA_UNUSED, false);
        findViewById(R.id.back).setOnClickListener(v -> finish());
        ((TextView) findViewById(R.id.title)).setText(onlyUnused ? "Kullanılmayan uygulamalar" : "Uygulamalar");
        ((TextView) findViewById(R.id.description)).setText(onlyUnused
                ? UNUSED_DAYS + " günden uzun süredir açılmayan, en az 50 MB yer kaplayan uygulamalar. 'Kaldır' ile silebilir, "
                        + "dokunarak uygulama bilgisinden önbelleğini temizleyebilirsiniz."
                : "Dokunun: uygulama bilgisi açılır, orada 'Depolama' bölümünden önbelleği veya verileri temizleyebilirsiniz. "
                        + "Uzun süredir kullanmadıklarınızı 'Kaldır' ile silebilirsiniz.");
        findViewById(R.id.bottomBar).setVisibility(View.GONE);
        summary = findViewById(R.id.summary);

        ListView list = findViewById(R.id.list);
        adapter = new Adapter();
        list.setAdapter(adapter);
        list.setOnItemClickListener((p, v, pos, id) ->
                startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + rows.get(pos).pkg))));
    }

    @Override
    protected void onResume() {
        super.onResume();
        // Re-check on every return: the user may have granted usage access or uninstalled an app.
        if (!hasUsageAccess()) {
            showNotice(true);
            summary.setText("İzin gerekli");
            return;
        }
        showNotice(false);
        load();
    }

    private void showNotice(boolean show) {
        View notice = findViewById(R.id.notice);
        notice.setVisibility(show ? View.VISIBLE : View.GONE);
        findViewById(R.id.list).setVisibility(show ? View.GONE : View.VISIBLE);
        if (show) {
            ((TextView) findViewById(R.id.noticeText)).setText(
                    "Uygulama boyutlarını ve son kullanım tarihlerini görmek için 'Kullanım erişimi' izni gerekiyor. "
                            + "Açılan listede Disk Doktor'u bulup izni açın.");
            TextView b = findViewById(R.id.noticeButton);
            b.setText("Kullanım erişimini aç");
            b.setOnClickListener(v -> startActivity(new Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)));
        }
    }

    private boolean hasUsageAccess() {
        AppOpsManager ops = (AppOpsManager) getSystemService(Context.APP_OPS_SERVICE);
        int mode = Build.VERSION.SDK_INT >= 29
                ? ops.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), getPackageName())
                : ops.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), getPackageName());
        return mode == AppOpsManager.MODE_ALLOWED;
    }

    private void load() {
        if (loading) return;
        loading = true;
        summary.setText("Yükleniyor…");
        new Thread(() -> {
            PackageManager pm = getPackageManager();
            StorageStatsManager ssm = (StorageStatsManager) getSystemService(Context.STORAGE_STATS_SERVICE);
            UsageStatsManager usm = (UsageStatsManager) getSystemService(Context.USAGE_STATS_SERVICE);
            long now = System.currentTimeMillis();
            Map<String, UsageStats> usage = usm.queryAndAggregateUsageStats(now - 365L * 86_400_000L, now);

            List<AppRow> loaded = new ArrayList<>();
            for (ApplicationInfo ai : pm.getInstalledApplications(0)) {
                boolean system = (ai.flags & ApplicationInfo.FLAG_SYSTEM) != 0
                        && (ai.flags & ApplicationInfo.FLAG_UPDATED_SYSTEM_APP) == 0;
                if (system || ai.packageName.equals(getPackageName())) continue;
                AppRow r = new AppRow();
                r.pkg = ai.packageName;
                r.label = String.valueOf(pm.getApplicationLabel(ai));
                try { r.icon = pm.getApplicationIcon(ai); } catch (Exception ignored) { }
                try {
                    StorageStats s = ssm.queryStatsForPackage(StorageManager.UUID_DEFAULT, ai.packageName, Process.myUserHandle());
                    r.app = s.getAppBytes();
                    r.cache = s.getCacheBytes();
                    r.data = s.getDataBytes() - s.getCacheBytes(); // data includes cache
                } catch (Exception ignored) { }
                UsageStats u = usage.get(ai.packageName);
                r.lastUsed = u == null ? 0 : u.getLastTimeUsed();
                try { r.installed = pm.getPackageInfo(ai.packageName, 0).firstInstallTime; } catch (Exception ignored) { }
                if (onlyUnused && !r.unused(now)) continue;
                loaded.add(r);
            }
            loaded.sort((a, b) -> Long.compare(b.total(), a.total()));
            long total = 0, cache = 0;
            for (AppRow r : loaded) { total += r.total(); cache += r.cache; }
            final long t = total, c = cache;
            runOnUiThread(() -> {
                loading = false;
                rows.clear();
                rows.addAll(loaded);
                adapter.notifyDataSetChanged();
                summary.setText(rows.size() + " uygulama • " + Fmt.size(t) + " • önbellek " + Fmt.size(c));
                TextView empty = findViewById(R.id.empty);
                empty.setText("Uzun süredir kullanılmayan uygulama yok.");
                empty.setVisibility(rows.isEmpty() && onlyUnused ? View.VISIBLE : View.GONE);
            });
        }, "apps").start();
    }

    private final class Adapter extends BaseAdapter {
        @Override public int getCount() { return rows.size(); }
        @Override public Object getItem(int p) { return rows.get(p); }
        @Override public long getItemId(int p) { return p; }

        @Override
        public View getView(int pos, View v, ViewGroup parent) {
            if (v == null) v = LayoutInflater.from(AppsActivity.this).inflate(R.layout.row_app, parent, false);
            AppRow r = rows.get(pos);
            ((ImageView) v.findViewById(R.id.icon)).setImageDrawable(r.icon);
            ((TextView) v.findViewById(R.id.title)).setText(r.label + "  •  " + Fmt.size(r.total()));
            String used = r.lastUsed <= 0 ? "Son 1 yılda kullanılmadı" : "Son kullanım: " + Fmt.ago(r.lastUsed);
            TextView sub = v.findViewById(R.id.subtitle);
            sub.setText("Uygulama " + Fmt.size(r.app) + " • Veri " + Fmt.size(Math.max(0, r.data)) + " • Önbellek " + Fmt.size(r.cache) + "\n"
                    + (r.unused(System.currentTimeMillis()) ? "★ " : "") + used);
            sub.setTextColor(getColor(r.unused(System.currentTimeMillis()) ? R.color.caution : R.color.muted));
            v.findViewById(R.id.uninstall).setOnClickListener(x ->
                    startActivity(new Intent(Intent.ACTION_DELETE, Uri.parse("package:" + r.pkg))));
            return v;
        }
    }
}
