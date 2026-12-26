package com.voidstrap.android;

import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.SystemClock;

public final class Launcher {
    public enum Result { HANDED_OFF, NOT_INSTALLED, DISABLED, NO_HANDLER, DESTINATION_UNSUPPORTED, BUSY, FAILED }

    public interface Done {
        void run(Result result);
    }

    private static final long REPEAT_GUARD_MS = 1500;
    private static long lastHandoff;
    private static boolean busy;

    private Launcher() {
    }

    public static void launch(Context c, Deeplink destination, String name, Done done) {
        if (c == null || done == null) return;
        if (busy || SystemClock.elapsedRealtime() - lastHandoff < REPEAT_GUARD_MS) {
            done.run(Result.BUSY);
            return;
        }
        Context app = c.getApplicationContext();
        Store store = Store.get(app);
        String pkg = Targets.selected(app);
        Targets.State state = Targets.resolve(app, pkg);
        if (!state.installed || !state.enabled) {
            done.run(finish(app, destination, name, pkg, state.installed ? Result.DISABLED : Result.NOT_INSTALLED));
            return;
        }
        boolean removed = FlagWriter.removedFromRoblox(app);
        String flags = removed ? "{}" : store.flags.active().valuesJson().toString();
        boolean unlocked = !removed && FlagPresets.targetFps(store.flags.active().values) > 60;
        String renderScale = removed ? "" : RenderScale.ratio(app, store.flags.active().values);
        String pendingFlags = Pending.flags(app);
        busy = true;
        store.work.execute(() -> {
            try {
                String pending = Pending.state(app, pendingFlags);
                Helper.ensureRunning(app);
                int flagSync = FlagWriter.syncForLaunch(app, pkg, flags, unlocked);
                int scaleSync = RenderScale.sync(app, pkg, renderScale, true);
                int flagIssue = flagSync != 0 ? flagSync : scaleSync;
                boolean mods = ModEngine.syncForLaunch(app, pkg);
                if (flagIssue != 0) ModLog.add("launch flags sync reported issue for " + pkg);
                if (!mods) ModLog.add("launch mods sync failed for " + pkg);
                if (flagIssue == 0 && mods) Pending.mark(app, pending);
                boolean track = Integrations.on(store, Integrations.TRACKING) && ActivityService.available(app);
                Deeplink target = SmartJoin.rewrite(app, destination);
                store.main.post(() -> {
                    busy = false;
                    if (track) Crash.run("activity start", () -> ActivityService.startNow(app));
                    Result r = start(app, target, pkg);
                    if (flagIssue != 0 && r == Result.HANDED_OFF) Notify.toast(app, Notify.LAUNCH, flagIssue);
                    else if (!mods && r == Result.HANDED_OFF) Notify.toast(app, Notify.LAUNCH, R.string.mods_launch_not_applied);
                    done.run(finish(app, destination, name, pkg, r));
                });
            } catch (Throwable e) {
                Crash.report("launch preparation", e);
                store.main.post(() -> {
                    busy = false;
                    done.run(finish(app, destination, name, pkg, Result.FAILED));
                });
            }
        });
    }

    private static Result start(Context app, Deeplink destination, String pkg) {
        Intent intent = Crash.call("launch intent", () -> destination == null
                ? app.getPackageManager().getLaunchIntentForPackage(pkg)
                : new Intent(Intent.ACTION_VIEW, destination.toUri()).setPackage(pkg).addCategory(Intent.CATEGORY_BROWSABLE), null);
        if (intent == null) return Result.NO_HANDLER;
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            app.startActivity(intent);
            lastHandoff = SystemClock.elapsedRealtime();
            return Result.HANDED_OFF;
        } catch (ActivityNotFoundException e) {
            return destination == null ? Result.NO_HANDLER : Result.DESTINATION_UNSUPPORTED;
        } catch (RuntimeException e) {
            Crash.report("launch", e);
            return Result.FAILED;
        }
    }

    private static Result finish(Context app, Deeplink destination, String name, String pkg, Result result) {
        Store store = Store.get(app);
        if (result == Result.NOT_INSTALLED && destination != null) {
            store.putSetting("pending", destination.toUri().toString());
            store.putSetting("pendingName", name == null ? "" : name);
        }
        store.record(new Store.Launch(System.currentTimeMillis(), destination == null ? 0 : destination.placeId, name == null ? "" : name, pkg, result.name()));
        return result;
    }

    public static int message(Result r) {
        switch (r) {
            case HANDED_OFF: return R.string.launch_handed_off;
            case NOT_INSTALLED: return R.string.launch_not_installed;
            case DISABLED: return R.string.launch_disabled;
            case NO_HANDLER: return R.string.launch_no_handler;
            case DESTINATION_UNSUPPORTED: return R.string.launch_destination_unsupported;
            case BUSY: return R.string.launch_busy;
            default: return R.string.launch_failed;
        }
    }

    public static void openStore(Context c, String pkg) {
        if (c == null || pkg == null) return;
        Intent market = new Intent(Intent.ACTION_VIEW, Uri.parse("market://details?id=" + pkg)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            c.startActivity(market);
        } catch (RuntimeException e) {
            Ui.openWeb(c, "https://play.google.com/store/apps/details?id=" + pkg);
        }
    }
}
