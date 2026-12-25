package com.voidstrap.android;

import android.content.Context;

import java.io.IOException;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Set;

public final class FlagWriter {
    public static final int OK = 0;
    public static final int DENIED = 1;
    public static final int FAILED = 2;

    public static final String PATH = "/data/local/tmp/ClientAppSettings.json";
    static final String REFRESH_BACKUP = "/data/local/tmp/voidstrap_refresh_backup";
    static final String GAME_FPS_CAP = "debug.graphics.game_default_frame_rate.disabled";

    public enum Mode { HELPER, ROOT, NONE }

    public static final Map<String, String> ALLOWLIST = new LinkedHashMap<>();
    public static final Set<String> ALLOWED = ALLOWLIST.keySet();

    static {
        ALLOWLIST.put("DFIntCSGLevelOfDetailSwitchingDistance", "Geometry");
        ALLOWLIST.put("DFIntCSGLevelOfDetailSwitchingDistanceL12", "Geometry");
        ALLOWLIST.put("DFIntCSGLevelOfDetailSwitchingDistanceL23", "Geometry");
        ALLOWLIST.put("DFIntCSGLevelOfDetailSwitchingDistanceL34", "Geometry");
        ALLOWLIST.put("FFlagHandleAltEnterFullscreenManually", "Rendering");
        ALLOWLIST.put("DFFlagTextureQualityOverrideEnabled", "Rendering");
        ALLOWLIST.put("DFIntTextureQualityOverride", "Rendering");
        ALLOWLIST.put("FIntDebugForceMSAASamples", "Rendering");
        ALLOWLIST.put("DFFlagDisableDPIScale", "Rendering");
        ALLOWLIST.put("FFlagDebugGraphicsPreferD3D11", "Rendering");
        ALLOWLIST.put("FFlagDebugSkyGray", "Rendering");
        ALLOWLIST.put("DFFlagDebugPauseVoxelizer", "Rendering");
        ALLOWLIST.put("DFIntDebugFRMQualityLevelOverride", "Rendering");
        ALLOWLIST.put("FIntFRMMaxGrassDistance", "Rendering");
        ALLOWLIST.put("FIntFRMMinGrassDistance", "Rendering");
        ALLOWLIST.put("FFlagDebugGraphicsPreferVulkan", "Rendering");
        ALLOWLIST.put("FFlagDebugGraphicsPreferOpenGL", "Rendering");
        ALLOWLIST.put("FIntGrassMovementReducedMotionFactor", "User Interface");
    }

    private static final long SU_CACHE_MS = 10000;
    private static final String[] ROOT_MANAGERS = {"me.weishu.kernelsu", "com.rifsxd.ksunext", "me.bmax.apatch", "com.topjohnwu.magisk"};

    private static volatile Boolean su;
    private static volatile long suCheckedAt;
    private static volatile boolean rootConfirmed;

    private FlagWriter() {
    }

    private static boolean hasSu() {
        long now = android.os.SystemClock.elapsedRealtime();
        Boolean known = su;
        if (known != null && now - suCheckedAt < SU_CACHE_MS) return known;
        boolean found = Core.flag("shell.hasSu", Core.args());
        suCheckedAt = now;
        su = found;
        return found;
    }

    private static void forgetSu() {
        su = null;
        suCheckedAt = 0;
    }

    private static boolean hasRootManager(Context c) {
        android.content.pm.PackageManager pm = c.getPackageManager();
        for (String pkg : ROOT_MANAGERS) {
            try {
                pm.getPackageInfo(pkg, 0);
                return true;
            } catch (android.content.pm.PackageManager.NameNotFoundException ignored) {
            }
        }
        return false;
    }

    public static boolean rootAvailable() {
        return Helper.uid() == 0 || rootConfirmed || hasSu();
    }

    public static boolean rootAvailable(Context c) {
        return rootAvailable() || (c != null && hasRootManager(c));
    }

    public static boolean rootEnabled(Context c) {
        return "1".equals(Store.get(c).setting("useRoot", "0"));
    }

    public static void setRootEnabled(Context c, boolean on) {
        Store.get(c).putSetting("useRoot", on ? "1" : null);
        forgetSu();
    }

    public static int testRoot() {
        if (openRootShell()) return OK;
        forgetSu();
        return openRootShell() ? OK : DENIED;
    }

    private static boolean openRootShell() {
        if (!Core.flag("shell.rootProbe", Core.args())) return false;
        rootConfirmed = true;
        forgetSu();
        return true;
    }

    public static Mode mode(Context c) {
        if (Helper.running()) return Mode.HELPER;
        if (rootEnabled(c)) return Mode.ROOT;
        return Mode.NONE;
    }

    public static boolean readable(String json) {
        return Core.flag("shell.readable", Core.args("json", json));
    }

    public static boolean tooLarge(String json) {
        return json.length() > Flags.MAX_BYTES;
    }

    static boolean safeForHeredoc(String json) {
        return Core.flag("shell.safeForHeredoc", Core.args("json", json));
    }

    private static String script(String op, Object... kv) {
        try {
            String s = Core.text("shell." + op, Core.args(kv));
            return s == null ? "exit 2\n" : s;
        } catch (IOException e) {
            return "exit 2\n";
        }
    }

    public static int shell(Context c, String script, int timeoutSeconds) {
        return run(mode(c), script, timeoutSeconds);
    }

    public static int write(Mode mode, String json) {
        if (!safeForHeredoc(json)) return FAILED;
        return run(mode, script("writeScript", "json", json), 60);
    }

    public static int remove(Context c, Mode mode, boolean stopRoblox) {
        String pkgs = stopRoblox ? Targets.GLOBAL + " " + Targets.VN : "";
        return run(mode, RenderScale.RESET + script("removeScript", "pkg", pkgs, "restore", RESTORE_REFRESH), 60);
    }

    public static boolean removedFromRoblox(Context c) {
        return "1".equals(Store.get(c).setting(REMOVED_SETTING, "0"));
    }

    public static void setRemovedFromRoblox(Context c, boolean removed) {
        Store.get(c).putSetting(REMOVED_SETTING, removed ? "1" : null);
    }

    private static final String REMOVED_SETTING = "flagsRemovedFromRoblox";

    static final String RESTORE_REFRESH = "if [ -e " + REFRESH_BACKUP + " ]; then\n"
            + "while read ns k v; do\n"
            + "if [ -z \"$v\" ]; then v=$k; k=$ns; ns=old; fi\n"
            + "case $ns in\n"
            + "system|secure|global) if [ \"$v\" = null ]; then settings delete $ns $k >/dev/null 2>&1; else settings put $ns $k \"$v\"; fi;;\n"
            + "old) if [ \"$k\" = null ]; then settings delete system peak_refresh_rate >/dev/null 2>&1; else settings put system peak_refresh_rate \"$k\"; fi\n"
            + "if [ \"$v\" = null ]; then settings delete system min_refresh_rate >/dev/null 2>&1; else settings put system min_refresh_rate \"$v\"; fi;;\n"
            + "esac\n"
            + "done < " + REFRESH_BACKUP + "\n"
            + "setprop " + GAME_FPS_CAP + " false 2>/dev/null || true\n"
            + "rm -f " + REFRESH_BACKUP + "\n"
            + "fi\n";

    public static float maxRefresh(Context c) {
        float max = 0;
        android.hardware.display.DisplayManager dm = c.getSystemService(android.hardware.display.DisplayManager.class);
        android.view.Display d = dm == null ? null : dm.getDisplay(android.view.Display.DEFAULT_DISPLAY);
        if (d != null) for (android.view.Display.Mode m : d.getSupportedModes()) max = Math.max(max, m.getRefreshRate());
        return max;
    }

    public static int syncForLaunch(Context c, String pkg, String json, boolean unlocked) {
        if (tooLarge(json)) return R.string.flags_too_large;
        if (!safeForHeredoc(json)) {
            ModLog.add("flags launch sync aborted for " + pkg + ", invalid heredoc payload");
            return R.string.flags_launch_not_applied;
        }
        Mode mode = mode(c);
        if (mode != Mode.HELPER && mode != Mode.ROOT) {
            boolean ok = readable(json);
            if (!ok) ModLog.add("flags launch sync skipped for " + pkg + ", mode " + mode + ", file unreadable");
            return ok ? 0 : R.string.flags_launch_not_applied;
        }
        if (!pkg.matches("[A-Za-z0-9_.]+")) return 0;
        String s = script("launchScript", "json", json, "unlocked", unlocked, "pkg", pkg, "restore", RESTORE_REFRESH);
        int code = run(mode, s, 15);
        if (code != OK) {
            ModLog.add("flags launch sync failed for " + pkg + ", mode " + mode + ", helper uid " + Helper.uidNow() + ", exit " + code);
            return R.string.flags_launch_not_applied;
        }
        return 0;
    }

    private static int run(Mode mode, String script, int timeoutSeconds) {
        int code = raw(mode, script, timeoutSeconds);
        if (code == OK || code == FAILED) return code;
        return DENIED;
    }

    public static Mode rootMode(Context c) {
        if (Helper.uid() == 0) return Mode.HELPER;
        if (rootEnabled(c)) return Mode.ROOT;
        return Mode.NONE;
    }

    public static int raw(Mode mode, String script, int timeoutSeconds) {
        if (mode == Mode.HELPER) {
            Integer r = Helper.run(script, timeoutSeconds);
            return r == null ? -1 : r;
        }
        if (mode != Mode.ROOT) return -1;
        try {
            Object v = Core.value("shell.su", Core.args("script", script, "timeout", timeoutSeconds));
            int code = v instanceof Number ? ((Number) v).intValue() : -1;
            if (code == -2) {
                forgetSu();
                return -1;
            }
            return code;
        } catch (IOException e) {
            return FAILED;
        }
    }
}
