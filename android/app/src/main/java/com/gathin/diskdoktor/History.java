package com.gathin.diskdoktor;

import android.content.Context;
import android.content.SharedPreferences;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.Iterator;
import java.util.List;
import java.util.Map;

/**
 * Remembers free space and category / media folder sizes over time, to say what grew since the
 * previous scan and how many days are left at the current rate of use.
 */
final class History {
    private static final String PREFS = "gecmis", KEY = "kayitlar";
    private static final int KEEP = 200;
    private static final long DAY = 86_400_000L;
    private static final long GROWTH_MIN = 100L << 20;

    private History() {}

    /** Fills r.growth and r.forecast from earlier records, then adds this scan. */
    static synchronized void recordScan(Context context, ScanResult r) {
        JSONArray all = load(context);
        r.growth = growth(r, all);
        r.forecast = forecast(all, r.time, r.freeBytes);
        try {
            JSONObject o = new JSONObject().put("t", r.time).put("free", r.freeBytes);
            JSONObject sizes = new JSONObject();
            for (Map.Entry<String, Long> e : r.categories.entrySet()) sizes.put("c:" + e.getKey(), e.getValue());
            ScanResult.Group media = r.group(Scanner.MESSAGING);
            if (media != null) for (ScanResult.FileItem i : media.items) sizes.put("m:" + i.title, i.size);
            o.put("sizes", sizes);
            all.put(o);
        } catch (Exception ignored) {
        }
        save(context, all);
    }

    /** Free space only (at most every 6 hours), so the forecast learns between scans. */
    static synchronized void recordFree(Context context, long free) {
        JSONArray all = load(context);
        long now = System.currentTimeMillis();
        if (all.length() > 0 && now - all.optJSONObject(all.length() - 1).optLong("t") < 6 * 3_600_000L) return;
        try {
            all.put(new JSONObject().put("t", now).put("free", free));
        } catch (Exception ignored) {
        }
        save(context, all);
    }

    static synchronized String forecastNow(Context context, long free) {
        return forecast(load(context), System.currentTimeMillis(), free);
    }

    private static List<String> growth(ScanResult r, JSONArray all) {
        List<String> out = new ArrayList<>();
        // Newest scan at least ~a day old, else the newest one there is.
        JSONObject base = null, newest = null;
        for (int i = all.length() - 1; i >= 0; i--) {
            JSONObject o = all.optJSONObject(i);
            if (o == null || !o.has("sizes")) continue;
            if (newest == null) newest = o;
            if (r.time - o.optLong("t") >= 20 * 3_600_000L) { base = o; break; }
        }
        if (base == null) base = newest;
        if (base == null) return out;
        JSONObject before = base.optJSONObject("sizes");
        String since = Fmt.date(base.optLong("t"));
        List<long[]> deltas = new ArrayList<>();
        List<String> labels = new ArrayList<>();
        for (Map.Entry<String, Long> e : r.categories.entrySet()) {
            long d = e.getValue() - before.optLong("c:" + e.getKey(), e.getValue());
            if (d >= GROWTH_MIN) { deltas.add(new long[]{d}); labels.add(e.getKey()); }
        }
        ScanResult.Group media = r.group(Scanner.MESSAGING);
        if (media != null)
            for (ScanResult.FileItem i : media.items) {
                if (!before.has("m:" + i.title)) continue;
                long d = i.size - before.optLong("m:" + i.title);
                if (d >= GROWTH_MIN) { deltas.add(new long[]{d}); labels.add(i.title); }
            }
        // Largest first, at most four lines.
        for (int n = 0; n < 4 && !deltas.isEmpty(); n++) {
            int best = 0;
            for (int k = 1; k < deltas.size(); k++) if (deltas.get(k)[0] > deltas.get(best)[0]) best = k;
            out.add(labels.get(best) + "  +" + Fmt.size(deltas.get(best)[0]) + "  (" + since + "'den beri)");
            deltas.remove(best);
            labels.remove(best);
        }
        return out;
    }

    private static String forecast(JSONArray all, long now, long free) {
        List<long[]> pts = new ArrayList<>();
        for (int i = 0; i < all.length(); i++) {
            JSONObject o = all.optJSONObject(i);
            if (o != null && now - o.optLong("t") <= 60 * DAY && o.optLong("t") < now) pts.add(new long[]{o.optLong("t"), o.optLong("free")});
        }
        pts.add(new long[]{now, free});
        double days = (pts.get(pts.size() - 1)[0] - pts.get(0)[0]) / (double) DAY;
        if (pts.size() < 3 || days < 2) return "Dolma tahmini için birkaç gün daha kayıt gerekiyor.";
        // Only decreases count: deleting files frees space but does not change how fast it fills up.
        long used = 0;
        for (int i = 1; i < pts.size(); i++) used += Math.max(0, pts.get(i - 1)[1] - pts.get(i)[1]);
        long perDay = (long) (used / days);
        if (perDay < (20L << 20)) return "Boş alan neredeyse hiç azalmıyor.";
        long left = free / perDay;
        return "Günde ortalama " + Fmt.size(perDay) + " azalıyor; bu hızla ≈ " + left + " gün içinde dolar.";
    }

    private static JSONArray load(Context context) {
        try {
            return new JSONArray(prefs(context).getString(KEY, "[]"));
        } catch (Exception e) {
            return new JSONArray();
        }
    }

    private static void save(Context context, JSONArray all) {
        JSONArray keep = all;
        if (all.length() > KEEP) {
            keep = new JSONArray();
            for (int i = all.length() - KEEP; i < all.length(); i++) keep.put(all.opt(i));
        }
        prefs(context).edit().putString(KEY, keep.toString()).apply();
    }

    private static SharedPreferences prefs(Context context) {
        return context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }
}
