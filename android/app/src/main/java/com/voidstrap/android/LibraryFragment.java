package com.voidstrap.android;

import android.content.Context;
import android.os.Bundle;
import android.os.SystemClock;
import android.text.format.DateUtils;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.view.inputmethod.EditorInfo;
import android.widget.FrameLayout;
import android.widget.TextView;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.appcompat.app.AlertDialog;
import androidx.recyclerview.widget.GridLayoutManager;
import androidx.recyclerview.widget.RecyclerView;

import com.google.android.material.button.MaterialButton;
import com.google.android.material.textfield.TextInputEditText;
import com.google.android.material.textfield.TextInputLayout;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

public final class LibraryFragment extends Page {
    static final int ADD = 5;
    static String incoming;

    private static final int PINNED = 1;
    private static final int PLAYED = 2;
    private static final int UPDATED = 3;
    private static final int EVENTS = 4;
    private static final int[] FILTERS = {R.string.library_all, R.string.library_pinned, R.string.library_recent, R.string.library_whats_new, R.string.library_events};
    private static final long STALE_MS = 5 * DateUtils.MINUTE_IN_MILLIS;

    private final Map<Long, LibraryData.Game> known = new HashMap<>();
    private final Adapter adapter = new Adapter();
    private List<LibraryData.Game> games = new ArrayList<>();
    private List<LibraryData.Event> events = new ArrayList<>();
    private int filter;
    private String query = "";
    private String loadedSignature = "";
    private long loadedAt;
    private int loadSeq;
    private int retries;
    private final Runnable retry = () -> {
        if (getView() != null) load(true);
    };
    private final Runnable applySearch = this::render;

    public LibraryFragment() {
        super(R.layout.fragment_library);
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        RecyclerView list = v.findViewById(R.id.lib_list);
        list.setLayoutManager(new GridLayoutManager(requireContext(), Cards.columns(requireContext())));
        list.setAdapter(adapter);
        list.setItemAnimator(null);
        Chips.fill(v.findViewById(R.id.lib_chips), FILTERS, filter, i -> {
            filter = i;
            render();
            list.scrollToPosition(0);
        });
        v.findViewById(R.id.lib_add).setOnClickListener(x -> addGame(""));
        TextInputEditText search = v.findViewById(R.id.lib_search);
        search.addTextChangedListener(new Watcher(() -> {
            query = search.getText() == null ? "" : search.getText().toString().trim().toLowerCase(Locale.ROOT);
            store.main.removeCallbacks(applySearch);
            store.main.postDelayed(applySearch, 150);
        }));
    }

    @Override
    public void onDestroyView() {
        store.main.removeCallbacks(applySearch);
        store.main.removeCallbacks(retry);
        super.onDestroyView();
    }

    @Override
    protected void open(int section) {
        if (section == ADD) addGame("");
        else Chips.select(requireView().findViewById(R.id.lib_chips), section);
    }

    @Override
    protected void refresh() {
        if (incoming != null) {
            String text = incoming;
            incoming = null;
            addGame(text);
        }
        load(SystemClock.elapsedRealtime() - loadedAt > STALE_MS);
    }

    private void load(boolean force) {
        List<LibraryData.Game> base = LibraryData.base(store);
        for (LibraryData.Game g : base) carry(g, known.get(g.placeId));
        games = base;
        render();
        StringBuilder sig = new StringBuilder();
        for (LibraryData.Game g : base) sig.append(g.placeId).append(g.pinned ? 'p' : 'h').append(',');
        if (!force && sig.toString().equals(loadedSignature)) return;
        if (!sig.toString().equals(loadedSignature)) retries = 0;
        loadedSignature = sig.toString();
        loadedAt = SystemClock.elapsedRealtime();
        store.main.removeCallbacks(retry);
        int seq = ++loadSeq;
        Context app = requireContext().getApplicationContext();
        List<LibraryData.Game> copy = LibraryData.base(store);
        for (LibraryData.Game g : copy) carry(g, known.get(g.placeId));
        store.work.execute(() -> {
            LibraryData.enrich(app, copy);
            List<LibraryData.Game> order = new ArrayList<>(copy);
            order.sort((x, y) -> x.pinned != y.pinned ? (x.pinned ? -1 : 1) : Long.compare(y.lastPlayed, x.lastPlayed));
            List<LibraryData.Event> found = LibraryData.events(app, order);
            store.main.post(() -> {
                if (seq != loadSeq || getView() == null) return;
                for (LibraryData.Game g : copy) known.put(g.placeId, g);
                for (LibraryData.Game g : games) carry(g, known.get(g.placeId));
                events = found;
                savePinMeta();
                render();
                boolean missing = false;
                for (LibraryData.Game g : copy) missing |= g.name.isEmpty() || g.iconUrl == null;
                if (missing && retries < 3) store.main.postDelayed(retry, 5000L << (2 * retries++));
            });
        });
    }

    private static void carry(LibraryData.Game to, LibraryData.Game from) {
        if (from == null) return;
        if (to.universeId <= 0) to.universeId = from.universeId;
        if (from.name != null && !from.name.isEmpty()) to.name = from.name;
        if (from.iconUrl != null) to.iconUrl = from.iconUrl;
        to.thumbUrl = from.thumbUrl;
        to.creator = from.creator;
        to.description = from.description;
        to.genre = from.genre;
        to.playing = from.playing;
        to.visits = from.visits;
        to.maxPlayers = from.maxPlayers;
        to.created = from.created;
        to.updated = from.updated;
        to.likePercent = from.likePercent;
    }

    private void savePinMeta() {
        boolean changed = false;
        for (Store.Game p : store.library) {
            LibraryData.Game g = known.get(p.placeId);
            if (g == null) continue;
            if (!g.name.isEmpty() && !g.name.equals(p.name)) {
                p.name = Store.clip(g.name, 200);
                changed = true;
            }
            if (g.iconUrl != null && !g.iconUrl.equals(p.iconUrl)) {
                p.iconUrl = g.iconUrl;
                changed = true;
            }
            if (g.universeId > 0 && p.universeId != g.universeId) {
                p.universeId = g.universeId;
                changed = true;
            }
        }
        if (changed) store.saveLibrary();
    }

    private List<Object> shown() {
        List<Object> out = new ArrayList<>();
        if (filter == EVENTS) {
            for (LibraryData.Event e : events) if ((e.title + " " + e.subtitle).toLowerCase(Locale.ROOT).contains(query)) out.add(e);
            return out;
        }
        long cutoff = System.currentTimeMillis() - 30 * DateUtils.DAY_IN_MILLIS;
        List<LibraryData.Game> found = new ArrayList<>();
        for (LibraryData.Game g : games) {
            if (!g.title().toLowerCase(Locale.ROOT).contains(query) && !String.valueOf(g.placeId).contains(query)) continue;
            if (filter == PINNED && !g.pinned || filter == PLAYED && g.lastPlayed <= 0 || filter == UPDATED && g.updated < cutoff) continue;
            found.add(g);
        }
        found.sort((x, y) -> {
            if (filter == UPDATED) return Long.compare(y.updated, x.updated);
            if (filter == 0 && x.pinned != y.pinned) return x.pinned ? -1 : 1;
            return x.lastPlayed != y.lastPlayed ? Long.compare(y.lastPlayed, x.lastPlayed) : x.title().compareToIgnoreCase(y.title());
        });
        out.addAll(found);
        return out;
    }

    private String line(LibraryData.Game g) {
        if (filter == PLAYED) return Cards.played(requireContext(), g.lastPlayed);
        if (filter == UPDATED) return Cards.updated(requireContext(), g.updated);
        return g.creator.isEmpty() ? "" : Cards.players(requireContext(), g);
    }

    private void render() {
        if (getView() == null) return;
        List<Object> rows = shown();
        adapter.set(rows);
        View empty = requireView().findViewById(R.id.lib_empty);
        empty.setVisibility(rows.isEmpty() ? View.VISIBLE : View.GONE);
        if (!rows.isEmpty()) return;
        boolean none = games.isEmpty();
        ((android.widget.ImageView) empty.findViewById(R.id.empty_icon)).setImageResource(none ? R.drawable.ic_games : R.drawable.ic_search);
        ((TextView) empty.findViewById(R.id.empty_text)).setText(none ? R.string.library_empty_all
                : !query.isEmpty() ? R.string.library_no_match
                : filter == EVENTS ? R.string.library_no_events
                : R.string.library_no_filter);
        MaterialButton action = empty.findViewById(R.id.empty_action);
        action.setVisibility(none ? View.VISIBLE : View.GONE);
        action.setText(R.string.library_add_game);
        action.setOnClickListener(x -> addGame(""));
    }

    private void addGame(String text) {
        FrameLayout box = new FrameLayout(requireContext());
        int pad = Ui.dp(requireContext(), 24);
        box.setPadding(pad, Ui.dp(requireContext(), 8), pad, 0);
        TextInputLayout layout = new TextInputLayout(requireContext());
        layout.setHint(getString(R.string.library_add_hint));
        TextInputEditText input = new TextInputEditText(layout.getContext());
        input.setSingleLine(true);
        input.setImeOptions(EditorInfo.IME_ACTION_DONE);
        input.setText(text);
        layout.addView(input);
        box.addView(layout);
        Ui.clearErrorOnEdit(layout, input);
        AlertDialog d = Ui.alert(requireContext())
                .setTitle(R.string.library_add_game)
                .setMessage(R.string.library_add_body)
                .setView(box)
                .setPositiveButton(R.string.library_add_short, null)
                .setNegativeButton(R.string.common_cancel, null)
                .show();
        View add = d.getButton(AlertDialog.BUTTON_POSITIVE);
        add.setOnClickListener(x -> submit(d, add, layout, input));
        input.setOnEditorActionListener((tv, action, ev) -> {
            if (action != EditorInfo.IME_ACTION_DONE) return false;
            submit(d, add, layout, input);
            return true;
        });
        if (text.isEmpty()) Ui.focus(d, input);
        else submit(d, add, layout, input);
    }

    private void submit(AlertDialog d, View add, TextInputLayout layout, TextInputEditText input) {
        String text = input.getText() == null ? "" : input.getText().toString().trim();
        Deeplink link = text.isEmpty() ? null : Deeplink.findIn(text);
        if (link == null) {
            layout.setError(getString(R.string.library_add_invalid));
            return;
        }
        if (!link.isPlace()) {
            d.dismiss();
            Actions.launch(host(), link, getString(R.string.library_share_link));
            return;
        }
        add.setEnabled(false);
        Net.meta(requireContext(), link.placeId, m -> {
            if (!d.isShowing()) return;
            add.setEnabled(true);
            if (m == null) {
                layout.setError(getString(R.string.library_add_failed));
                return;
            }
            d.dismiss();
            LibraryData.Game g = new LibraryData.Game();
            g.placeId = link.placeId;
            g.universeId = m.universeId;
            g.name = m.name == null ? "" : Store.clip(m.name, 200);
            g.iconUrl = m.iconUrl;
            if (store.game(g.placeId) == null) store.pin(new Store.Game(g.placeId, g.universeId, g.name, g.iconUrl == null ? "" : g.iconUrl, System.currentTimeMillis()));
            Notify.say(host(), Notify.LIBRARY, getString(R.string.library_added, g.title()));
            ((MainActivity) host()).openGame(g);
        });
    }

    private final class Adapter extends RecyclerView.Adapter<RecyclerView.ViewHolder> {
        private List<Object> rows = Collections.emptyList();
        private List<String> keys = Collections.emptyList();

        void set(List<Object> next) {
            List<String> nextKeys = new ArrayList<>();
            for (Object row : next) {
                if (row instanceof LibraryData.Event) nextKeys.add(((LibraryData.Event) row).id);
                else {
                    LibraryData.Game g = (LibraryData.Game) row;
                    nextKeys.add(g.placeId + "|" + g.pinned + "|" + g.title() + "|" + g.thumbUrl + "|" + g.iconUrl + "|" + line(g));
                }
            }
            rows = next;
            if (nextKeys.equals(keys)) return;
            keys = nextKeys;
            notifyDataSetChanged();
        }

        @Override
        public int getItemCount() {
            return rows.size();
        }

        @NonNull
        @Override
        public RecyclerView.ViewHolder onCreateViewHolder(@NonNull ViewGroup parent, int type) {
            View v = LayoutInflater.from(parent.getContext()).inflate(R.layout.item_game_tile, parent, false);
            RecyclerView.LayoutParams lp = new RecyclerView.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            int gap = Ui.dp(parent.getContext(), 4);
            lp.setMargins(gap, gap, gap, 0);
            v.setLayoutParams(lp);
            return new RecyclerView.ViewHolder(v) {
            };
        }

        @Override
        public void onBindViewHolder(@NonNull RecyclerView.ViewHolder h, int position) {
            Object row = rows.get(position);
            if (row instanceof LibraryData.Event) Cards.event(h.itemView, host(), (LibraryData.Event) row);
            else Cards.bind(h.itemView, host(), (LibraryData.Game) row, line((LibraryData.Game) row));
        }
    }

    static final class Watcher implements android.text.TextWatcher {
        private final Runnable r;

        Watcher(Runnable r) {
            this.r = r;
        }

        @Override
        public void beforeTextChanged(CharSequence s, int a, int b, int c) {
        }

        @Override
        public void onTextChanged(CharSequence s, int a, int b, int c) {
        }

        @Override
        public void afterTextChanged(android.text.Editable s) {
            r.run();
        }
    }
}
