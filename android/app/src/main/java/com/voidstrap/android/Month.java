package com.voidstrap.android;

import android.content.Context;
import android.text.format.DateUtils;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;

final class Month {
    static final String PAGE = "https://voidstrapp.pages.dev/vote?game=";
    private static final String VOTE = "monthVote";

    static final class Entry {
        long universeId;
        String name;
        String icon;
        long votes;
        long visits;

        LibraryData.Game game() {
            LibraryData.Game g = new LibraryData.Game();
            g.universeId = universeId;
            g.name = name;
            g.iconUrl = icon;
            g.visits = visits;
            return g;
        }
    }

    String month;
    boolean locked;
    boolean open;
    long closesAt;
    long resetsAt;
    long minVisits;
    long mine;
    Entry winner;
    final List<Entry> games = new ArrayList<>();

    private Month() {
    }

    static Month load(Context c, boolean fresh) throws IOException {
        JSONObject o = Core.run("feed.month", Core.feed(c, "agent", "Voidstrap/" + BuildConfig.VERSION_NAME, "fresh", fresh));
        Month m = new Month();
        m.month = o.optString("month");
        m.locked = o.optBoolean("locked");
        m.open = o.optBoolean("open");
        m.closesAt = o.optLong("closesAt");
        m.resetsAt = o.optLong("resetsAt");
        m.minVisits = o.optLong("minVisits");
        m.mine = o.optLong("mine");
        m.winner = entry(o.optJSONObject("winner"));
        JSONArray games = o.optJSONArray("games");
        for (int i = 0; games != null && i < games.length(); i++) m.games.add(entry(games.optJSONObject(i)));
        Store store = Store.get(c);
        String[] vote = store.setting(VOTE, "").split(":");
        if (m.mine > 0) m.remember(store);
        else if (vote.length == 2 && vote[0].equals(m.month)) {
            long voted = Long.parseLong(vote[1]);
            if (m.locked || m.winner == null || voted != m.winner.universeId) m.mine = voted;
        }
        return m;
    }

    private void remember(Store store) {
        String value = month + ":" + mine;
        store.main.post(() -> {
            if (!value.equals(store.setting(VOTE, ""))) store.putSetting(VOTE, value);
        });
    }

    private static Entry entry(JSONObject o) {
        if (o == null) return null;
        Entry e = new Entry();
        e.universeId = o.optLong("id");
        e.name = o.optString("name");
        e.icon = Core.opt(o, "icon");
        e.votes = o.optLong("votes");
        e.visits = o.optLong("visits");
        return e;
    }

    boolean running() {
        return !locked && System.currentTimeMillis() < closesAt;
    }

    boolean canVote() {
        return open && mine <= 0 && running();
    }

    Entry find(long universeId) {
        for (Entry e : games) if (e.universeId == universeId) return e;
        return null;
    }

    String until(Context c) {
        long left = (running() ? closesAt : resetsAt) - System.currentTimeMillis();
        int days = (int) (left / DateUtils.DAY_IN_MILLIS);
        if (days >= 1) return c.getResources().getQuantityString(running() ? R.plurals.month_closes_days : R.plurals.month_opens_days, days, days);
        int hours = Math.max(1, (int) (left / DateUtils.HOUR_IN_MILLIS));
        return c.getResources().getQuantityString(running() ? R.plurals.month_closes_hours : R.plurals.month_opens_hours, hours, hours);
    }

    String line(Context c) {
        Entry voted = find(mine);
        if (voted != null) return c.getString(R.string.month_voted, voted.name);
        if (canVote()) return c.getString(R.string.month_vote_now, until(c));
        return winner != null ? c.getString(R.string.month_last_winner, winner.name) : until(c);
    }
}
