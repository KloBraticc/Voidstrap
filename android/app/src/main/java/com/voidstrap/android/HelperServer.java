package com.voidstrap.android;

import java.io.IOException;
import java.io.InputStream;

public final class HelperServer {
    static final String PORT_FILE = "/data/local/tmp/voidstrap_helper_port";
    static final String BINARY = "/data/local/tmp/voidstrap_helper";
    static final String LIBRARY = "libvoidstrap_helper.so";
    static final int VERSION = BuildConfig.VERSION_CODE;
    static final String STREAM_START = "START";
    static final String STREAM_EXIT = "EXIT";
    static final String STREAM_IDLE = "IDLE";
    static final int SHELL_UID = 2000;
    private static final int UIDS_PER_USER = 100_000;
    static final String CACHE_LIST = "/data/local/tmp/voidstrap_cache_";
    private static final String CLEANUP_END = "VOIDSTRAP_CLEANUP_END";
    static final String CLEANUP = "K=0\n"
            + "for f in " + FlagWriter.PATH + " " + FlagWriter.PATH + ".new /data/local/tmp/voidstrap_flag_session /data/local/tmp/voidstrap_flag_watch.sh " + LibraryData.JOINS + "; do [ -e \"$f\" ] && K=1; rm -f \"$f\"; done\n"
            + "[ -e " + FlagWriter.REFRESH_BACKUP + " ] && K=1\n"
            + "[ \"$(getprop " + FlagWriter.GAME_FPS_CAP + ")\" = true ] && K=1\n"
            + FlagWriter.RESTORE_REFRESH
            + RenderScale.RESET
            + "setprop " + FlagWriter.GAME_FPS_CAP + " false\n"
            + "NS=''\n"
            + "if nsenter -t 1 -m -- true 2>/dev/null; then NS='nsenter -t 1 -m --'; fi\n"
            + "grep /voidstrap_mods/ /proc/1/mountinfo | while read -r a b c r m rest; do $NS umount -l \"$m\" 2>/dev/null; done\n"
            + "[ -d " + ModEngine.REMOTE_DIR + " ] && K=1\n"
            + "for f in " + CACHE_LIST + "*; do\n"
            + "  [ -f \"$f\" ] || continue\n"
            + "  p=${f#" + CACHE_LIST + "}\n"
            + "  while read -r h; do [ -n \"$h\" ] && rm -f \"/data/data/$p/cache/rbx-storage/${h%${h#??}}/$h\"; done < \"$f\"\n"
            + "  rm -f \"$f\"; K=1\n"
            + "done\n"
            + "rm -f " + PORT_FILE + " " + BINARY + "\n"
            + "rm -rf " + ModEngine.REMOTE_DIR + "\n"
            + "if [ $K = 1 ]; then for p in " + Targets.GLOBAL + " " + Targets.VN + "; do am force-stop $p 2>/dev/null; done; fi\n"
            + "exit 0\n";

    private HelperServer() {
    }

    static int androidUserId(int uid) {
        return uid / UIDS_PER_USER;
    }

    static String launchLine(String pkg, int uid, String token) {
        String packagePath = "pm path --user " + androidUserId(uid) + " " + pkg;
        String fallbackPath = "pm path " + pkg;
        String tmp = BINARY + ".new";
        return "TMPDIR=/data/local/tmp\nexport TMPDIR\n"
                + "p=$(" + packagePath + " 2>/dev/null | sed -n 's/^package://p' | grep base.apk | head -n 1)\n"
                + "[ -z \"$p\" ] && p=$(" + fallbackPath + " 2>/dev/null | sed -n 's/^package://p' | grep base.apk | head -n 1)\n"
                + "[ -z \"$p\" ] && p=$(" + packagePath + " 2>/dev/null | sed -n '1s/^package://p')\n"
                + "[ -z \"$p\" ] && p=$(" + fallbackPath + " 2>/dev/null | sed -n '1s/^package://p')\n"
                + "[ -z \"$p\" ] && { echo 'Voidstrap is not installed'; exit 1; }\n"
                + "b=$(ls \"${p%/*}\"/lib/*/" + LIBRARY + " 2>/dev/null | head -n 1)\n"
                + "[ -z \"$b\" ] && { echo 'The Voidstrap helper is missing from this install'; exit 1; }\n"
                + "rm -f " + tmp + "\n"
                + "cp \"$b\" " + tmp + " && chmod 0700 " + tmp + " && mv -f " + tmp + " " + BINARY + " || { echo 'The Voidstrap helper could not be copied'; exit 1; }\n"
                + "RUN=nohup\n"
                + "if command -v setsid >/dev/null 2>&1; then RUN=setsid; fi\n"
                + "$RUN " + BINARY + " " + pkg + " " + uid + " " + token + " \"$p\" >/dev/null 2>&1 <<'" + CLEANUP_END + "' &\n"
                + CLEANUP
                + CLEANUP_END + "\n";
    }

    public static void main(String[] args) {
        if (args.length < 3) return;
        start(args[0], args[1], args[2]);
    }

    static int start(String pkg, String uid, String token) {
        if (pkg == null || uid == null || token == null || !pkg.matches("[A-Za-z0-9_.]+") || !uid.matches("[0-9]{1,9}") || !token.matches("[0-9a-f]{32}")) return -1;
        long before = new java.io.File(PORT_FILE).lastModified();
        try {
            Process p = new ProcessBuilder("sh", "-c", launchLine(pkg, Integer.parseInt(uid), token))
                    .redirectErrorStream(true)
                    .start();
            byte[] buf = new byte[4096];
            try (InputStream out = p.getInputStream()) {
                while (out.read(buf) > 0) {
                }
            }
            int code = p.waitFor();
            if (code == 0) {
                long deadline = System.currentTimeMillis() + 1500;
                while (System.currentTimeMillis() < deadline) {
                    java.io.File pf = new java.io.File(PORT_FILE);
                    if (pf.exists() && pf.lastModified() != before) break;
                    Thread.sleep(100);
                }
            }
            return code;
        } catch (IOException e) {
            return -1;
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            return -1;
        }
    }
}
