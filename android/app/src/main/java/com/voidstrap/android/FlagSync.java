package com.voidstrap.android;

import android.app.Dialog;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.res.ColorStateList;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.os.BatteryManager;
import android.os.Build;
import android.os.Bundle;
import android.provider.Settings;
import android.view.View;
import android.widget.LinearLayout;

import androidx.annotation.Nullable;
import androidx.appcompat.app.AppCompatActivity;

import org.json.JSONObject;

import java.net.Inet4Address;

public final class FlagSync {
    private static final long SETUP_POLL_MS = 1000;
    private static final String PLATFORM_TOOLS = "https://developer.android.com/tools/releases/platform-tools";
    private static final String USB_DRIVERS = "https://developer.android.com/studio/run/oem-usb";
    private static final String USB_STATE = "android.hardware.usb.action.USB_STATE";
    private static boolean asked;

    public interface Done {
        void run(boolean reported);
    }

    private FlagSync() {
    }

    private static boolean seen(Context c) {
        return "1".equals(Store.get(c).setting("helperSeen", "0"));
    }

    public static String status(Context c) {
        switch (FlagWriter.mode(c)) {
            case HELPER:
                return c.getString(Helper.uid() == 0 ? R.string.flags_status_helper_root : R.string.flags_status_helper);
            case ROOT:
                return c.getString(R.string.flags_status_root);
            default:
                return c.getString(seen(c) ? R.string.flags_status_stopped : R.string.flags_status_none);
        }
    }

    static void bindAccess(AppCompatActivity a, Row row) {
        FlagWriter.Mode mode = FlagWriter.mode(a);
        boolean ready = mode == FlagWriter.Mode.HELPER || mode == FlagWriter.Mode.ROOT;
        if (mode == FlagWriter.Mode.HELPER && !seen(a)) Store.get(a).putSetting("helperSeen", "1");
        row.set(ready ? R.drawable.ic_checkmark_circle : R.drawable.ic_warning, a.getString(R.string.settings_helper), status(a));
        row.icon.setImageTintList(ColorStateList.valueOf(a.getColor(ready ? R.color.vs_success : R.color.vs_caution)));
        row.detail.setMaxLines(4);
        row.chevron.setVisibility(ready ? View.VISIBLE : View.GONE);
        row.action.setVisibility(ready ? View.GONE : View.VISIBLE);
        row.action.setText(R.string.apply_setup);
        row.action.setOnClickListener(v -> setup(a));
        row.view.setOnClickListener(v -> setup(a));
    }

    private static boolean debuggingOn(Context c) {
        return Settings.Global.getInt(c.getContentResolver(), Settings.Global.ADB_ENABLED, 0) == 1
                || Settings.Global.getInt(c.getContentResolver(), "adb_wifi_enabled", 0) == 1;
    }

    private enum UsbLink { DEBUGGING_OFF, UNPLUGGED, CHARGE_ONLY, NO_ADB, READY }

    private static UsbLink usbLink(Context c) {
        if (Settings.Global.getInt(c.getContentResolver(), Settings.Global.ADB_ENABLED, 0) != 1) return UsbLink.DEBUGGING_OFF;
        Intent battery = sticky(c, Intent.ACTION_BATTERY_CHANGED);
        boolean usbPower = battery != null && battery.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) == BatteryManager.BATTERY_PLUGGED_USB;
        Intent usb = sticky(c, USB_STATE);
        if (usb == null) return usbPower ? UsbLink.READY : UsbLink.UNPLUGGED;
        if (!usb.getBooleanExtra("connected", false)) return usbPower ? UsbLink.CHARGE_ONLY : UsbLink.UNPLUGGED;
        return usb.getBooleanExtra("adb", false) ? UsbLink.READY : UsbLink.NO_ADB;
    }

    @Nullable
    private static Intent sticky(Context c, String action) {
        try {
            return androidx.core.content.ContextCompat.registerReceiver(c, null, new IntentFilter(action), androidx.core.content.ContextCompat.RECEIVER_EXPORTED);
        } catch (RuntimeException e) {
            return null;
        }
    }

    private static int usbText(UsbLink link) {
        switch (link) {
            case DEBUGGING_OFF: return R.string.setup_usb_debugging_off;
            case UNPLUGGED: return R.string.setup_usb_unplugged;
            case CHARGE_ONLY: return R.string.setup_usb_charge_only;
            case NO_ADB: return R.string.setup_usb_no_adb;
            default: return R.string.setup_usb_ready;
        }
    }

    private static void usbStep(AppCompatActivity a, Row row, boolean running) {
        UsbLink link = running ? UsbLink.READY : usbLink(a);
        boolean ok = link == UsbLink.READY;
        row.set(ok ? R.drawable.ic_checkmark_circle : R.drawable.ic_usb, a.getString(R.string.setup_usb),
                a.getString(running ? R.string.setup_run_done : usbText(link)));
        row.icon.setImageTintList(ColorStateList.valueOf(a.getColor(ok ? R.color.vs_success : R.color.vs_caution)));
        boolean actionable = !running && (link == UsbLink.READY || link == UsbLink.NO_ADB || link == UsbLink.DEBUGGING_OFF);
        row.detail.setMaxLines(Integer.MAX_VALUE);
        row.detail.setVisibility(View.VISIBLE);
        row.chevron.setVisibility(actionable ? View.VISIBLE : View.GONE);
        row.view.setOnClickListener(v -> {
            if (link == UsbLink.READY) Ui.openWeb(a, USB_DRIVERS);
            else openDeveloperOptions(a);
        });
        row.view.setClickable(actionable);
        row.view.setFocusable(actionable);
        row.view.setAlpha(1f);
    }

    private static void openDeveloperOptions(AppCompatActivity a) {
        try {
            a.startActivity(new Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS));
        } catch (RuntimeException e) {
            try {
                a.startActivity(new Intent(Settings.ACTION_DEVICE_INFO_SETTINGS));
            } catch (RuntimeException ignored) {
            }
        }
    }

    private static void openWirelessDebugging(AppCompatActivity a) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) {
            openDeveloperOptions(a);
            return;
        }
        Bundle args = new Bundle();
        args.putString(":settings:fragment_args_key", "toggle_adb_wireless");
        Intent intent = new Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS)
                .putExtra(":settings:fragment_args_key", "toggle_adb_wireless")
                .putExtra(":settings:show_fragment_args", args);
        try {
            a.startActivity(intent);
        } catch (RuntimeException e) {
            openDeveloperOptions(a);
        }
    }

    @Nullable
    private static String wifiAddress(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        Network network = cm == null ? null : cm.getActiveNetwork();
        NetworkCapabilities caps = network == null ? null : cm.getNetworkCapabilities(network);
        LinkProperties link = network == null ? null : cm.getLinkProperties(network);
        if (caps == null || link == null || !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) return null;
        for (LinkAddress address : link.getLinkAddresses()) {
            if (address.getAddress() instanceof Inet4Address && !address.getAddress().isLoopbackAddress())
                return address.getAddress().getHostAddress();
        }
        return null;
    }

    public static void ask(androidx.fragment.app.Fragment f) {
        Store store = Store.get(f.requireContext());
        if (asked || "1".equals(store.setting(AUTO_ASKED, "0"))) return;
        store.main.postDelayed(() -> {
            if (asked || !f.isAdded() || !f.isResumed() || f.isHidden() || "1".equals(store.setting(AUTO_ASKED, "0"))) return;
            FlagWriter.Mode m = FlagWriter.mode(f.requireContext());
            if (m != FlagWriter.Mode.NONE) return;
            store.putSetting(AUTO_ASKED, "1");
            setup((AppCompatActivity) f.requireActivity());
        }, 800);
    }

    private static final String LADB = "app.ladb.connect";
    private static final String AUTO_ASKED = "helperSetupOffered";

    public static void setup(AppCompatActivity a) {
        asked = true;
        if (FlagWriter.mode(a) != FlagWriter.Mode.NONE) {
            Ui.say(a, status(a));
            return;
        }
        Store store = Store.get(a);
        String command = Helper.command(a);
        LinearLayout list = new LinearLayout(a);
        list.setOrientation(LinearLayout.VERTICAL);
        String device = Helper.deviceCommand(a);
        LinearLayout computer = new LinearLayout(a);
        computer.setOrientation(LinearLayout.VERTICAL);
        Row shizuku = Row.inflate(list);
        Row ladb = Row.inflate(list);
        Row onDevice = Row.inflate(list);
        Row toggle = Row.inflate(list);
        Row getAdb = Row.inflate(computer);
        Row debugging = Row.inflate(computer);
        Row usb = Row.inflate(computer);
        Row wireless = Row.inflate(computer);
        Row start = Row.inflate(computer);
        for (Row row : new Row[]{shizuku, ladb, onDevice, toggle}) list.addView(row.view);
        for (Row row : new Row[]{getAdb, debugging, usb, wireless, start}) computer.addView(row.view);
        list.addView(computer);
        UsbLink plugged = usbLink(a);
        toggle.set(R.drawable.ic_usb, a.getString(R.string.setup_computer), a.getString(R.string.setup_computer_body));
        toggle.chevron.setVisibility(View.VISIBLE);
        toggle.view.setOnClickListener(v -> unfold(toggle, computer, computer.getVisibility() != View.VISIBLE));
        unfold(toggle, computer, plugged == UsbLink.READY || plugged == UsbLink.NO_ADB);
        boolean[] shizukuBusy = new boolean[1];
        int[] shizukuError = new int[1];
        ShizukuHelper.State[] shizukuErrorState = new ShizukuHelper.State[1];
        Dialog[] sheet = new Dialog[1];
        String[] bound = new String[1];
        Runnable bind = () -> {
            boolean running = Helper.uidNow() >= 0;
            boolean adb = running || debuggingOn(a);
            ShizukuHelper.State shizukuState = ShizukuHelper.state(a);
            Intent ladbApp = a.getPackageManager().getLaunchIntentForPackage(LADB);
            if (shizukuState != shizukuErrorState[0]) shizukuError[0] = 0;
            String current = (ladbApp != null) + " " + running + " " + adb + " " + usbLink(a) + " " + wifiAddress(a) + " " + shizukuState + " " + shizukuBusy[0] + " " + shizukuError[0];
            if (current.equals(bound[0])) return;
            bound[0] = current;
            step(a, debugging, R.drawable.ic_bug, R.string.setup_debugging, R.string.setup_debugging_body, adb, true, () -> openDeveloperOptions(a));
            usbStep(a, usb, running);
            String ip = wifiAddress(a);
            step(a, wireless, R.drawable.ic_wifi, R.string.setup_wireless, 0, running, ip != null, () -> openWirelessDebugging(a));
            wireless.detail.setText(running ? a.getString(R.string.setup_run_done)
                    : ip == null ? a.getString(R.string.setup_wireless_no_wifi)
                    : a.getString(Build.VERSION.SDK_INT >= Build.VERSION_CODES.R ? R.string.setup_wireless_body : R.string.setup_wireless_legacy, ip));
            wireless.detail.setMaxLines(Integer.MAX_VALUE);
            wireless.detail.setVisibility(View.VISIBLE);
            step(a, getAdb, R.drawable.ic_arrow_download, R.string.setup_get_adb, R.string.setup_get_adb_body, running, true, () -> Ui.openWeb(a, PLATFORM_TOOLS));
            getAdb.detail.setMaxLines(Integer.MAX_VALUE);
            step(a, start, R.drawable.ic_play, R.string.setup_run, 0, running, true, () -> {
                if (command == null) return;
                Ui.copy(a, a.getString(R.string.setup_run), command);
                Notify.say(a, Notify.COPY, R.string.setup_copied);
            });
            start.detail.setText(running ? a.getString(R.string.setup_run_done)
                    : command == null ? a.getString(R.string.setup_run_unavailable) : a.getString(R.string.setup_run_body, command));
            start.detail.setMaxLines(Integer.MAX_VALUE);
            start.detail.setVisibility(View.VISIBLE);
            step(a, ladb, R.drawable.ic_code, R.string.setup_ladb, 0, running, true, () -> {
                if (ladbApp == null) {
                    Ui.openWeb(a, "https://play.google.com/store/apps/details?id=" + LADB);
                    return;
                }
                Ui.copy(a, a.getString(R.string.setup_ladb), device);
                Notify.say(a, Notify.COPY, R.string.setup_copied);
                Crash.run("open ladb", () -> a.startActivity(ladbApp));
            });
            ladb.detail.setText(running ? R.string.setup_run_done : ladbApp != null ? R.string.setup_ladb_open : R.string.setup_ladb_install);
            ladb.detail.setMaxLines(Integer.MAX_VALUE);
            ladb.detail.setVisibility(View.VISIBLE);
            step(a, onDevice, R.drawable.ic_play, R.string.setup_device, 0, running, true, () -> {
                Ui.copy(a, a.getString(R.string.setup_device), device);
                Notify.say(a, Notify.COPY, R.string.setup_copied);
            });
            onDevice.detail.setText(running ? a.getString(R.string.setup_run_done) : a.getString(R.string.setup_device_body, device));
            onDevice.detail.setMaxLines(Integer.MAX_VALUE);
            onDevice.detail.setVisibility(View.VISIBLE);
            step(a, shizuku, R.drawable.ic_shield_checkmark, R.string.setup_shizuku, 0, running, !shizukuBusy[0], () -> {
                if (shizukuBusy[0]) return;
                shizukuBusy[0] = true;
                shizukuError[0] = 0;
                shizuku.detail.setText(R.string.shizuku_starting);
                ShizukuHelper.start(a, (started, message) -> {
                    shizukuBusy[0] = false;
                    if (a.isFinishing() || a.isDestroyed()) return;
                    if (started) {
                        Notify.say(a, Notify.GENERAL, message);
                    } else if (sheet[0] != null && sheet[0].isShowing()) {
                        shizukuErrorState[0] = ShizukuHelper.state(a);
                        shizukuError[0] = message;
                    } else {
                        Ui.say(a, message);
                    }
                    Helper.uidNow();
                });
            });
            shizuku.detail.setText(running ? R.string.setup_run_done : shizukuBusy[0] ? R.string.shizuku_starting
                    : shizukuError[0] != 0 ? shizukuError[0] : shizukuDetail(shizukuState));
            shizuku.detail.setMaxLines(Integer.MAX_VALUE);
            shizuku.detail.setVisibility(View.VISIBLE);
            if (running && sheet[0] != null && sheet[0].isShowing()) {
                store.putSetting("helperSeen", "1");
                store.changed();
                sheet[0].dismiss();
            }
        };
        Runnable[] poll = new Runnable[1];
        poll[0] = () -> {
            bind.run();
            if (sheet[0] != null && sheet[0].isShowing()) store.main.postDelayed(poll[0], SETUP_POLL_MS);
        };
        bind.run();
        sheet[0] = Ui.surface(a, R.string.setup_title, R.string.setup_body, list, () -> store.main.removeCallbacks(poll[0]));
        sheet[0].show();
        store.main.postDelayed(poll[0], SETUP_POLL_MS);
    }

    private static void unfold(Row toggle, View content, boolean open) {
        content.setVisibility(open ? View.VISIBLE : View.GONE);
        toggle.chevron.setImageResource(open ? R.drawable.ic_chevron_up : R.drawable.ic_chevron_down);
        androidx.core.view.ViewCompat.setStateDescription(toggle.view, toggle.view.getContext().getString(open ? R.string.common_expanded : R.string.common_collapsed));
    }

    private static int shizukuDetail(ShizukuHelper.State state) {
        switch (state) {
            case READY: return R.string.setup_shizuku_ready;
            case NEEDS_PERMISSION: return R.string.setup_shizuku_permission;
            case NOT_RUNNING: return R.string.setup_shizuku_not_running;
            case TOO_OLD: return R.string.shizuku_too_old;
            default: return R.string.setup_shizuku_install;
        }
    }

    private static void step(Context c, Row row, int icon, int title, int body, boolean done, boolean available, Runnable action) {
        boolean actionable = !done && available;
        row.set(done ? R.drawable.ic_checkmark_circle : icon, c.getString(title), body == 0 ? "" : c.getString(body));
        row.icon.setImageTintList(ColorStateList.valueOf(done ? c.getColor(R.color.vs_success) : Ui.attr(c, R.attr.vsTextSecondary)));
        row.detail.setMaxLines(4);
        row.chevron.setVisibility(actionable ? View.VISIBLE : View.GONE);
        row.view.setOnClickListener(v -> action.run());
        row.view.setClickable(actionable);
        row.view.setFocusable(actionable);
        row.view.setAlpha(done || available ? 1f : 0.5f);
    }

    public static void apply(AppCompatActivity a, boolean quiet, @Nullable Done done) {
        FlagWriter.Mode mode = FlagWriter.mode(a);
        if (mode == FlagWriter.Mode.HELPER || mode == FlagWriter.Mode.ROOT) {
            write(a, mode, quiet, done);
            return;
        }
        if (!quiet) setup(a);
        if (done != null) done.run(false);
    }

    public static void remove(AppCompatActivity a) {
        FlagWriter.Mode mode = FlagWriter.mode(a);
        if (mode != FlagWriter.Mode.HELPER && mode != FlagWriter.Mode.ROOT) {
            setup(a);
            return;
        }
        Store store = Store.get(a);
        store.work.execute(() -> {
            int r = FlagWriter.remove(a, mode, true);
            if (r == FlagWriter.OK) FlagWriter.setRemovedFromRoblox(a, true);
            store.main.post(() -> report(a, r, R.string.flags_sync_removed));
        });
    }

    private static void write(AppCompatActivity a, FlagWriter.Mode mode, boolean quiet, @Nullable Done done) {
        Store store = Store.get(a);
        JSONObject values = store.flags.active().valuesJson();
        int count = values.length();
        String json = values.toString();
        if (FlagWriter.tooLarge(json)) {
            Ui.say(a, R.string.flags_too_large);
            if (done != null) done.run(true);
            return;
        }
        store.work.execute(() -> {
            int r = count == 0 ? FlagWriter.remove(a, mode, false) : FlagWriter.write(mode, json);
            if (r == FlagWriter.OK) FlagWriter.setRemovedFromRoblox(a, false);
            boolean readable = r == FlagWriter.OK && FlagWriter.readable(json);
            store.main.post(() -> {
                if (a.isFinishing() || a.isDestroyed()) return;
                if (r == FlagWriter.OK && !readable) Ui.say(a, R.string.flags_sync_unreadable);
                else if (r == FlagWriter.OK && count == 0) Notify.say(a, Notify.FLAGS, R.string.flags_sync_removed);
                else if (r == FlagWriter.OK) Notify.say(a, Notify.FLAGS, a.getResources().getQuantityString(quiet ? R.plurals.flags_sync_saved : R.plurals.flags_sync_applied, count, count));
                else report(a, r, 0);
                if (done != null) done.run(true);
            });
        });
    }

    private static void report(AppCompatActivity a, int result, int okText) {
        if (a.isFinishing() || a.isDestroyed()) return;
        if (result == FlagWriter.OK) Notify.say(a, Notify.FLAGS, okText);
        else if (result == FlagWriter.DENIED) Ui.say(a, R.string.flags_sync_denied);
        else Ui.say(a, R.string.flags_sync_failed);
    }

    public static LinearLayout rootRow(LinearLayout parent, AppCompatActivity a) {
        Context c = a;
        Store store = Store.get(a);
        boolean rooted = FlagWriter.rootAvailable(c);
        boolean directRoot = FlagWriter.rootEnabled(c);
        boolean helperRoot = !directRoot && Helper.uid() == 0;
        boolean enabled = directRoot || helperRoot;
        com.google.android.material.materialswitch.MaterialSwitch toggle = new com.google.android.material.materialswitch.MaterialSwitch(c);
        toggle.setChecked(enabled);
        toggle.setEnabled(!helperRoot);
        toggle.setContentDescription(c.getString(R.string.settings_root));
        int summary = helperRoot ? R.string.settings_root_helper : enabled ? R.string.settings_root_on : rooted ? R.string.settings_root_body : R.string.settings_root_untested;
        LinearLayout row = SettingRows.row(parent, c.getString(R.string.settings_root), c.getString(summary), toggle);
        row.setOnClickListener(x -> {
            if (toggle.isEnabled()) toggle.toggle();
        });
        toggle.setOnCheckedChangeListener((b, on) -> {
            if (!on) {
                FlagWriter.setRootEnabled(c, false);
                store.changed();
                return;
            }
            if (FlagWriter.rootEnabled(c)) return;
            toggle.setEnabled(false);
            com.google.android.material.snackbar.Snackbar waiting = Ui.make(a, c.getString(R.string.settings_root_waiting));
            if (waiting != null) {
                waiting.setDuration(com.google.android.material.snackbar.Snackbar.LENGTH_INDEFINITE);
                waiting.show();
            }
            Context app = c.getApplicationContext();
            store.work.execute(() -> {
                int r = FlagWriter.testRoot();
                if (r == FlagWriter.OK) {
                    FlagWriter.setRootEnabled(app, true);
                    Helper.keepRootHelper(app);
                }
                store.main.post(() -> {
                    if (r != FlagWriter.OK) FlagWriter.setRootEnabled(app, false);
                    if (waiting != null) waiting.dismiss();
                    store.changed();
                    if (a.isFinishing() || a.isDestroyed()) return;
                    toggle.setEnabled(true);
                    if (r != FlagWriter.OK) toggle.setChecked(false);
                    if (r == FlagWriter.OK) Notify.say(a, Notify.GENERAL, R.string.settings_root_ready);
                    else rootFailed(a);
                });
            });
        });
        return row;
    }

    private static void rootFailed(AppCompatActivity a) {
        boolean rooted = FlagWriter.rootAvailable(a);
        boolean helper = FlagWriter.mode(a) != FlagWriter.Mode.NONE;
        int message = rooted ? R.string.settings_root_denied : helper ? R.string.settings_root_missing_helper : R.string.settings_root_missing;
        com.google.android.material.dialog.MaterialAlertDialogBuilder b = Ui.alert(a)
                .setTitle(R.string.settings_root_denied_title)
                .setMessage(message)
                .setPositiveButton(R.string.common_ok, null);
        if (!rooted && !helper) b.setNeutralButton(R.string.compat_setup, (d, w) -> setup(a));
        b.show();
    }
}
