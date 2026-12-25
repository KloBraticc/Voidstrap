package com.voidstrap.android;

import android.view.LayoutInflater;
import android.view.View;
import android.widget.LinearLayout;

import androidx.appcompat.app.AppCompatActivity;

import com.google.android.material.button.MaterialButton;
import com.google.android.material.materialswitch.MaterialSwitch;

import java.util.ArrayList;
import java.util.List;

final class HomeLayout {
    static final String FEATURED = "featured";
    static final String SHORTCUTS = "shortcuts";
    static final String CONTINUE = "continue";
    static final String MONTH = "month";
    static final String PICKS = "picks";
    static final String NEWS = "news";
    static final String CATALOG = "catalog";

    static final String SETTING = "homeLayout";
    private static final String[] KEYS = {SHORTCUTS, FEATURED, CONTINUE, MONTH, PICKS, NEWS, CATALOG};
    private static final int[] NAMES = {R.string.home_shortcuts, R.string.home_featured, R.string.home_continue_title, R.string.month_title, R.string.home_picks, R.string.home_news_all_title, R.string.home_catalog_title};
    private static final int[] ICONS = {R.drawable.ic_flash, R.drawable.ic_sparkle, R.drawable.ic_history, R.drawable.ic_trophy, R.drawable.ic_games, R.drawable.ic_megaphone, R.drawable.ic_apps};

    static final class Part {
        final String key;
        boolean shown;

        Part(String key, boolean shown) {
            this.key = key;
            this.shown = shown;
        }
    }

    private HomeLayout() {
    }

    static List<Part> read(Store store) {
        List<Part> parts = new ArrayList<>();
        for (String raw : store.setting(SETTING, "").split(",")) {
            boolean shown = !raw.startsWith("-");
            String key = shown ? raw : raw.substring(1);
            if (index(key) >= 0 && !has(parts, key)) parts.add(new Part(key, shown));
        }
        for (int i = 0; i < KEYS.length; i++) if (!has(parts, KEYS[i])) parts.add(Math.min(i, parts.size()), new Part(KEYS[i], true));
        return parts;
    }

    private static boolean has(List<Part> parts, String key) {
        for (Part p : parts) if (p.key.equals(key)) return true;
        return false;
    }

    private static int index(String key) {
        for (int i = 0; i < KEYS.length; i++) if (KEYS[i].equals(key)) return i;
        return -1;
    }

    private static void write(Store store, List<Part> parts) {
        StringBuilder out = new StringBuilder();
        for (Part p : parts) out.append(out.length() == 0 ? "" : ",").append(p.shown ? "" : "-").append(p.key);
        store.putSetting(SETTING, out.toString());
    }

    static void edit(AppCompatActivity a) {
        LinearLayout list = new LinearLayout(a);
        list.setOrientation(LinearLayout.VERTICAL);
        rows(a, list);
        Ui.surface(a, R.string.home_edit, R.string.home_edit_body, list).show();
    }

    private static void rows(AppCompatActivity a, LinearLayout list) {
        Store store = Store.get(a);
        List<Part> parts = read(store);
        list.removeAllViews();
        for (int i = 0; i < parts.size(); i++) {
            Part part = parts.get(i);
            int at = i;
            String name = a.getString(NAMES[index(part.key)]);
            View row = LayoutInflater.from(a).inflate(R.layout.item_home_part, list, false);
            ((android.widget.ImageView) row.findViewById(R.id.part_icon)).setImageResource(ICONS[index(part.key)]);
            MaterialSwitch shown = row.findViewById(R.id.part_shown);
            shown.setText(name);
            shown.setChecked(part.shown);
            shown.setOnCheckedChangeListener((b, on) -> {
                part.shown = on;
                write(store, parts);
            });
            View up = row.findViewById(R.id.part_up);
            up.setEnabled(i > 0);
            up.setContentDescription(a.getString(R.string.home_move_up, name));
            up.setOnClickListener(v -> move(a, list, store, parts, at, at - 1));
            View down = row.findViewById(R.id.part_down);
            down.setEnabled(i < parts.size() - 1);
            down.setContentDescription(a.getString(R.string.home_move_down, name));
            down.setOnClickListener(v -> move(a, list, store, parts, at, at + 1));
            list.addView(row);
        }
        MaterialButton reset = (MaterialButton) LayoutInflater.from(a).inflate(R.layout.view_button, list, false);
        reset.setText(R.string.home_reset);
        reset.setIconResource(R.drawable.ic_arrow_sync);
        reset.setOnClickListener(v -> {
            store.putSetting(SETTING, null);
            rows(a, list);
        });
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.topMargin = Ui.dp(a, 12);
        list.addView(reset, lp);
        LiveTranslator.translateTree(list);
    }

    private static void move(AppCompatActivity a, LinearLayout list, Store store, List<Part> parts, int from, int to) {
        parts.add(to, parts.remove(from));
        write(store, parts);
        rows(a, list);
        View row = list.getChildAt(to);
        View button = row.findViewById(to < from ? R.id.part_up : R.id.part_down);
        (button.isEnabled() ? button : row.findViewById(to < from ? R.id.part_down : R.id.part_up)).requestFocus();
    }
}
