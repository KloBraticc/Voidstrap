package com.voidstrap.android;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.os.Bundle;
import android.os.SystemClock;
import android.text.format.DateUtils;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.LinearLayout;
import android.widget.TextView;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;

import com.google.android.material.button.MaterialButton;
import com.google.android.material.chip.ChipGroup;

import java.io.IOException;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Calendar;
import java.util.Collections;
import java.util.Date;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.function.Consumer;

public final class HomeFragment extends Page {
    private static final long REFRESH_MS = 10 * DateUtils.MINUTE_IN_MILLIS;
    private static final long RETRY_MS = DateUtils.MINUTE_IN_MILLIS;
    private static final long SETTLE_MS = 3000;
    private static final int CONTINUE_MAX = 12;
    private static final int PICKS_MAX = 24;
    private static final int NEWS_MAX = 5;

    private interface Source<T> {
        T get(Context c) throws IOException;
    }

    private final Map<String, LinearLayout> sections = new HashMap<>();
    private final Map<String, Long> due = new HashMap<>();
    private LinearLayout root;
    private String order = "";
    private String playedSignature = "";
    private String featuredKey = "";
    private int gamesSeq;
    private boolean allPicks;
    private List<LibraryData.Game> picks = Collections.emptyList();
    private ConnectivityManager watching;
    private long watchingSince;

    private final ConnectivityManager.NetworkCallback online = new ConnectivityManager.NetworkCallback() {
        @Override
        public void onAvailable(@NonNull Network network) {
            store.main.post(HomeFragment.this::reconnected);
        }

        @Override
        public void onBlockedStatusChanged(@NonNull Network network, boolean blocked) {
            if (!blocked) store.main.post(HomeFragment.this::reconnected);
        }
    };

    public HomeFragment() {
        super(R.layout.fragment_home);
    }

    @Override
    public void onStart() {
        super.onStart();
        ConnectivityManager cm = requireContext().getSystemService(ConnectivityManager.class);
        if (cm == null) return;
        watchingSince = SystemClock.elapsedRealtime();
        try {
            cm.registerDefaultNetworkCallback(online);
            watching = cm;
        } catch (RuntimeException ignored) {
        }
    }

    @Override
    public void onStop() {
        if (watching != null) {
            try {
                watching.unregisterNetworkCallback(online);
            } catch (RuntimeException ignored) {
            }
            watching = null;
        }
        super.onStop();
    }

    private void reconnected() {
        if (getView() == null || isHidden() || SystemClock.elapsedRealtime() - watchingSince < SETTLE_MS) return;
        boolean missing = false;
        for (String key : due.keySet()) missing |= body(key).getChildCount() == 0;
        if (!missing) return;
        due.clear();
        refresh();
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        root = v.findViewById(R.id.home_root);
        sections.clear();
        due.clear();
        order = "";
        playedSignature = "";
        featuredKey = "";
        picks = Collections.emptyList();
    }

    private LinearLayout body(String key) {
        return sections.computeIfAbsent(key, k -> {
            LinearLayout box = new LinearLayout(requireContext());
            box.setOrientation(LinearLayout.VERTICAL);
            int inset = getResources().getDimensionPixelSize(R.dimen.vs_page_inset);
            box.setPadding(inset, Ui.dp(requireContext(), 8), inset, Ui.dp(requireContext(), 4));
            box.setClipToPadding(false);
            return box;
        });
    }

    @Override
    protected void refresh() {
        arrange();
        if (shown(HomeLayout.CONTINUE)) continuePlaying();
        if (shown(HomeLayout.FEATURED) || shown(HomeLayout.PICKS)) feed(HomeLayout.PICKS, c -> HomeFeed.charts(c, played(), PICKS_MAX), this::bindCharts);
        if (shown(HomeLayout.MONTH)) feed(HomeLayout.MONTH, c -> Month.load(c, false), this::bindMonth);
        if (shown(HomeLayout.NEWS)) feed(HomeLayout.NEWS, c -> HomeFeed.news(c, NEWS_MAX), this::bindNews);
        if (shown(HomeLayout.CATALOG)) feed(HomeLayout.CATALOG, HomeFeed::catalog, this::bindCatalog);
    }

    private boolean shown(String key) {
        for (HomeLayout.Part p : HomeLayout.read(store)) if (p.key.equals(key)) return p.shown;
        return false;
    }

    private void arrange() {
        String now = store.setting(HomeLayout.SETTING, "default");
        if (now.equals(order)) return;
        order = now;
        root.removeAllViews();
        for (HomeLayout.Part p : HomeLayout.read(store)) if (p.shown) root.addView(body(p.key));
        if (body(HomeLayout.SHORTCUTS).getChildCount() == 0) shortcuts(body(HomeLayout.SHORTCUTS));
        if (body(HomeLayout.MONTH).getChildCount() == 0) bindMonth(null);
        MaterialButton edit = (MaterialButton) LayoutInflater.from(requireContext()).inflate(R.layout.view_button, root, false);
        edit.setText(R.string.home_edit);
        edit.setIconResource(R.drawable.ic_edit);
        edit.setOnClickListener(v -> HomeLayout.edit(host()));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.gravity = android.view.Gravity.CENTER_HORIZONTAL;
        lp.topMargin = Ui.dp(requireContext(), 16);
        root.addView(edit, lp);
    }

    private <T> void feed(String key, Source<T> source, Consumer<T> show) {
        long now = SystemClock.elapsedRealtime();
        Long next = due.get(key);
        if (next != null && now < next) return;
        due.put(key, now + REFRESH_MS);
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            T got = null;
            try {
                got = source.get(app);
            } catch (IOException | RuntimeException e) {
                android.util.Log.w("Voidstrap", key + " feed failed", e);
            }
            T result = got;
            store.main.post(() -> {
                if (getView() == null) return;
                if (result == null) due.put(key, SystemClock.elapsedRealtime() + RETRY_MS);
                else {
                    show.accept(result);
                    LiveTranslator.translateTree(body(key));
                }
            });
        });
    }

    private void shortcuts(LinearLayout box) {
        View chips = LayoutInflater.from(requireContext()).inflate(R.layout.view_chips, box, false);
        box.setPadding(0, 0, 0, 0);
        ChipGroup group = chips.findViewById(R.id.chips);
        MainActivity a = (MainActivity) host();
        Chips.action(group, R.drawable.ic_trophy, R.string.month_title, () -> a.go(R.id.nav_month));
        Chips.action(group, R.drawable.ic_add, R.string.library_add_game, () -> a.open(R.id.nav_library, LibraryFragment.ADD, null));
        Chips.action(group, R.drawable.ic_flash, R.string.presets_fps_limit, () -> a.open(R.id.nav_flags, FlagSettingsFragment.PERFORMANCE, getString(R.string.presets_fps_limit)));
        Chips.action(group, R.drawable.ic_archive, R.string.mods_tab_packs, () -> a.open(R.id.nav_mods, ModsFragment.PACKS, null));
        if (SmartJoin.available()) Chips.action(group, R.drawable.ic_globe, R.string.nav_smart, () -> a.go(R.id.nav_smart));
        Chips.action(group, R.drawable.ic_paint_brush, R.string.settings_appearance, () -> a.open(R.id.nav_settings, SettingsFragment.APPEARANCE, null));
        Chips.action(group, R.drawable.ic_edit, R.string.home_edit, () -> HomeLayout.edit(a));
        box.addView(chips);
    }

    private long[] played() {
        List<LibraryData.Game> games = LibraryData.base(store);
        long[] ids = new long[games.size()];
        for (int i = 0; i < ids.length; i++) ids[i] = games.get(i).placeId;
        return ids;
    }

    private void continuePlaying() {
        List<LibraryData.Game> recent = new ArrayList<>();
        for (LibraryData.Game g : LibraryData.base(store)) if (g.lastPlayed > 0) recent.add(g);
        recent.sort((x, y) -> Long.compare(y.lastPlayed, x.lastPlayed));
        List<LibraryData.Game> games = recent.subList(0, Math.min(CONTINUE_MAX, recent.size()));
        StringBuilder signature = new StringBuilder().append(System.currentTimeMillis() / DateUtils.DAY_IN_MILLIS);
        for (LibraryData.Game g : games) signature.append(' ').append(g.placeId).append(g.pinned);
        if (signature.toString().equals(playedSignature)) return;
        playedSignature = signature.toString();
        if (body(HomeLayout.CONTINUE).getChildCount() == 0) bindContinue(games);
        int seq = ++gamesSeq;
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            LibraryData.enrich(app, games);
            store.main.post(() -> {
                if (seq == gamesSeq && getView() != null) bindContinue(games);
            });
        });
    }

    private void bindContinue(List<LibraryData.Game> games) {
        LinearLayout box = body(HomeLayout.CONTINUE);
        box.removeAllViews();
        if (games.isEmpty()) return;
        Cards.header(box, R.string.home_continue_title, R.string.nav_library, () -> ((MainActivity) host()).select(R.id.nav_library));
        List<View> cells = new ArrayList<>();
        for (LibraryData.Game g : games) cells.add(Cards.game(box, host(), g, Cards.played(requireContext(), g.lastPlayed)));
        Cards.carousel(box, cells);
        LiveTranslator.translateTree(box);
    }

    private void bindCharts(HomeFeed.Charts charts) {
        LinearLayout box = body(HomeLayout.FEATURED);
        String key = charts.featured == null ? "" : charts.featured.json().toString();
        if (charts.featured != null && !key.equals(featuredKey)) {
            featuredKey = key;
            hero(box, charts.featured);
            LiveTranslator.translateTree(box);
        }
        picks = charts.games;
        bindPicks();
    }

    private void hero(LinearLayout box, LibraryData.Game g) {
        box.removeAllViews();
        View card = LayoutInflater.from(requireContext()).inflate(R.layout.item_hero, box, false);
        Net.image(card.findViewById(R.id.hero_image), g.thumbUrl, R.color.vs_news_surface, Ui.dp(requireContext(), 640));
        Ui.name(card.findViewById(R.id.hero_name), g.title());
        ((TextView) card.findViewById(R.id.hero_meta)).setText(Cards.players(requireContext(), g));
        View play = card.findViewById(R.id.hero_play);
        play.setContentDescription(getString(R.string.home_play, g.title()));
        play.setOnClickListener(x -> Cards.play(host(), g));
        View.OnClickListener open = x -> ((MainActivity) host()).openGame(g);
        card.findViewById(R.id.hero_open).setOnClickListener(open);
        card.setOnClickListener(open);
        card.setContentDescription(getString(R.string.pair, getString(R.string.home_featured), g.title()));
        box.addView(card);
    }

    private void bindPicks() {
        LinearLayout box = body(HomeLayout.PICKS);
        box.removeAllViews();
        if (picks.isEmpty()) return;
        int cols = Cards.columns(requireContext());
        int few = cols * (cols > 2 ? 2 : 3);
        boolean more = !allPicks && picks.size() > few;
        Cards.header(box, R.string.home_picks, 0, null);
        List<View> cells = new ArrayList<>();
        for (LibraryData.Game g : more ? picks.subList(0, few) : picks) cells.add(Cards.game(box, host(), g, Cards.players(requireContext(), g)));
        Cards.grid(box, cells, cols);
        if (!more) return;
        MaterialButton all = (MaterialButton) LayoutInflater.from(requireContext()).inflate(R.layout.view_button, box, false);
        all.setText(R.string.home_show_more);
        all.setOnClickListener(x -> {
            allPicks = true;
            bindPicks();
        });
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = Ui.dp(requireContext(), 4);
        box.addView(all, lp);
    }

    private void bindMonth(@Nullable Month month) {
        LinearLayout box = body(HomeLayout.MONTH);
        box.removeAllViews();
        View card = LayoutInflater.from(requireContext()).inflate(R.layout.item_month_card, box, false);
        if (month != null) {
            ((TextView) card.findViewById(R.id.month_line)).setText(month.line(requireContext()));
            Month.Entry shown = month.find(month.mine);
            if (shown == null) shown = month.winner != null || month.games.isEmpty() ? month.winner : month.games.get(0);
            if (shown != null && shown.icon != null) {
                card.findViewById(R.id.month_trophy).setVisibility(View.GONE);
                Net.image(card.findViewById(R.id.month_image), shown.icon, 0, Ui.dp(requireContext(), 56));
            }
        }
        card.setOnClickListener(x -> ((MainActivity) host()).go(R.id.nav_month));
        box.addView(card);
    }

    private void bindNews(List<HomeFeed.News> news) {
        LinearLayout box = body(HomeLayout.NEWS);
        box.removeAllViews();
        if (news.isEmpty()) return;
        Cards.header(box, R.string.home_news_all_title, R.string.home_see_all, this::exploreNews);
        List<View> cells = new ArrayList<>();
        LayoutInflater inf = LayoutInflater.from(requireContext());
        for (HomeFeed.News n : news) {
            View card = inf.inflate(R.layout.item_news_card, box, false);
            ((TextView) card.findViewById(R.id.news_title)).setText(HomeFeed.cardTitle(n.title));
            String date = newsDate(n.created);
            ((TextView) card.findViewById(R.id.news_date)).setText(date);
            TextView tag = card.findViewById(R.id.news_tag);
            tag.setVisibility(n.tag.isEmpty() ? View.GONE : View.VISIBLE);
            tag.setText(n.tag);
            Net.image(card.findViewById(R.id.news_image), HomeFeed.thumbnail(n.image, 760), R.color.vs_news_surface, Ui.dp(requireContext(), 380));
            card.setContentDescription(getString(R.string.home_news_description, n.title, date));
            card.setOnClickListener(x -> Ui.openWeb(requireContext(), n.url));
            cells.add(card);
        }
        Cards.carousel(box, cells);
    }

    private String newsDate(long created) {
        if (created <= 0) return getString(R.string.home_news_announcement);
        long days = (startOfDay(System.currentTimeMillis()) - startOfDay(created)) / DateUtils.DAY_IN_MILLIS;
        if (days <= 0) return getString(R.string.home_news_today);
        if (days == 1) return getString(R.string.home_news_yesterday);
        if (days < 7) return getResources().getQuantityString(R.plurals.home_news_days_ago, (int) days, (int) days);
        return new SimpleDateFormat("MMMM d, yyyy", Locale.getDefault()).format(new Date(created));
    }

    private static long startOfDay(long time) {
        Calendar d = Calendar.getInstance();
        d.setTimeInMillis(time);
        d.set(Calendar.HOUR_OF_DAY, 0);
        d.set(Calendar.MINUTE, 0);
        d.set(Calendar.SECOND, 0);
        d.set(Calendar.MILLISECOND, 0);
        return d.getTimeInMillis();
    }

    private void bindCatalog(List<HomeFeed.Item> items) {
        LinearLayout box = body(HomeLayout.CATALOG);
        box.removeAllViews();
        if (items.isEmpty()) return;
        Cards.header(box, R.string.home_catalog_title, 0, null);
        List<View> cells = new ArrayList<>();
        LayoutInflater inf = LayoutInflater.from(requireContext());
        for (HomeFeed.Item it : items) {
            View card = inf.inflate(R.layout.item_catalog_card, box, false);
            String price = HomeFeed.price(it);
            if (price == null) price = getString(R.string.home_free);
            ((TextView) card.findViewById(R.id.catalog_name)).setText(it.name);
            ((TextView) card.findViewById(R.id.catalog_creator)).setText(price);
            card.findViewById(R.id.catalog_limited).setVisibility(it.limited ? View.VISIBLE : View.GONE);
            Net.image(card.findViewById(R.id.catalog_image), it.image, R.color.vs_subtle, Ui.dp(requireContext(), 150));
            card.setContentDescription(getString(R.string.home_catalog_description, it.name, it.creator, price));
            card.setOnClickListener(x -> Actions.openInRoblox(host(), it.appLink(), it.link()));
            cells.add(card);
        }
        Cards.carousel(box, cells);
    }

    private void exploreNews() {
        LinearLayout list = new LinearLayout(requireContext());
        list.setOrientation(LinearLayout.VERTICAL);
        TextView status = new TextView(requireContext());
        status.setText(R.string.home_news_loading);
        status.setTextAppearance(R.style.TextAppearance_Voidstrap_Caption);
        list.addView(status);
        Ui.surface(host(), R.string.home_news_all_title, R.string.home_news_all_body, list).show();
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            List<HomeFeed.News> news = null;
            try {
                news = HomeFeed.news(app, 0);
            } catch (IOException | RuntimeException ignored) {
            }
            List<HomeFeed.News> n = news;
            store.main.post(() -> {
                if (!isAdded()) return;
                if (n == null || n.isEmpty()) status.setText(R.string.home_news_failed);
                else list.removeView(status);
                if (n != null) for (HomeFeed.News item : n) {
                    Row row = Row.inflate(list);
                    row.set(R.drawable.ic_megaphone, item.title, item.tag.isEmpty() ? newsDate(item.created) : getString(R.string.pair, item.tag, newsDate(item.created)));
                    if (!item.image.isEmpty()) row.showImage(HomeFeed.thumbnail(item.image, 160), R.drawable.ic_megaphone);
                    row.chevron.setVisibility(View.VISIBLE);
                    row.view.setOnClickListener(x -> Ui.openWeb(requireContext(), item.url));
                    list.addView(row.view);
                }
                MaterialButton all = (MaterialButton) LayoutInflater.from(requireContext()).inflate(R.layout.view_button, list, false);
                all.setText(R.string.home_news_open_forum);
                all.setIconResource(R.drawable.ic_globe);
                all.setOnClickListener(x -> Ui.openWeb(requireContext(), HomeFeed.NEWS_PAGE));
                list.addView(all);
                LiveTranslator.translateTree(list);
            });
        });
    }
}
