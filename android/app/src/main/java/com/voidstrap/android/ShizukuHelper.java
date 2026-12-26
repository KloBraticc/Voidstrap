package com.voidstrap.android;

import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.os.RemoteException;
import android.os.SystemClock;

import androidx.appcompat.app.AppCompatActivity;
import androidx.lifecycle.Lifecycle;

import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

import moe.shizuku.server.IRemoteProcess;
import moe.shizuku.server.IShizukuService;
import rikka.shizuku.Shizuku;

public final class ShizukuHelper {
    public static final String MANAGER = "moe.shizuku.privileged.api";
    private static final String USED = "shizukuUsed";
    private static final int REQUEST = 4201;
    private static final long START_TIMEOUT_MS = 20_000;
    private static final long PERMISSION_POLL_MS = 750;
    private static final long NO_ANSWER_MS = 6_000;
    private static final AtomicBoolean REGISTERED = new AtomicBoolean();

    public enum State { NOT_INSTALLED, NOT_RUNNING, TOO_OLD, NEEDS_PERMISSION, READY }

    public interface Result {
        void done(boolean started, int message);
    }

    private ShizukuHelper() {
    }

    public static State state(Context c) {
        boolean alive = Crash.call("shizuku ping", Shizuku::pingBinder, false);
        if (!alive) return installed(c) ? State.NOT_RUNNING : State.NOT_INSTALLED;
        if (Crash.call("shizuku version", Shizuku::isPreV11, true)) return State.TOO_OLD;
        boolean granted = Crash.call("shizuku permission", () -> Shizuku.checkSelfPermission() == PackageManager.PERMISSION_GRANTED, false);
        return granted ? State.READY : State.NEEDS_PERMISSION;
    }

    public static boolean installed(Context c) {
        try {
            c.getPackageManager().getPackageInfo(MANAGER, 0);
            return true;
        } catch (PackageManager.NameNotFoundException e) {
            return false;
        }
    }

    public static void openManager(Context c) {
        Intent launch = c.getPackageManager().getLaunchIntentForPackage(MANAGER);
        try {
            if (launch != null) {
                c.startActivity(launch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
                return;
            }
            c.startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse("market://details?id=" + MANAGER)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
        } catch (RuntimeException e) {
            try {
                c.startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse("https://shizuku.rikka.app/")).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
            } catch (RuntimeException ignored) {
            }
        }
    }

    public static void start(AppCompatActivity a, Result result) {
        Context app = a.getApplicationContext();
        Store store = Store.get(app);
        State s = state(app);
        if (s == State.NOT_INSTALLED || s == State.NOT_RUNNING) {
            openManager(a);
            result.done(false, s == State.NOT_INSTALLED ? R.string.shizuku_not_installed : R.string.shizuku_not_running);
            return;
        }
        if (s == State.TOO_OLD) {
            result.done(false, R.string.shizuku_too_old);
            return;
        }
        if (s == State.NEEDS_PERMISSION) {
            new PermissionRequest(a, store, result).begin();
            return;
        }
        launch(app, store, result);
    }

    private static final class PermissionRequest implements Shizuku.OnRequestPermissionResultListener, Runnable {
        private final AppCompatActivity activity;
        private final Context app;
        private final Store store;
        private final Result result;
        private long visibleSince = -1;
        private boolean finished;

        PermissionRequest(AppCompatActivity activity, Store store, Result result) {
            this.activity = activity;
            this.app = activity.getApplicationContext();
            this.store = store;
            this.result = result;
        }

        void begin() {
            Shizuku.addRequestPermissionResultListener(this, store.main);
            try {
                Shizuku.requestPermission(REQUEST);
            } catch (RuntimeException e) {
                Crash.report("shizuku request", e);
                finish(R.string.shizuku_failed);
                return;
            }
            store.main.postDelayed(this, PERMISSION_POLL_MS);
        }

        @Override
        public void onRequestPermissionResult(int code, int grant) {
            if (code == REQUEST) finish(grant == PackageManager.PERMISSION_GRANTED ? 0 : R.string.shizuku_denied);
        }

        @Override
        public void run() {
            if (finished) return;
            State current = state(app);
            if (current == State.READY) {
                finish(0);
                return;
            }
            if (current != State.NEEDS_PERMISSION || activity.isDestroyed()) {
                finish(R.string.shizuku_failed);
                return;
            }
            long now = SystemClock.elapsedRealtime();
            if (!activity.getLifecycle().getCurrentState().isAtLeast(Lifecycle.State.RESUMED)) visibleSince = -1;
            else if (visibleSince < 0) visibleSince = now;
            else if (now - visibleSince >= NO_ANSWER_MS) {
                finish(R.string.shizuku_no_answer);
                return;
            }
            store.main.postDelayed(this, PERMISSION_POLL_MS);
        }

        private void finish(int error) {
            if (finished) return;
            finished = true;
            store.main.removeCallbacks(this);
            Shizuku.removeRequestPermissionResultListener(this);
            if (error == 0) launch(app, store, result);
            else result.done(false, error);
        }
    }

    private static void launch(Context app, Store store, Result result) {
        store.work.execute(() -> {
            int expectedUid = serverUid();
            boolean ok = validUid(expectedUid) && startBlocking(app, expectedUid);
            if (ok) store.putSetting(USED, "1");
            store.main.post(() -> result.done(ok, ok ? R.string.shizuku_started : R.string.shizuku_failed));
        });
    }

    public static void register(Context c) {
        if (c == null || !REGISTERED.compareAndSet(false, true)) return;
        Context app = c.getApplicationContext();
        Shizuku.addBinderReceivedListenerSticky(() -> Store.get(app).work.execute(() -> {
            keepHelper(app);
            Store.get(app).changed();
        }));
    }

    public static void keepHelper(Context c) {
        Context app = c.getApplicationContext();
        if (FlagWriter.rootEnabled(app)) return;
        if (state(app) != State.READY) return;
        int expectedUid = serverUid();
        int currentUid = Helper.uidNow();
        if (!validUid(expectedUid) || currentUid == expectedUid || currentUid == 0) return;
        if (startBlocking(app, expectedUid)) Store.get(app).putSetting(USED, "1");
    }

    private static int serverUid() {
        return Crash.call("shizuku uid", Shizuku::getUid, -1);
    }

    private static boolean validUid(int uid) {
        return uid == 0 || uid == HelperServer.SHELL_UID;
    }

    private static synchronized boolean startBlocking(Context app, int expectedUid) {
        if (Helper.uidNow() == expectedUid) return true;
        try {
            String result = runStartCommand(app);
            long deadline = SystemClock.elapsedRealtime() + 8000;
            while (SystemClock.elapsedRealtime() < deadline) {
                if (Helper.uidNow() == expectedUid) return true;
                SystemClock.sleep(400);
            }
            throw new IOException("The helper did not answer. The start command " + result);
        } catch (RemoteException | IOException | RuntimeException e) {
            Crash.report("shizuku start", e);
            return false;
        }
    }

    private static String runStartCommand(Context app) throws RemoteException, IOException {
        IRemoteProcess process = IShizukuService.Stub.asInterface(Shizuku.getBinder())
                .newProcess(new String[] {"sh", "-c", "{ " + Helper.deviceCommand(app) + "; } 2>&1"}, null, null);
        if (!process.waitForTimeout(START_TIMEOUT_MS, TimeUnit.MILLISECONDS.name())) {
            process.destroy();
            throw new IOException("The start command did not finish");
        }
        int exit = process.exitValue();
        String result = "returned " + exit + ": " + output(process);
        if (exit != 0) throw new IOException("The start command " + result);
        return result;
    }

    private static String output(IRemoteProcess process) throws RemoteException, IOException {
        byte[] text = new byte[1024];
        try (InputStream in = new ParcelFileDescriptor.AutoCloseInputStream(process.getInputStream())) {
            int length = in.read(text);
            return length <= 0 ? "" : new String(text, 0, length, StandardCharsets.UTF_8).trim();
        }
    }
}
