package com.voidstrap.android;

import android.content.Context;
import android.content.res.Configuration;
import android.graphics.drawable.Drawable;
import android.text.format.DateUtils;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.Space;
import android.widget.TextView;

import androidx.appcompat.app.AppCompatActivity;
import androidx.core.content.ContextCompat;

import com.google.android.material.button.MaterialButton;

import java.text.DateFormat;
import java.util.List;

final class Cards {
    private static final long DAY = DateUtils.DAY_IN_MILLIS;
    private static final int GAP = 10;

    private Cards() {
    }

    static View header(LinearLayout parent, int title, int action, Runnable run) {
        View v = LayoutInflater.from(parent.getContext()).inflate(R.layout.view_section, parent, false);
        ((TextView) v.findViewById(R.id.section_title)).setText(title);
        if (run != null) {
            MaterialButton b = v.findViewById(R.id.section_action);
            b.setText(action);
            b.setOnClickListener(x -> run.run());
            b.setVisibility(View.VISIBLE);
        }
        parent.addView(v);
        return v;
    }

    static LinearLayout carousel(LinearLayout parent, List<View> cells) {
        Context c = parent.getContext();
        int inset = c.getResources().getDimensionPixelSize(R.dimen.vs_page_inset);
        HorizontalScrollView scroll = new HorizontalScrollView(c);
        scroll.setHorizontalScrollBarEnabled(false);
        scroll.setClipToPadding(false);
        scroll.setPadding(inset, 0, inset, 0);
        LinearLayout row = new LinearLayout(c);
        row.setOrientation(LinearLayout.HORIZONTAL);
        for (View cell : cells) {
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(cell.getLayoutParams().width, cell.getLayoutParams().height);
            if (row.getChildCount() > 0) lp.setMarginStart(Ui.dp(c, GAP));
            row.addView(cell, lp);
        }
        scroll.addView(row);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.setMargins(-parent.getPaddingLeft(), 0, -parent.getPaddingRight(), 0);
        parent.addView(scroll, lp);
        return row;
    }

    static void grid(LinearLayout parent, List<View> cells, int cols) {
        Context c = parent.getContext();
        for (int i = 0; i < cells.size(); i += cols) {
            LinearLayout row = new LinearLayout(c);
            row.setBaselineAligned(false);
            for (int k = 0; k < cols; k++) {
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                if (k > 0) lp.setMarginStart(Ui.dp(c, GAP));
                row.addView(i + k < cells.size() ? cells.get(i + k) : new Space(c), lp);
            }
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            if (i > 0) lp.topMargin = Ui.dp(c, 4);
            parent.addView(row, lp);
        }
    }

    static int columns(Context c) {
        Configuration cfg = c.getResources().getConfiguration();
        int width = cfg.screenWidthDp - (Ui.wide(c) ? 80 : 0);
        return Math.max(2, Math.min(6, Math.round(width / (Ui.wide(c) ? 230f : 190f))));
    }

    static View game(ViewGroup parent, AppCompatActivity a, LibraryData.Game g, CharSequence line) {
        View v = LayoutInflater.from(parent.getContext()).inflate(R.layout.item_game_tile, parent, false);
        bind(v, a, g, line);
        return v;
    }

    static void bind(View v, AppCompatActivity a, LibraryData.Game g, CharSequence line) {
        Net.image(v.findViewById(R.id.tile_image), g.thumbUrl != null ? g.thumbUrl : g.iconUrl, 0, Ui.dp(a, 260));
        TextView title = v.findViewById(R.id.tile_title);
        Ui.name(title, g.title());
        pin(title, Store.get(a).game(g.placeId) != null);
        TextView sub = v.findViewById(R.id.tile_subtitle);
        sub.setText(line);
        v.findViewById(R.id.tile_badge).setVisibility(View.GONE);
        View play = v.findViewById(R.id.tile_play);
        play.setVisibility(View.VISIBLE);
        play.setContentDescription(a.getString(R.string.home_play, g.title()));
        play.setOnClickListener(x -> play(a, g));
        v.setContentDescription(line.length() == 0 ? g.title() : a.getString(R.string.pair, g.title(), line));
        v.setOnClickListener(x -> ((MainActivity) a).openGame(g));
        Flyout.bind(v, () -> menu(a, g));
    }

    static void event(View v, AppCompatActivity a, LibraryData.Event e) {
        Net.image(v.findViewById(R.id.tile_image), e.thumbUrl, 0, Ui.dp(a, 260));
        TextView title = v.findViewById(R.id.tile_title);
        title.setText(e.title);
        pin(title, false);
        ((TextView) v.findViewById(R.id.tile_subtitle)).setText(e.subtitle);
        TextView badge = v.findViewById(R.id.tile_badge);
        badge.setVisibility(View.VISIBLE);
        badge.setText(e.start <= System.currentTimeMillis() ? a.getString(R.string.library_live)
                : DateUtils.formatDateTime(a, e.start, DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_SHOW_TIME | DateUtils.FORMAT_ABBREV_MONTH));
        v.findViewById(R.id.tile_play).setVisibility(View.GONE);
        v.setContentDescription(a.getString(R.string.pair, e.title, badge.getText()));
        v.setOnClickListener(x -> Actions.openInRoblox(a, "https://www.roblox.com/events/" + e.id));
        v.setOnLongClickListener(null);
        v.setLongClickable(false);
    }

    static Flyout menu(AppCompatActivity a, LibraryData.Game g) {
        boolean pinned = Store.get(a).game(g.placeId) != null;
        Flyout menu = new Flyout(a)
                .add(R.drawable.ic_play, R.string.library_play, () -> play(a, g))
                .add(R.drawable.ic_pin, pinned ? R.string.library_unpin : R.string.library_pin, () -> togglePin(a, g))
                .add(R.drawable.ic_copy, R.string.game_copy_link, () -> copyLink(a, g));
        if (saved(a, g)) menu.separator().add(R.drawable.ic_delete, R.string.library_remove_menu, () -> remove(a, g));
        return menu;
    }

    static boolean saved(Context c, LibraryData.Game g) {
        Store store = Store.get(c);
        if (store.game(g.placeId) != null) return true;
        for (Store.Launch l : store.history) if (l.placeId == g.placeId) return true;
        return false;
    }

    static void play(AppCompatActivity a, LibraryData.Game g) {
        Actions.launch(a, Deeplink.place(g.placeId, null, null), g.title());
    }

    static String link(LibraryData.Game g) {
        return "https://www.roblox.com/games/" + g.placeId;
    }

    static void copyLink(AppCompatActivity a, LibraryData.Game g) {
        Ui.copy(a, g.title(), link(g));
        Notify.say(a, Notify.COPY, R.string.game_link_copied);
    }

    static void togglePin(AppCompatActivity a, LibraryData.Game g) {
        Store store = Store.get(a);
        if (store.game(g.placeId) != null) {
            store.unpin(g.placeId);
            Notify.say(a, Notify.LIBRARY, a.getString(R.string.game_unpinned, g.title()));
            return;
        }
        store.pin(new Store.Game(g.placeId, g.universeId, Store.clip(g.name, 200), g.iconUrl == null ? "" : g.iconUrl, System.currentTimeMillis()));
        Notify.say(a, Notify.LIBRARY, a.getString(R.string.library_pinned_toast, g.title()));
    }

    static void remove(AppCompatActivity a, LibraryData.Game g) {
        Store.get(a).forget(g.placeId);
        Notify.say(a, Notify.LIBRARY, a.getString(R.string.library_removed, g.title()));
    }

    static String players(Context c, LibraryData.Game g) {
        String playing = c.getString(R.string.game_playing, HomeFeed.count(g.playing));
        return g.likePercent < 0 ? playing : playing + " \u00b7 " + g.likePercent + "%";
    }

    static String played(Context c, long time) {
        if (time <= 0) return c.getString(R.string.library_never);
        if (DateUtils.isToday(time)) return c.getString(R.string.game_played_today);
        if (DateUtils.isToday(time + DAY)) return c.getString(R.string.game_played_yesterday);
        return c.getString(R.string.game_played_on, DateFormat.getDateInstance(DateFormat.MEDIUM).format(time));
    }

    static String updated(Context c, long time) {
        if (time <= 0) return "";
        long days = (System.currentTimeMillis() - time) / DAY;
        if (days < 1) return c.getString(R.string.library_updated_today);
        if (days < 2) return c.getString(R.string.library_updated_yesterday);
        if (days < 30) return c.getResources().getQuantityString(R.plurals.library_updated_days, (int) days, (int) days);
        return c.getString(R.string.library_updated_on, DateFormat.getDateInstance(DateFormat.MEDIUM).format(time));
    }

    private static void pin(TextView title, boolean pinned) {
        Drawable pin = pinned ? ContextCompat.getDrawable(title.getContext(), R.drawable.ic_pin) : null;
        if (pin != null) {
            pin = pin.mutate();
            int size = Ui.dp(title.getContext(), 14);
            pin.setBounds(0, 0, size, size);
            pin.setTint(Ui.attr(title.getContext(), androidx.appcompat.R.attr.colorPrimary));
        }
        title.setCompoundDrawablesRelative(null, null, pin, null);
    }
}
