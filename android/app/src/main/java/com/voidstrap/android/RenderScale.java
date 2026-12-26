package com.voidstrap.android;

import android.content.Context;
import android.hardware.display.DisplayManager;
import android.os.Build;
import android.util.DisplayMetrics;
import android.view.Display;

import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.Arrays;
import java.util.Map;

final class RenderScale {
    static final String KEY = "DFIntDebugDynamicRenderKiloPixels";

    private static final String STATE = "/data/local/tmp/voidstrap_render_";
    private static final int[] HEIGHTS = {240, 360, 480, 540, 720, 900, 1080, 1440};
    private static final int MIN_PERCENT = 30;
    private static final int MAX_PERCENT = 90;

    private static final String UNDO = "case $(getprop ro.build.version.sdk) in\n"
            + "31|32) cmd game downscale disable $p;;\n"
            + "33) device_config delete game_overlay $p; cmd game mode 1 $p;;\n"
            + "*) cmd game set --downscale disable $p; cmd game mode 1 $p;;\n"
            + "esac >/dev/null 2>&1\n";

    static final String RESET = "for f in " + STATE + "*; do\n"
            + "[ -f \"$f\" ] || continue\n"
            + "p=${f#" + STATE + "}\n"
            + UNDO
            + "rm -f \"$f\"; K=1\n"
            + "done\n";

    private RenderScale() {
    }

    private static int screenHeight(Context c) {
        DisplayManager displays = c.getSystemService(DisplayManager.class);
        Display display = displays == null ? null : displays.getDisplay(Display.DEFAULT_DISPLAY);
        if (display == null) return 0;
        DisplayMetrics size = new DisplayMetrics();
        display.getRealMetrics(size);
        return Math.min(size.widthPixels, size.heightPixels);
    }

    private static int percent(int height, int screen) {
        return screen <= 0 ? 100 : Math.round(height * 20f / screen) * 5;
    }

    static int[] heights(Context c) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) return new int[0];
        int screen = screenHeight(c);
        return Arrays.stream(HEIGHTS).filter(h -> percent(h, screen) >= MIN_PERCENT && percent(h, screen) <= MAX_PERCENT).toArray();
    }

    static long kiloPixels(int height) {
        return Math.round(height * 16.0 / 9.0) * height / 1000;
    }

    static int height(Context c, Map<String, Object> flags) {
        long wanted;
        try {
            wanted = Long.parseLong(String.valueOf(flags.get(KEY)).trim());
        } catch (NumberFormatException e) {
            return 0;
        }
        if (wanted <= 0 || wanted >= kiloPixels(screenHeight(c))) return 0;
        int best = 0;
        for (int h : heights(c)) if (best == 0 || Math.abs(kiloPixels(h) - wanted) < Math.abs(kiloPixels(best) - wanted)) best = h;
        return best;
    }

    static String ratio(Context c, Map<String, Object> flags) {
        int height = height(c, flags);
        if (height == 0) return "";
        int percent = percent(height, screenHeight(c));
        return "0." + (percent % 10 == 0 ? percent / 10 : percent);
    }

    static int sync(Context c, String pkg, String ratio, boolean restart) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S || !pkg.matches("[A-Za-z0-9_.]+")) return 0;
        String applied = applied(pkg);
        if (ratio.isEmpty() && applied.isEmpty()) return 0;
        FlagWriter.Mode mode = FlagWriter.mode(c);
        if (mode == FlagWriter.Mode.NONE) return ratio.equals(applied) ? 0 : R.string.flags_launch_not_applied;
        int code = FlagWriter.raw(mode, script(pkg, ratio, applied, restart), 15);
        if (code == FlagWriter.OK) return 0;
        ModLog.add("render resolution failed for " + pkg + ", scale " + (ratio.isEmpty() ? "off" : ratio) + ", mode " + mode + ", exit " + code);
        return R.string.presets_resolution_failed;
    }

    private static String applied(String pkg) {
        File state = new File(STATE + pkg);
        if (!state.exists()) return "";
        try {
            return new String(Files.readAllBytes(state.toPath()), StandardCharsets.UTF_8).trim();
        } catch (IOException e) {
            return "unknown";
        }
    }

    private static String script(String pkg, String ratio, String applied, boolean restart) {
        String change = ratio.isEmpty()
                ? UNDO + "rm -f " + STATE + "$p\n"
                : "case $(getprop ro.build.version.sdk) in\n"
                + "31|32) cmd game downscale " + ratio + " $p || exit 2;;\n"
                + "33) device_config put game_overlay $p mode=2,downscaleFactor=" + ratio + " && sleep 1 && cmd game mode 2 $p || exit 2;;\n"
                + "*) cmd game set --downscale " + ratio + " $p && cmd game list-modes $p | grep -q 'mode: custom' || exit 2;;\n"
                + "esac >/dev/null 2>&1\n"
                + "rm -f " + STATE + "$p\n"
                + "echo " + ratio + " > " + STATE + "$p && chmod 0644 " + STATE + "$p || exit 2\n";
        String stop = restart && !ratio.equals(applied) ? "[ -z \"$(pidof $p)\" ] || am force-stop $p\n" : "";
        return "p=" + pkg + "\n" + change + stop + "exit 0\n";
    }
}
