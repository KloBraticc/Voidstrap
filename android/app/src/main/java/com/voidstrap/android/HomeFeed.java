package com.voidstrap.android;

import android.content.Context;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.IOException;
import java.text.NumberFormat;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

public final class HomeFeed {
    public static final String NEWS_PAGE = "https://devforum.roblox.com/c/updates/announcements/36";

    private HomeFeed() {
    }

    public static final class News {
        public long id;
        public String title;
        public String summary;
        public String url;
        public String tag;
        public String image;
        public long created;
    }

    public static final class Item {
        public long id;
        public String name;
        public String creator;
        public String type;
        public String image;
        public int price;
        public boolean limited;
        public boolean bundle;

        public String link() {
            return "https://www.roblox.com/" + (bundle ? "bundles/" : "catalog/") + id;
        }

        public String appLink() {
            return bundle ? "roblox://navigation/item_details?itemType=Bundle&itemId=" + id : link();
        }
    }

    static final class Charts {
        LibraryData.Game featured;
        final List<LibraryData.Game> games = new ArrayList<>();
    }

    static Charts charts(Context c, long[] played, int limit) throws IOException {
        JSONArray skip = new JSONArray();
        for (long id : played) skip.put(id);
        JSONObject o = Core.run("feed.charts", Core.feed(c, "played", skip, "limit", limit));
        Charts charts = new Charts();
        JSONObject featured = o.optJSONObject("featured");
        if (featured != null) charts.featured = LibraryData.Game.from(featured);
        for (JSONObject g : Core.objects(o.opt("games"))) charts.games.add(LibraryData.Game.from(g));
        return charts;
    }

    static List<News> news(Context c, int latest) throws IOException {
        List<News> out = new ArrayList<>();
        for (JSONObject o : Core.objects(Core.value("feed.news", Core.feed(c, "latest", latest)))) {
            News n = new News();
            n.id = o.optLong("id");
            n.title = o.optString("title");
            n.summary = o.optString("summary");
            n.url = o.optString("url");
            n.tag = o.optString("tag");
            n.image = o.optString("image");
            n.created = o.optLong("created");
            out.add(n);
        }
        return out;
    }

    public static String thumbnail(String image, int width) {
        return text("feed.thumbnail", Core.args("image", image == null ? "" : image, "width", width), image == null ? "" : image);
    }

    public static String cardTitle(String title) {
        return text("feed.cardTitle", Core.args("title", title), title.trim());
    }

    private static String text(String op, JSONObject args, String fallback) {
        try {
            String v = Core.text(op, args);
            return v == null ? fallback : v;
        } catch (IOException e) {
            return fallback;
        }
    }

    public static List<Item> catalog(Context c) throws IOException {
        List<Item> out = new ArrayList<>();
        for (JSONObject o : Core.objects(Core.value("feed.catalog", Core.feed(c)))) {
            Item it = new Item();
            it.id = o.optLong("id");
            it.name = o.optString("name");
            it.creator = o.optString("creator");
            it.type = o.optString("type");
            it.image = o.optString("image");
            it.price = o.optInt("price");
            it.limited = o.optBoolean("limited");
            it.bundle = o.optBoolean("bundle");
            out.add(it);
        }
        return out;
    }

    public static String price(Item it) {
        return it.price <= 0 ? null : "R$ " + NumberFormat.getIntegerInstance(Locale.getDefault()).format(it.price);
    }

    static String count(long n) {
        return text("feed.count", Core.args("n", n), String.valueOf(n));
    }
}
