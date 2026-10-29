package com.gathin.diskdoktor;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** Everything one scan found. Kept in memory and shared between screens through {@link #last}. */
final class ScanResult {

    static volatile ScanResult last;

    static final class FileItem {
        final String path;
        final String title;
        final long size;
        final long modified;
        final boolean isDir;
        /** Empty the folder but keep it (thumbnails, messaging media folders). */
        final boolean contentsOnly;
        String subtitle = "";
        /** For a duplicate: the identical copy that stays. */
        String keepPath;
        /** Picked by "Önerilenleri seç"; reason says why. */
        boolean recommended;
        String reason = "";
        boolean selected;

        FileItem(String path, String title, long size, long modified, boolean isDir, boolean contentsOnly) {
            this.path = path;
            this.title = title;
            this.size = size;
            this.modified = modified;
            this.isDir = isDir;
            this.contentsOnly = contentsOnly;
        }
    }

    static final class Group {
        final String key;
        final String title;
        final String description;
        final boolean deletable;
        final List<FileItem> items = new ArrayList<>();

        Group(String key, String title, String description, boolean deletable) {
            this.key = key;
            this.title = title;
            this.description = description;
            this.deletable = deletable;
        }

        long total() {
            long t = 0;
            for (FileItem i : items) t += i.size;
            return t;
        }

        int recommendedCount() {
            int n = 0;
            for (FileItem i : items) if (i.recommended) n++;
            return n;
        }
    }

    long time;
    long durationMs;
    /** Loaded from disk rather than scanned in this process. */
    boolean restored;
    /** Items dropped at load because their files were gone. */
    int prunedOnLoad;
    /** "WhatsApp • WhatsApp Video  +600 MB  (12.10.2026'den beri)" lines. */
    List<String> growth = new ArrayList<>();
    String forecast = "";
    long totalBytes;
    long freeBytes;
    long scannedFiles;
    long scannedBytes;
    final Map<String, Long> categories = new LinkedHashMap<>();
    final List<Group> groups = new ArrayList<>();

    Group group(String key) {
        for (Group g : groups) if (g.key.equals(key)) return g;
        return null;
    }
}
