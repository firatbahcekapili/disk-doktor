package com.gathin.diskdoktor;

import android.content.Context;
import android.media.MediaScannerConnection;

import java.io.File;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;

/** Deletes what the user selected. Shared storage has no recycle bin, so callers confirm first. */
final class Deleter {

    static final class Outcome {
        long freed;
        int deleted;
        int failed;
    }

    private Deleter() {}

    static Outcome delete(Context context, List<ScanResult.FileItem> items) {
        Outcome o = new Outcome();
        List<String> touched = new ArrayList<>();
        for (ScanResult.FileItem item : items) {
            File f = new File(item.path);
            if (!f.exists()) {
                o.deleted++;
                continue;
            }
            // The storage root and DCIM, Download ... themselves are never removed; emptying is allowed.
            if (!item.contentsOnly && Scanner.isStandardDir(f)) {
                o.failed++;
                continue;
            }
            long before = Scanner.sizeOf(f);
            boolean ok = item.contentsOnly ? emptyDir(f, touched) : remove(f, touched);
            long after = f.exists() ? Scanner.sizeOf(f) : 0;
            o.freed += Math.max(0, before - after);
            if (ok) o.deleted++;
            else o.failed++;
        }
        // Tell the media index the files are gone so the gallery does not show empty tiles.
        if (!touched.isEmpty())
            MediaScannerConnection.scanFile(context, touched.toArray(new String[0]), null, null);
        return o;
    }

    private static boolean emptyDir(File dir, List<String> touched) {
        File[] kids = dir.listFiles();
        if (kids == null) return false;
        boolean ok = true;
        for (File k : kids) ok &= remove(k, touched);
        return ok;
    }

    private static boolean remove(File f, List<String> touched) {
        if (Files.isSymbolicLink(f.toPath())) return f.delete(); // the link only, never its target
        boolean ok = true;
        if (f.isDirectory()) ok = emptyDir(f, touched);
        else touched.add(f.getAbsolutePath());
        return f.delete() && ok;
    }
}
