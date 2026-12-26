package com.voidstrap.android;

import android.content.Context;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.util.Map;
import java.util.TreeMap;
import java.util.UUID;
import java.util.function.Consumer;

final class Pending {
    private static final String APPLIED = "appliedState";

    private Pending() {
    }

    static boolean reachable(Context c) {
        return FlagWriter.mode(c) != FlagWriter.Mode.NONE;
    }

    static String flags(Context c) {
        return FlagWriter.removedFromRoblox(c) ? "" : Store.get(c).flags.active().valuesJson().toString();
    }

    static String state(Context c, String flags) {
        StringBuilder all = new StringBuilder(flags).append('\n').append(ModEngine.enabled(c)).append('\n');
        if (ModEngine.enabled(c)) {
            Map<String, File> files = new TreeMap<>(ModEngine.collect(c));
            files.putAll(ModAssetCache.wanted(c));
            for (Map.Entry<String, File> e : files.entrySet()) {
                all.append(e.getKey()).append('|').append(e.getValue().length()).append('|').append(e.getValue().lastModified()).append('\n');
            }
        }
        return UUID.nameUUIDFromBytes(all.toString().getBytes(StandardCharsets.UTF_8)).toString();
    }

    static void mark(Context c, String state) {
        Store store = Store.get(c);
        store.main.post(() -> {
            if (!state.equals(store.setting(APPLIED, null))) store.putSetting(APPLIED, state);
        });
    }

    static void check(Context c, Consumer<String> done) {
        Context app = c.getApplicationContext();
        Store store = Store.get(app);
        String flags = flags(app);
        store.work.execute(() -> {
            String now = state(app, flags);
            store.main.post(() -> {
                String applied = store.setting(APPLIED, null);
                if (applied == null) mark(app, now);
                done.accept(applied == null || applied.equals(now) ? "" : now);
            });
        });
    }
}
