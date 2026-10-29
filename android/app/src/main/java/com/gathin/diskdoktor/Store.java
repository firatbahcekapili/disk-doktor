package com.gathin.diskdoktor;

import android.content.Context;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.Iterator;
import java.util.Map;

/** Saves the last scan in app storage so reopening the app shows results without rescanning. */
final class Store {
    private static final int VERSION = 1;
    private static final String FILE = "son_tarama.json";
    /** After this long a fresh scan is suggested. */
    static final long STALE_MS = 7L * 86_400_000L;

    private Store() {}

    /**
     * The scan in memory, or the saved one after a process restart. With storage access the saved
     * scan is pruned of files deleted since; without it every file would look deleted, so it is kept as is.
     */
    static synchronized ScanResult get(Context context, boolean canReadStorage) {
        if (ScanResult.last == null) {
            ScanResult r = load(context);
            if (r != null) {
                if (canReadStorage) r.prunedOnLoad = prune(r);
                ScanResult.last = r;
            }
        }
        return ScanResult.last;
    }

    static synchronized void save(Context context, ScanResult r) {
        try {
            JSONObject o = new JSONObject();
            o.put("version", VERSION);
            o.put("time", r.time);
            o.put("durationMs", r.durationMs);
            o.put("totalBytes", r.totalBytes);
            o.put("freeBytes", r.freeBytes);
            o.put("scannedFiles", r.scannedFiles);
            o.put("scannedBytes", r.scannedBytes);
            JSONArray cats = new JSONArray();
            for (Map.Entry<String, Long> e : r.categories.entrySet())
                cats.put(new JSONArray().put(e.getKey()).put(e.getValue()));
            o.put("categories", cats);
            JSONArray groups = new JSONArray();
            for (ScanResult.Group g : r.groups) {
                JSONObject go = new JSONObject();
                go.put("key", g.key).put("title", g.title).put("description", g.description).put("deletable", g.deletable);
                JSONArray items = new JSONArray();
                for (ScanResult.FileItem i : g.items) {
                    JSONObject io = new JSONObject();
                    io.put("path", i.path).put("title", i.title).put("size", i.size).put("modified", i.modified)
                      .put("isDir", i.isDir).put("contentsOnly", i.contentsOnly).put("subtitle", i.subtitle);
                    if (i.keepPath != null) io.put("keepPath", i.keepPath);
                    if (i.recommended) io.put("recommended", true).put("reason", i.reason);
                    items.put(io);
                }
                go.put("items", items);
                groups.put(go);
            }
            o.put("groups", groups);
            o.put("growth", new JSONArray(r.growth));
            o.put("forecast", r.forecast);

            File target = new File(context.getFilesDir(), FILE);
            File tmp = new File(context.getFilesDir(), FILE + ".tmp");
            try (OutputStream out = new FileOutputStream(tmp)) {
                out.write(o.toString().getBytes(StandardCharsets.UTF_8));
            }
            if (!tmp.renameTo(target)) tmp.delete();
        } catch (Exception ignored) {
            // Without the file the next start simply shows an empty screen.
        }
    }

    private static ScanResult load(Context context) {
        File f = new File(context.getFilesDir(), FILE);
        if (!f.isFile()) return null;
        try (InputStream in = new FileInputStream(f)) {
            byte[] data = new byte[(int) f.length()];
            int off = 0, n;
            while (off < data.length && (n = in.read(data, off, data.length - off)) > 0) off += n;
            JSONObject o = new JSONObject(new String(data, 0, off, StandardCharsets.UTF_8));
            if (o.optInt("version") != VERSION) return null;

            ScanResult r = new ScanResult();
            r.time = o.getLong("time");
            r.durationMs = o.optLong("durationMs");
            r.totalBytes = o.optLong("totalBytes");
            r.freeBytes = o.optLong("freeBytes");
            r.scannedFiles = o.optLong("scannedFiles");
            r.scannedBytes = o.optLong("scannedBytes");
            JSONArray cats = o.getJSONArray("categories");
            for (int k = 0; k < cats.length(); k++) {
                JSONArray c = cats.getJSONArray(k);
                r.categories.put(c.getString(0), c.getLong(1));
            }
            JSONArray groups = o.getJSONArray("groups");
            for (int k = 0; k < groups.length(); k++) {
                JSONObject go = groups.getJSONObject(k);
                ScanResult.Group g = new ScanResult.Group(go.getString("key"), go.getString("title"),
                        go.getString("description"), go.getBoolean("deletable"));
                JSONArray items = go.getJSONArray("items");
                for (int m = 0; m < items.length(); m++) {
                    JSONObject io = items.getJSONObject(m);
                    ScanResult.FileItem i = new ScanResult.FileItem(io.getString("path"), io.getString("title"),
                            io.getLong("size"), io.getLong("modified"), io.getBoolean("isDir"), io.getBoolean("contentsOnly"));
                    i.subtitle = io.optString("subtitle");
                    i.keepPath = io.has("keepPath") ? io.getString("keepPath") : null;
                    i.recommended = io.optBoolean("recommended");
                    i.reason = io.optString("reason");
                    g.items.add(i);
                }
                r.groups.add(g);
            }
            JSONArray growth = o.optJSONArray("growth");
            if (growth != null) for (int k = 0; k < growth.length(); k++) r.growth.add(growth.getString(k));
            r.forecast = o.optString("forecast");
            r.restored = true;
            return r;
        } catch (Exception e) {
            return null;
        }
    }

    /** Drops what was deleted since the scan (in this app, a file manager or another app). */
    static int prune(ScanResult r) {
        int removed = 0;
        for (ScanResult.Group g : r.groups) {
            Iterator<ScanResult.FileItem> it = g.items.iterator();
            while (it.hasNext()) {
                ScanResult.FileItem i = it.next();
                File f = new File(i.path);
                boolean gone = !f.exists()
                        // a duplicate whose original is gone is now the only copy
                        || (i.keepPath != null && !new File(i.keepPath).exists())
                        // a folder that was emptied elsewhere
                        || (i.isDir && i.size > 0 && g.deletable && Scanner.sizeOf(f) == 0);
                if (gone) {
                    it.remove();
                    removed++;
                }
            }
        }
        return removed;
    }
}
