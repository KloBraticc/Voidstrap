package com.voidstrap.android;

import android.content.Context;
import android.os.Bundle;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.LinearLayout;
import android.widget.TextView;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;

import com.google.android.material.button.MaterialButton;
import com.google.android.material.imageview.ShapeableImageView;
import com.google.android.material.textfield.TextInputEditText;

import java.io.IOException;
import java.text.NumberFormat;
import java.util.ArrayList;
import java.util.List;

public final class MonthFragment extends Page {
    private static final long[] CHECK_MS = {1500, 4000, 6000, 10000, 15000, 30000};
    private static final int TOP = 10;

    private Month month;
    private boolean failed;
    private boolean voting;
    private boolean all;
    private int checks;
    private String query = "";
    private List<LibraryData.Game> found;
    private int searchSeq;
    private int loadSeq;
    private final Runnable search = this::search;
    private final Runnable check = () -> load(true);

    public MonthFragment() {
        super(R.layout.fragment_month);
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        TextInputEditText field = v.findViewById(R.id.month_search);
        field.addTextChangedListener(new LibraryFragment.Watcher(() -> {
            query = field.getText() == null ? "" : field.getText().toString().trim();
            found = null;
            store.main.removeCallbacks(search);
            store.main.postDelayed(search, query.isEmpty() ? 0 : 400);
        }));
    }

    @Override
    public void onStart() {
        super.onStart();
        checks = 0;
        load(voting);
    }

    @Override
    public void onStop() {
        store.main.removeCallbacks(check);
        super.onStop();
    }

    @Override
    public void onDestroyView() {
        store.main.removeCallbacks(search);
        super.onDestroyView();
    }

    @Override
    protected void refresh() {
        render();
    }

    private void load(boolean fresh) {
        Context app = requireContext().getApplicationContext();
        int seq = ++loadSeq;
        store.work.execute(() -> {
            Month got = null;
            try {
                got = Month.load(app, fresh);
            } catch (IOException | RuntimeException e) {
                android.util.Log.w("Voidstrap", "Game of the Month failed", e);
            }
            Month m = got;
            store.main.post(() -> {
                if (seq != loadSeq || getView() == null) return;
                failed = m == null;
                if (m != null) month = m;
                if (voting && month != null && month.mine > 0) {
                    voting = false;
                    Notify.say(host(), Notify.GENERAL, R.string.month_counted);
                }
                if (voting && checks < CHECK_MS.length && getLifecycle().getCurrentState().isAtLeast(androidx.lifecycle.Lifecycle.State.STARTED)) {
                    store.main.postDelayed(check, CHECK_MS[checks++]);
                }
                render();
            });
        });
    }

    private void search() {
        int seq = ++searchSeq;
        String text = query;
        if (text.isEmpty()) {
            render();
            return;
        }
        render();
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            List<LibraryData.Game> games = LibraryData.find(app, text);
            store.main.post(() -> {
                if (seq != searchSeq || getView() == null) return;
                found = games == null ? new ArrayList<>() : games;
                render();
            });
        });
    }

    private void render() {
        View v = getView();
        if (v == null) return;
        LinearLayout top = v.findViewById(R.id.month_top);
        LinearLayout list = v.findViewById(R.id.month_list);
        top.removeAllViews();
        list.removeAllViews();
        View box = v.findViewById(R.id.month_search_box);
        box.setVisibility(month != null && (month.canVote() || !query.isEmpty()) ? View.VISIBLE : View.GONE);
        if (month == null) {
            note(top, getString(failed ? R.string.month_failed : R.string.month_loading));
            if (failed) button(top, R.string.common_retry, R.drawable.ic_arrow_sync, () -> load(true));
            return;
        }
        if (month.winner != null) winner(top, month.winner);
        LinearLayout state = SettingRows.section(top, getString(R.string.month_vote_title));
        Month.Entry voted = month.find(month.mine);
        Row row = Row.inflate(state);
        row.set(voted != null ? R.drawable.ic_checkmark_circle : R.drawable.ic_vote, voted != null ? getString(R.string.month_voted, voted.name) : month.until(requireContext()),
                voted != null ? month.until(requireContext()) : month.running() ? getString(R.string.month_rules, NumberFormat.getIntegerInstance().format(month.minVisits)) : getString(R.string.month_closed));
        row.title.setMaxLines(3);
        row.detail.setMaxLines(6);
        row.view.setClickable(false);
        row.view.setFocusable(false);
        state.addView(row.view);
        if (month.running() && month.mine <= 0 && !month.open) note(top, getString(R.string.month_unavailable));
        if (!query.isEmpty()) {
            results(list);
            return;
        }
        LinearLayout board = SettingRows.section(list, getString(R.string.month_board));
        if (month.games.isEmpty()) note(board, getString(R.string.month_empty));
        int count = all ? month.games.size() : Math.min(TOP, month.games.size());
        for (int i = 0; i < count; i++) {
            Month.Entry e = month.games.get(i);
            entry(board, e, (i + 1) + ". " + e.name, true);
        }
        if (count < month.games.size()) button(list, R.string.home_show_more, 0, () -> {
            all = true;
            render();
        });
    }

    private void results(LinearLayout list) {
        LinearLayout body = SettingRows.section(list, getString(R.string.search_games));
        if (found == null) {
            note(body, getString(R.string.search_loading));
            return;
        }
        for (LibraryData.Game g : found) {
            Month.Entry e = month.find(g.universeId);
            if (e == null && g.visits < month.minVisits) continue;
            if (e == null) {
                e = new Month.Entry();
                e.universeId = g.universeId;
                e.name = g.title();
                e.icon = g.iconUrl;
                e.visits = g.visits;
            }
            entry(body, e, e.name, false);
        }
        if (body.getChildCount() == 0) note(body, getString(R.string.month_no_match, NumberFormat.getIntegerInstance().format(month.minVisits)));
    }

    private void entry(LinearLayout parent, Month.Entry e, String title, boolean votes) {
        Row row = Row.inflate(parent);
        String visits = getString(R.string.month_visits, HomeFeed.count(e.visits));
        String count = getResources().getQuantityString(R.plurals.month_votes, (int) Math.min(Integer.MAX_VALUE, e.votes), NumberFormat.getIntegerInstance().format(e.votes));
        row.set(R.drawable.ic_games, title, votes || e.votes > 0 ? count + " \u00b7 " + visits : visits);
        Ui.name(row.title, title);
        if (e.icon != null) row.showImage(e.icon, R.drawable.ic_games);
        row.view.setOnClickListener(x -> ((MainActivity) host()).openGame(e.game()));
        if (e.universeId == month.mine) {
            row.badge.setText(R.string.month_your_vote);
            row.badge.setVisibility(View.VISIBLE);
        } else if (month.canVote()) {
            row.action.setText(R.string.month_vote);
            row.action.setContentDescription(getString(R.string.month_vote_for, e.name));
            row.action.setVisibility(View.VISIBLE);
            row.action.setOnClickListener(x -> vote(e));
        }
        parent.addView(row.view);
    }

    private void vote(Month.Entry e) {
        voting = true;
        checks = 0;
        Notify.toast(requireContext(), null, R.string.month_browser);
        Ui.openWeb(requireContext(), Month.PAGE + e.universeId);
    }

    private void winner(LinearLayout root, Month.Entry e) {
        View card = LayoutInflater.from(requireContext()).inflate(R.layout.item_winner, root, false);
        ShapeableImageView image = card.findViewById(R.id.winner_image);
        Net.image(image, e.icon, 0, Ui.dp(requireContext(), 96));
        Ui.name(card.findViewById(R.id.winner_name), e.name);
        ((TextView) card.findViewById(R.id.winner_votes)).setText(getResources().getQuantityString(R.plurals.month_votes, (int) Math.min(Integer.MAX_VALUE, e.votes), NumberFormat.getIntegerInstance().format(e.votes)));
        View.OnClickListener open = x -> ((MainActivity) host()).openGame(e.game());
        card.setOnClickListener(open);
        card.findViewById(R.id.winner_open).setOnClickListener(open);
        root.addView(card);
    }

    private void note(LinearLayout parent, String text) {
        TextView t = new TextView(requireContext());
        t.setTextAppearance(R.style.TextAppearance_Voidstrap_RowSummary);
        t.setText(text);
        int pad = Ui.dp(requireContext(), 16);
        t.setPadding(pad, Ui.dp(requireContext(), 12), pad, Ui.dp(requireContext(), 12));
        parent.addView(t);
    }

    private void button(LinearLayout parent, int text, int icon, Runnable run) {
        MaterialButton b = (MaterialButton) LayoutInflater.from(requireContext()).inflate(R.layout.view_button, parent, false);
        b.setText(text);
        if (icon != 0) b.setIconResource(icon);
        b.setOnClickListener(x -> run.run());
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.gravity = android.view.Gravity.CENTER_HORIZONTAL;
        lp.topMargin = Ui.dp(requireContext(), 12);
        parent.addView(b, lp);
    }
}
