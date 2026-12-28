package com.voidstrap.android;

import android.content.Context;
import android.os.Bundle;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.ImageView;
import android.widget.TextView;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.recyclerview.widget.LinearLayoutManager;
import androidx.recyclerview.widget.RecyclerView;

import com.google.android.material.textfield.TextInputEditText;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.IdentityHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

public final class SearchFragment extends Page {
    private static final int GROUP = 0;
    private static final int ROW = 1;
    private static final long FIND_DELAY_MS = 500;
    private static final int FIND_MIN = 2;
    private static final int GAMES_MAX = 12;
    private static final int NONE = -1;
    private static final double[] FEATURE_WEIGHTS = {1, 0.95, 0.55, 0.42, 0.4};
    private static final double[] GAME_WEIGHTS = {1, 0.6};

    private static final class Feature {
        final int page;
        final int section;
        final int icon;
        final int title;
        final int body;
        String where = "";
        final SearchText[] texts = new SearchText[FEATURE_WEIGHTS.length];

        Feature(int page, int section, int icon, int title, int body) {
            this.page = page;
            this.section = section;
            this.icon = icon;
            this.title = title;
            this.body = body;
        }
    }

    private static final class Suggestion {
        final String text;

        Suggestion(String text) {
            this.text = text;
        }
    }

    private enum Retry {GAMES}

    private final Adapter adapter = new Adapter();
    private List<Feature> features = Collections.emptyList();
    private List<LibraryData.Game> found = Collections.emptyList();
    private SearchWords words = SearchWords.EMPTY;
    private SearchQuery query = new SearchQuery("", words);
    private String foundFor = "";
    private boolean failed;
    private TextInputEditText field;
    private String language = "";
    private final Runnable find = this::find;

    public SearchFragment() {
        super(R.layout.fragment_search);
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        RecyclerView list = v.findViewById(R.id.search_results);
        list.setLayoutManager(new LinearLayoutManager(requireContext()));
        list.setItemAnimator(null);
        list.setAdapter(adapter);
        field = v.findViewById(R.id.search_field);
        field.addTextChangedListener(new LibraryFragment.Watcher(() -> {
            read();
            store.main.removeCallbacks(find);
            if (findable()) store.main.postDelayed(find, FIND_DELAY_MS);
            render();
            list.scrollToPosition(0);
        }));
        field.setOnEditorActionListener((t, action, event) -> {
            Ui.hideKeyboard(field);
            return true;
        });
    }

    private void read() {
        query = new SearchQuery(field.getText() == null ? "" : field.getText().toString(), words);
    }

    private boolean findable() {
        return query.text.length() >= FIND_MIN;
    }

    private void type(String text) {
        field.setText(text);
        field.setSelection(text.length());
    }

    void focus() {
        field.selectAll();
        field.post(() -> Ui.showKeyboard(field));
    }

    @Override
    public void onHiddenChanged(boolean hidden) {
        super.onHiddenChanged(hidden);
        if (hidden && getView() != null) Ui.hideKeyboard(field);
    }

    @Override
    public void onDestroyView() {
        store.main.removeCallbacks(find);
        field = null;
        super.onDestroyView();
    }

    @Override
    protected void refresh() {
        String lang = Translator.language(store);
        if (features.isEmpty() || !lang.equals(language)) {
            language = lang;
            features = index(requireContext());
        }
        if (words == SearchWords.EMPTY) loadWords();
        render();
    }

    private void loadWords() {
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            SearchWords ready = SearchWords.load(app);
            store.main.post(() -> {
                if (ready == SearchWords.EMPTY || getView() == null) return;
                words = ready;
                read();
                render();
            });
        });
    }

    private void find() {
        String wanted = query.text;
        failed = false;
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            List<LibraryData.Game> games = LibraryData.find(app, wanted);
            store.main.post(() -> {
                if (!wanted.equals(query.text) || getView() == null) return;
                failed = games == null;
                found = failed ? Collections.emptyList() : games;
                foundFor = wanted;
                render();
            });
        });
    }

    private void retry() {
        foundFor = "";
        find();
        render();
    }

    private void render() {
        if (getView() == null) return;
        List<Object> rows = new ArrayList<>();
        if (query.isEmpty()) {
            String group = "";
            for (Feature f : features) {
                if (!f.where.equals(group)) rows.add(group = f.where);
                rows.add(f);
            }
            adapter.set(rows);
            return;
        }
        List<Feature> best = features(query, false);
        List<LibraryData.Game> games = games(query, false);
        if (best.isEmpty() && games.isEmpty()) {
            best = features(query, true);
            games = games(query, true);
            String better = !best.isEmpty() ? query.corrected(best.get(0).texts) : !games.isEmpty() ? query.corrected(texts(games.get(0))) : null;
            if (better != null) {
                SearchQuery corrected = new SearchQuery(better, words);
                best = features(corrected, false);
                games = games(corrected, false);
                rows.add(new Suggestion(better));
            }
        }
        if (!best.isEmpty()) {
            rows.add(getString(R.string.search_features));
            rows.addAll(best);
        }
        boolean done = query.text.equals(foundFor);
        if (done) addFound(games);
        if (!games.isEmpty()) {
            rows.add(getString(R.string.search_games));
            rows.addAll(games);
        }
        if (findable() && done && failed) rows.add(Retry.GAMES);
        else if (findable() && !done) rows.add(getString(R.string.search_loading));
        else if (rows.isEmpty()) rows.add(getString(R.string.search_none));
        adapter.set(rows);
    }

    private interface Scorer<T> {
        double score(T item);
    }

    private static <T> List<T> ranked(List<T> items, Scorer<T> scorer) {
        Map<T, Double> scores = new IdentityHashMap<>();
        List<T> out = new ArrayList<>();
        for (T item : items) {
            double score = scorer.score(item);
            if (score <= 0) continue;
            scores.put(item, score);
            out.add(item);
        }
        Collections.sort(out, (a, b) -> Double.compare(scores.get(b), scores.get(a)));
        return out;
    }

    private static SearchText[] texts(LibraryData.Game g) {
        return new SearchText[]{new SearchText(g.title()), new SearchText(g.creator)};
    }

    private List<Feature> features(SearchQuery query, boolean typos) {
        return ranked(features, f -> query.score(typos, f.texts, FEATURE_WEIGHTS));
    }

    private List<LibraryData.Game> games(SearchQuery query, boolean typos) {
        List<LibraryData.Game> out = ranked(LibraryData.base(store), g -> query.score(typos, texts(g), GAME_WEIGHTS));
        return out.size() > GAMES_MAX ? new ArrayList<>(out.subList(0, GAMES_MAX)) : out;
    }

    private void addFound(List<LibraryData.Game> games) {
        Set<Long> known = new HashSet<>();
        for (LibraryData.Game g : games) known.add(g.placeId);
        for (LibraryData.Game g : found) if (known.add(g.placeId)) games.add(g);
    }

    private List<Feature> index(Context c) {
        List<Feature> out = new ArrayList<>();
        group(out, c, R.string.app_name,
                new Feature(R.id.nav_month, NONE, R.drawable.ic_trophy, R.string.month_title, R.string.month_teaser),
                new Feature(R.id.nav_library, LibraryFragment.ADD, R.drawable.ic_add, R.string.library_add_game, R.string.library_add_body));
        if (SmartJoin.available()) group(out, c, R.string.app_name, new Feature(R.id.nav_smart, NONE, R.drawable.ic_globe, R.string.nav_smart, SmartJoin.openBody()));
        int flags = R.id.nav_flags;
        group(out, c, R.string.nav_flags,
                new Feature(flags, FlagSettingsFragment.POPULAR, R.drawable.ic_sparkle, R.string.presets_recommended_title, R.string.presets_recommended_short),
                new Feature(flags, FlagSettingsFragment.PERFORMANCE, R.drawable.ic_flash, R.string.presets_fps_limit, R.string.presets_fps_limit_short),
                new Feature(flags, FlagSettingsFragment.PERFORMANCE, R.drawable.ic_flash, R.string.presets_show_fps, R.string.presets_show_fps_short),
                new Feature(flags, FlagSettingsFragment.PERFORMANCE, R.drawable.ic_flash, R.string.presets_lag_spikes, R.string.presets_lag_spikes_short),
                new Feature(flags, FlagSettingsFragment.PERFORMANCE, R.drawable.ic_flash, R.string.presets_fast_load, R.string.presets_fast_load_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_resolution, R.string.presets_resolution_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_texture, R.string.presets_texture_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_msaa, R.string.presets_msaa_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_frm_title, R.string.presets_frm_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_shadows, R.string.presets_shadows_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_gray_sky, R.string.presets_gray_sky_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_render_mode, R.string.presets_render_mode_short),
                new Feature(flags, FlagSettingsFragment.GRAPHICS, R.drawable.ic_image, R.string.presets_dpi_title, R.string.presets_dpi_short),
                new Feature(flags, FlagSettingsFragment.WORLD, R.drawable.ic_mountain, R.string.presets_mesh, R.string.presets_mesh_short),
                new Feature(flags, FlagSettingsFragment.WORLD, R.drawable.ic_mountain, R.string.presets_remove_grass, R.string.presets_remove_grass_short),
                new Feature(flags, FlagSettingsFragment.WORLD, R.drawable.ic_mountain, R.string.presets_grass_motion_title, R.string.presets_grass_motion_short),
                new Feature(flags, FlagSettingsFragment.WORLD, R.drawable.ic_mountain, R.string.presets_grass_distance, R.string.presets_grass_distance_short),
                new Feature(flags, FlagSettingsFragment.INTERFACE, R.drawable.ic_window, R.string.presets_blur, R.string.presets_blur_short),
                new Feature(flags, FlagSettingsFragment.INTERFACE, R.drawable.ic_window, R.string.presets_font_size, R.string.presets_font_size_short),
                new Feature(flags, FlagSettingsFragment.INTERFACE, R.drawable.ic_window, R.string.presets_hide_gui, R.string.presets_hide_gui_short),
                new Feature(flags, FlagSettingsFragment.ADVANCED, R.drawable.ic_code, R.string.presets_mtu, R.string.presets_mtu_short),
                new Feature(flags, FlagSettingsFragment.ADVANCED, R.drawable.ic_code, R.string.presets_flag_state, R.string.presets_flag_state_short),
                new Feature(flags, FlagSettingsFragment.ADVANCED, R.drawable.ic_code, R.string.presets_ping, R.string.presets_ping_short),
                new Feature(flags, FlagSettingsFragment.ADVANCED, R.drawable.ic_code, R.string.presets_allowlist, R.string.presets_allowlist_short),
                new Feature(R.id.nav_flag_editor, NONE, R.drawable.ic_flag, R.string.flags_title, R.string.flags_editor_short));
        int mods = R.id.nav_mods;
        group(out, c, R.string.nav_mods,
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_section_cursor, R.string.mods_cursor_style_body),
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_sets_title, R.string.mods_sets_body),
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_sky_pack, R.string.mods_sky_body),
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_font_short, R.string.mods_font_body),
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_emoji, 0),
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_old_avatar, 0),
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_ps4, 0),
                new Feature(mods, ModsFragment.CUSTOMIZE, R.drawable.ic_paint_brush, R.string.mods_nogui, 0),
                new Feature(mods, ModsFragment.PACKS, R.drawable.ic_arrow_download, R.string.mods_tab_packs, R.string.mods_packs_short),
                new Feature(mods, ModsFragment.LIBRARY, R.drawable.ic_archive, R.string.mods_tab_library, R.string.mods_library_short),
                new Feature(mods, ModsFragment.FILES, R.drawable.ic_folder, R.string.mods_tab_files, R.string.mods_files_short));
        int activity = R.id.nav_integrations;
        group(out, c, R.string.settings_activity,
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_tracking, R.string.integrations_tracking_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_location, R.string.integrations_location_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_notify, R.string.integrations_notify_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_player_logs, R.string.integrations_player_logs_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_log, R.string.integrations_log_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_discord_rpc, R.string.integrations_discord_rpc_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_discord_account, R.string.integrations_discord_account_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_discord_join, R.string.integrations_discord_join_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_custom_name, R.string.integrations_custom_name_body),
                new Feature(activity, NONE, R.drawable.ic_chat, R.string.integrations_custom_icon, R.string.integrations_custom_icon_body));
        int settings = R.id.nav_settings;
        group(out, c, R.string.nav_settings,
                new Feature(0, NONE, R.drawable.ic_games, R.string.target_sheet_title, R.string.search_target_body),
                new Feature(settings, SettingsFragment.ROBLOX, R.drawable.ic_shield_checkmark, R.string.settings_helper, R.string.search_helper_body),
                new Feature(settings, SettingsFragment.ROBLOX, R.drawable.ic_shield_checkmark, R.string.settings_root, R.string.settings_root_untested),
                new Feature(settings, SettingsFragment.ROBLOX, R.drawable.ic_history, R.string.settings_clear_history, R.string.settings_clear_history_body),
                new Feature(settings, SettingsFragment.APPEARANCE, R.drawable.ic_paint_brush, R.string.settings_theme, R.string.search_theme_body),
                new Feature(settings, SettingsFragment.APPEARANCE, R.drawable.ic_paint_brush, R.string.settings_accent, 0),
                new Feature(settings, SettingsFragment.APPEARANCE, R.drawable.ic_paint_brush, R.string.settings_language, R.string.settings_language_body),
                new Feature(settings, SettingsFragment.APPEARANCE, R.drawable.ic_paint_brush, R.string.settings_font, R.string.settings_font_body),
                new Feature(settings, SettingsFragment.APPEARANCE, R.drawable.ic_paint_brush, R.string.settings_background, R.string.settings_background_body),
                new Feature(settings, SettingsFragment.APPEARANCE, R.drawable.ic_paint_brush, R.string.settings_void_rpc, R.string.settings_void_rpc_body),
                new Feature(settings, SettingsFragment.NOTIFICATIONS, R.drawable.ic_alert, R.string.notify_allow, R.string.settings_notifications_body),
                new Feature(settings, SettingsFragment.NOTIFICATIONS, R.drawable.ic_alert, R.string.notify_popup, R.string.notify_popup_body),
                new Feature(settings, SettingsFragment.BACKUP, R.drawable.ic_archive, R.string.settings_backup_export, R.string.settings_backup_body),
                new Feature(settings, SettingsFragment.BACKUP, R.drawable.ic_archive, R.string.settings_backup_import, R.string.settings_backup_body),
                new Feature(settings, SettingsFragment.ABOUT, R.drawable.ic_arrow_sync, R.string.settings_updates, R.string.settings_updates_body),
                new Feature(settings, SettingsFragment.ABOUT, R.drawable.ic_bug, R.string.settings_diagnostics, R.string.settings_diagnostics_body),
                new Feature(settings, SettingsFragment.ABOUT, R.drawable.ic_shield_checkmark, R.string.settings_privacy, R.string.settings_privacy_body),
                new Feature(settings, SettingsFragment.ABOUT, R.drawable.ic_document, R.string.settings_licenses, R.string.settings_licenses_body));
        translated(out, c);
        return out;
    }

    private static void group(List<Feature> out, Context c, int where, Feature... list) {
        for (Feature f : list) {
            f.where = c.getString(where);
            f.texts[0] = new SearchText(c.getString(f.title));
            f.texts[1] = f.texts[4] = new SearchText("");
            f.texts[2] = new SearchText(f.where);
            f.texts[3] = new SearchText(f.body == 0 ? "" : c.getString(f.body));
            out.add(f);
        }
    }

    private void translated(List<Feature> list, Context c) {
        if (Translator.DEFAULT.equals(language)) return;
        List<String> texts = new ArrayList<>();
        for (Feature f : list) {
            texts.add(c.getString(f.title));
            texts.add(f.body == 0 ? "" : c.getString(f.body));
        }
        Object[] hits = Translator.lookup(language, texts);
        for (int i = 0; i < list.size(); i++) {
            Feature f = list.get(i);
            if (hits[2 * i] instanceof String) f.texts[1] = new SearchText((String) hits[2 * i]);
            if (hits[2 * i + 1] instanceof String) f.texts[4] = new SearchText((String) hits[2 * i + 1]);
        }
    }

    private void open(Feature f) {
        if (f.page == 0) Actions.targetSheet(host());
        else ((MainActivity) host()).open(f.page, f.section, getString(f.title));
    }

    private final class Adapter extends RecyclerView.Adapter<RecyclerView.ViewHolder> {
        private List<Object> rows = Collections.emptyList();

        void set(List<Object> next) {
            int old = rows.size();
            rows = next;
            Ui.replaced(this, old);
        }

        @Override
        public int getItemCount() {
            return rows.size();
        }

        @Override
        public int getItemViewType(int position) {
            return rows.get(position) instanceof String ? GROUP : ROW;
        }

        @NonNull
        @Override
        public RecyclerView.ViewHolder onCreateViewHolder(@NonNull ViewGroup parent, int type) {
            LayoutInflater inf = LayoutInflater.from(parent.getContext());
            return new RecyclerView.ViewHolder(inf.inflate(type == GROUP ? R.layout.item_group : R.layout.item_row, parent, false)) {
            };
        }

        @Override
        public void onBindViewHolder(@NonNull RecyclerView.ViewHolder h, int position) {
            Object o = rows.get(position);
            if (o instanceof String) {
                ((TextView) h.itemView).setText((String) o);
            } else {
                Row row = new Row(h.itemView);
                if (o instanceof Feature) feature(row, (Feature) o);
                else if (o instanceof Suggestion) note(row, R.drawable.ic_search, getString(R.string.search_suggestion, ((Suggestion) o).text), () -> type(((Suggestion) o).text));
                else if (o == Retry.GAMES) note(row, R.drawable.ic_arrow_sync, getString(R.string.search_failed), SearchFragment.this::retry);
                else game(row, (LibraryData.Game) o);
            }
            LiveTranslator.translateTree(h.itemView);
        }

        private void note(Row row, int icon, String text, Runnable open) {
            row.set(icon, text, "");
            row.title.setTag(R.id.vs_no_translate, null);
            row.action.setVisibility(View.GONE);
            row.chevron.setVisibility(View.GONE);
            row.view.setOnClickListener(x -> open.run());
        }

        private void feature(Row row, Feature f) {
            String body = f.body == 0 ? "" : getString(f.body);
            row.set(f.icon, getString(f.title), query.isEmpty() || body.isEmpty() ? body : getString(R.string.pair, f.where, body));
            row.title.setTag(R.id.vs_no_translate, null);
            row.action.setVisibility(View.GONE);
            row.chevron.setVisibility(View.VISIBLE);
            row.view.setOnClickListener(x -> open(f));
        }

        private void game(Row row, LibraryData.Game g) {
            row.set(R.drawable.ic_games, g.title(), g.creator.isEmpty() ? "" : Cards.players(requireContext(), g));
            Ui.name(row.title, g.title());
            String art = g.iconUrl != null ? g.iconUrl : g.thumbUrl;
            if (art != null && art.startsWith("https://")) row.showImage(art, R.drawable.ic_games);
            else ((ImageView) row.icon).setVisibility(View.VISIBLE);
            row.chevron.setVisibility(View.GONE);
            row.action.setVisibility(View.VISIBLE);
            row.action.setText(R.string.library_play);
            row.action.setContentDescription(getString(R.string.home_play, g.title()));
            row.action.setOnClickListener(x -> Cards.play(host(), g));
            row.view.setOnClickListener(x -> ((MainActivity) host()).openGame(g));
        }
    }
}
