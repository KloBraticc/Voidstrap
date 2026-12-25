package com.voidstrap.android;

import android.content.Context;
import android.os.Bundle;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.LinearLayout;
import android.widget.TextView;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.appcompat.app.AlertDialog;

import com.google.android.material.button.MaterialButton;
import com.google.android.material.textfield.TextInputEditText;
import com.google.android.material.textfield.TextInputLayout;

import java.text.DateFormat;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

public final class GameFragment extends Page {
    private static final int SHORT_LINES = 5;

    private final Map<Long, List<LibraryData.Pass>> passes = new HashMap<>();
    private LibraryData.Game game;
    private String drawn = "";

    public GameFragment() {
        super(R.layout.fragment_game);
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        drawn = "";
        show(((MainActivity) host()).openedGame());
    }

    void show(LibraryData.Game g) {
        if (g == null) return;
        game = g;
        refresh();
        requireView().scrollTo(0, 0);
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            LibraryData.enrich(app, Collections.singletonList(g));
            List<LibraryData.Pass> found = passes.containsKey(g.universeId) || g.universeId <= 0 ? null : LibraryData.passes(app, g.universeId);
            store.main.post(() -> {
                if (found != null) passes.put(g.universeId, found);
                if (game == g && getView() != null) refresh();
            });
        });
    }

    @Override
    protected void refresh() {
        LibraryData.Game g = game;
        if (g == null) return;
        boolean pinned = store.game(g.placeId) != null;
        boolean saved = Cards.saved(requireContext(), g);
        List<LibraryData.Pass> shop = passes.get(g.universeId);
        String state = g.json() + "|" + pinned + "|" + saved + "|" + store.history.size() + "|" + (shop == null ? -1 : shop.size());
        if (state.equals(drawn)) return;
        drawn = state;
        View v = requireView();
        Net.image(v.findViewById(R.id.game_thumb), g.thumbUrl != null ? g.thumbUrl : g.iconUrl, 0, Ui.dp(requireContext(), 640));
        Ui.name(v.findViewById(R.id.game_name), g.title());
        TextView creator = v.findViewById(R.id.game_creator);
        creator.setText(g.creator.isEmpty() ? "" : getString(R.string.library_by, g.creator));
        creator.setVisibility(g.creator.isEmpty() ? View.GONE : View.VISIBLE);
        v.findViewById(R.id.game_play).setOnClickListener(x -> Cards.play(host(), g));
        v.findViewById(R.id.game_play).setEnabled(g.placeId > 0);
        MaterialButton pin = v.findViewById(R.id.game_pin);
        pin.setText(pinned ? R.string.library_unpin : R.string.library_pin);
        pin.setEnabled(g.placeId > 0);
        pin.setOnClickListener(x -> Cards.togglePin(host(), g));
        LinearLayout stats = v.findViewById(R.id.game_stats);
        stats.removeAllViews();
        stat(stats, R.string.game_stat_playing, HomeFeed.count(g.playing));
        stat(stats, R.string.game_stat_rating, g.likePercent < 0 ? "?" : g.likePercent + "%");
        stat(stats, R.string.library_visits, HomeFeed.count(g.visits));
        LinearLayout root = v.findViewById(R.id.game_sections);
        root.removeAllViews();
        int inset = getResources().getDimensionPixelSize(R.dimen.vs_page_inset);
        root.setPadding(inset, 0, inset, 0);
        ((ViewGroup.MarginLayoutParams) root.getLayoutParams()).setMargins(-inset, 0, -inset, 0);
        about(root, g);
        if (shop != null && !shop.isEmpty()) shop(root, shop);
        options(root, g, saved);
        LiveTranslator.translateTree(v);
    }

    private void stat(LinearLayout parent, int label, String value) {
        Context c = requireContext();
        LinearLayout box = new LinearLayout(c);
        box.setOrientation(LinearLayout.VERTICAL);
        TextView v = new TextView(c);
        v.setTextAppearance(R.style.TextAppearance_Voidstrap_Section);
        v.setText(value);
        v.setGravity(Gravity.CENTER_HORIZONTAL);
        TextView l = new TextView(c);
        l.setTextAppearance(R.style.TextAppearance_Voidstrap_RowSummary);
        l.setText(label);
        l.setGravity(Gravity.CENTER_HORIZONTAL);
        box.addView(v);
        box.addView(l);
        parent.addView(box, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
    }

    private void about(LinearLayout root, LibraryData.Game g) {
        LinearLayout body = SettingRows.section(root, getString(R.string.library_about));
        if (!g.description.trim().isEmpty()) {
            TextView text = new TextView(requireContext());
            text.setTextAppearance(R.style.TextAppearance_Voidstrap_Body);
            text.setText(g.description.trim());
            text.setMaxLines(SHORT_LINES);
            text.setEllipsize(TextUtils.TruncateAt.END);
            text.setPadding(Ui.dp(requireContext(), 16), Ui.dp(requireContext(), 10), Ui.dp(requireContext(), 16), Ui.dp(requireContext(), 10));
            text.setBackgroundResource(R.drawable.vs_row);
            text.setOnClickListener(x -> text.setMaxLines(text.getMaxLines() == SHORT_LINES ? Integer.MAX_VALUE : SHORT_LINES));
            body.addView(text);
        }
        DateFormat date = DateFormat.getDateInstance(DateFormat.MEDIUM);
        fact(body, R.string.library_genre, g.genre);
        fact(body, R.string.library_max_players, g.maxPlayers > 0 ? String.valueOf(g.maxPlayers) : "");
        fact(body, R.string.library_updated, g.updated > 0 ? date.format(g.updated) : "");
        fact(body, R.string.library_created, g.created > 0 ? date.format(g.created) : "");
        long last = 0;
        int plays = 0;
        for (Store.Launch l : store.history) {
            if (l.placeId != g.placeId || !LibraryData.played(l)) continue;
            last = Math.max(last, l.time);
            plays++;
        }
        if (plays > 0) {
            fact(body, R.string.game_last_played, date.format(last));
            fact(body, R.string.game_times_played, String.valueOf(plays));
        }
        if (body.getChildCount() == 0) fact(body, R.string.library_genre, getString(R.string.library_unknown));
    }

    private void fact(LinearLayout body, int label, String value) {
        if (value.isEmpty()) return;
        TextView v = new TextView(requireContext());
        v.setTextAppearance(R.style.TextAppearance_Voidstrap_RowSummary);
        v.setText(value);
        LinearLayout row = SettingRows.row(body, getString(label), null, v);
        row.setMinimumHeight(Ui.dp(requireContext(), 40));
        row.setBackground(null);
    }

    private void shop(LinearLayout root, List<LibraryData.Pass> shop) {
        Cards.header(root, R.string.game_passes, 0, null).setPaddingRelative(Ui.dp(requireContext(), 4), Ui.dp(requireContext(), 12), 0, 0);
        List<View> cells = new ArrayList<>();
        LayoutInflater inf = LayoutInflater.from(requireContext());
        for (LibraryData.Pass p : shop) {
            View card = inf.inflate(R.layout.item_catalog_card, root, false);
            Net.image(card.findViewById(R.id.catalog_image), p.iconUrl, R.color.vs_subtle, Ui.dp(requireContext(), 150));
            ((TextView) card.findViewById(R.id.catalog_name)).setText(p.name);
            ((TextView) card.findViewById(R.id.catalog_creator)).setText(p.price);
            card.setContentDescription(getString(R.string.pair, p.name, p.price));
            card.setOnClickListener(x -> Actions.openInRoblox(host(), "https://www.roblox.com/game-pass/" + p.id));
            cells.add(card);
        }
        Cards.carousel(root, cells);
    }

    private void options(LinearLayout root, LibraryData.Game g, boolean saved) {
        if (g.placeId <= 0) return;
        LinearLayout body = SettingRows.section(root, getString(R.string.common_more));
        option(body, R.drawable.ic_server, R.string.library_join_server, () -> joinServer(g));
        if (Shortcuts.pinSupported(requireContext())) {
            option(body, R.drawable.ic_phone_add, R.string.library_add_shortcut, () -> Shortcuts.request(host(), Deeplink.place(g.placeId, null, null), g.title(), g.iconUrl));
        }
        option(body, R.drawable.ic_copy, R.string.game_copy_link, () -> Cards.copyLink(host(), g));
        option(body, R.drawable.ic_globe, R.string.library_open_page, () -> Actions.openInRoblox(host(), Cards.link(g)));
        if (saved) option(body, R.drawable.ic_delete, R.string.library_remove_menu, () -> Cards.remove(host(), g));
    }

    private void option(LinearLayout body, int icon, int title, Runnable run) {
        Row row = Row.inflate(body);
        row.set(icon, getString(title), null);
        row.view.setOnClickListener(x -> run.run());
        body.addView(row.view);
    }

    private void joinServer(LibraryData.Game g) {
        LinearLayout box = new LinearLayout(requireContext());
        box.setOrientation(LinearLayout.VERTICAL);
        int pad = Ui.dp(requireContext(), 24);
        box.setPadding(pad, Ui.dp(requireContext(), 8), pad, 0);
        TextInputLayout linkLayout = new TextInputLayout(requireContext());
        linkLayout.setHint(getString(R.string.library_link_hint));
        TextInputEditText link = new TextInputEditText(linkLayout.getContext());
        link.setSingleLine(true);
        linkLayout.addView(link);
        TextInputLayout instanceLayout = new TextInputLayout(requireContext());
        instanceLayout.setHint(getString(R.string.library_instance_hint));
        TextInputEditText instance = new TextInputEditText(instanceLayout.getContext());
        instance.setSingleLine(true);
        instanceLayout.addView(instance);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = Ui.dp(requireContext(), 8);
        box.addView(linkLayout);
        box.addView(instanceLayout, lp);
        AlertDialog d = Ui.alert(requireContext())
                .setTitle(R.string.library_join_server)
                .setView(box)
                .setPositiveButton(R.string.library_play, null)
                .setNegativeButton(R.string.common_cancel, null)
                .show();
        d.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(x -> {
            String code = link.getText() == null ? "" : link.getText().toString().trim();
            String inst = instance.getText() == null ? "" : instance.getText().toString().trim();
            linkLayout.setError(null);
            instanceLayout.setError(null);
            if (!code.isEmpty() && !inst.isEmpty()) {
                instanceLayout.setError(getString(R.string.library_exclusive_link));
                return;
            }
            Deeplink dl = Deeplink.place(g.placeId, inst, code);
            if (dl == null) {
                if (!code.isEmpty()) linkLayout.setError(getString(R.string.library_invalid_link));
                else instanceLayout.setError(getString(R.string.library_invalid_instance));
                return;
            }
            d.dismiss();
            Actions.launch(host(), dl, g.title());
        });
    }
}
