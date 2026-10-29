package com.gathin.diskdoktor;

import android.app.Activity;
import android.app.AlertDialog;
import android.os.Bundle;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.ListView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;

/** One result group: tick files, then delete them after a confirmation. */
public class ItemsActivity extends Activity {

    static final String EXTRA_GROUP = "group";

    private ScanResult.Group group;
    private final List<ScanResult.FileItem> items = new ArrayList<>();
    private Adapter adapter;
    private Button actionButton, selectAllButton;
    private TextView summary;
    private boolean busy;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.activity_list);
        // After a process restart the scan comes back from disk.
        ScanResult r = Store.get(getApplicationContext(), true);
        group = r == null ? null : r.group(getIntent().getStringExtra(EXTRA_GROUP));
        if (group == null) {
            finish();
            return;
        }
        items.addAll(group.items);

        findViewById(R.id.back).setOnClickListener(v -> finish());
        ((TextView) findViewById(R.id.title)).setText(group.title);
        ((TextView) findViewById(R.id.description)).setText(group.description);
        summary = findViewById(R.id.summary);
        actionButton = findViewById(R.id.action);
        selectAllButton = findViewById(R.id.selectAll);

        ListView list = findViewById(R.id.list);
        adapter = new Adapter();
        list.setAdapter(adapter);
        list.setOnItemClickListener((p, v, pos, id) -> {
            if (!group.deletable || busy) return;
            ScanResult.FileItem i = items.get(pos);
            i.selected = !i.selected;
            adapter.notifyDataSetChanged();
            updateBar();
        });
        list.setOnItemLongClickListener((p, v, pos, id) -> {
            ScanResult.FileItem i = items.get(pos);
            new AlertDialog.Builder(this).setTitle(i.title)
                    .setMessage(i.path + "\n\n" + Fmt.size(i.size) + " • " + Fmt.date(i.modified))
                    .setPositiveButton("Tamam", null).show();
            return true;
        });

        findViewById(R.id.bottomBar).setVisibility(group.deletable ? View.VISIBLE : View.GONE);
        // Steps through: recommended → all → none.
        selectAllButton.setOnClickListener(v -> {
            if (offerRecommended()) {
                for (ScanResult.FileItem i : items) i.selected = i.recommended;
            } else {
                boolean all = allSelected();
                for (ScanResult.FileItem i : items) i.selected = !all;
            }
            adapter.notifyDataSetChanged();
            updateBar();
        });
        actionButton.setOnClickListener(v -> confirmDelete());
        updateBar();
    }

    /** Nothing picked yet and some items are recommended. */
    private boolean offerRecommended() {
        boolean any = false;
        for (ScanResult.FileItem i : items) {
            if (i.selected) return false;
            any |= i.recommended;
        }
        return any;
    }

    private boolean allSelected() {
        for (ScanResult.FileItem i : items) if (!i.selected) return false;
        return !items.isEmpty();
    }

    private List<ScanResult.FileItem> selected() {
        List<ScanResult.FileItem> s = new ArrayList<>();
        for (ScanResult.FileItem i : items) if (i.selected) s.add(i);
        return s;
    }

    private void updateBar() {
        long total = 0;
        for (ScanResult.FileItem i : items) total += i.size;
        summary.setText(items.size() + " öğe • " + Fmt.size(total));
        List<ScanResult.FileItem> sel = selected();
        long s = 0;
        for (ScanResult.FileItem i : sel) s += i.size;
        actionButton.setEnabled(!sel.isEmpty() && !busy);
        actionButton.setText(sel.isEmpty() ? "Sil" : "Sil (" + Fmt.size(s) + ")");
        selectAllButton.setText(offerRecommended() ? "★ Önerilenleri seç" : allSelected() ? "Seçimi kaldır" : "Tümünü seç");
        findViewById(R.id.empty).setVisibility(items.isEmpty() ? View.VISIBLE : View.GONE);
        ((TextView) findViewById(R.id.empty)).setText("Burada silinecek bir şey kalmadı.");
    }

    private void confirmDelete() {
        final List<ScanResult.FileItem> sel = selected();
        if (sel.isEmpty()) return;
        long s = 0;
        boolean emptiesFolders = false;
        for (ScanResult.FileItem i : sel) {
            s += i.size;
            emptiesFolders |= i.contentsOnly;
        }
        String msg = sel.size() + " öğe (" + Fmt.size(s) + ") KALICI olarak silinecek.\n\n"
                + "Telefonda geri dönüşüm kutusu yoktur; bu işlem geri alınamaz."
                + (emptiesFolders ? "\n\nSeçili klasörlerin içi boşaltılır, klasörler yerinde kalır." : "");
        new AlertDialog.Builder(this)
                .setTitle("Silinsin mi?")
                .setMessage(msg)
                .setPositiveButton("Sil", (d, w) -> runDelete(sel))
                .setNegativeButton("Vazgeç", null)
                .show();
    }

    private void runDelete(List<ScanResult.FileItem> sel) {
        busy = true;
        actionButton.setEnabled(false);
        actionButton.setText("Siliniyor…");
        new Thread(() -> {
            Deleter.Outcome o = Deleter.delete(getApplicationContext(), sel);
            ScanResult all = ScanResult.last;
            if (all != null) {
                Store.prune(all);
                Store.save(getApplicationContext(), all);
            }
            runOnUiThread(() -> {
                busy = false;
                for (ScanResult.FileItem i : sel) {
                    if (!new java.io.File(i.path).exists() || i.contentsOnly) {
                        items.remove(i);
                        group.items.remove(i);
                    } else {
                        i.selected = false;
                    }
                }
                pruneOtherGroups();
                adapter.notifyDataSetChanged();
                updateBar();
                String text = Fmt.size(o.freed) + " boşaltıldı.";
                if (o.failed > 0) text += "\n" + o.failed + " öğe silinemedi (korumalı veya kullanımda).";
                new AlertDialog.Builder(this).setTitle("Temizlik bitti").setMessage(text).setPositiveButton("Tamam", null).show();
            });
        }, "delete").start();
    }

    /** A file can appear in several groups (a big duplicate video); drop it everywhere once it is gone. */
    private void pruneOtherGroups() {
        ScanResult r = ScanResult.last;
        if (r == null) return;
        for (ScanResult.Group g : r.groups) {
            if (g == group) continue;
            for (int k = g.items.size() - 1; k >= 0; k--) {
                ScanResult.FileItem i = g.items.get(k);
                java.io.File f = new java.io.File(i.path);
                if (!f.exists()) {
                    g.items.remove(k);
                } else if (i.isDir && i.size > 0 && Scanner.sizeOf(f) == 0) {
                    g.items.remove(k); // a media folder whose files were all deleted elsewhere
                }
            }
        }
    }

    private final class Adapter extends BaseAdapter {
        @Override public int getCount() { return items.size(); }
        @Override public Object getItem(int p) { return items.get(p); }
        @Override public long getItemId(int p) { return p; }

        @Override
        public View getView(int pos, View v, ViewGroup parent) {
            if (v == null) v = LayoutInflater.from(ItemsActivity.this).inflate(R.layout.row_file, parent, false);
            ScanResult.FileItem i = items.get(pos);
            CheckBox check = v.findViewById(R.id.check);
            check.setVisibility(group.deletable ? View.VISIBLE : View.GONE);
            check.setChecked(i.selected);
            ((TextView) v.findViewById(R.id.title)).setText(i.title);
            TextView sub = v.findViewById(R.id.subtitle);
            if (i.reason != null && !i.reason.isEmpty()) {
                sub.setText((i.recommended ? "★ " : "") + i.reason + "\n" + i.subtitle);
                sub.setMaxLines(3);
            } else {
                sub.setText(i.subtitle);
            }
            ((TextView) v.findViewById(R.id.size)).setText(i.size > 0 ? Fmt.size(i.size) : "");
            return v;
        }
    }
}
