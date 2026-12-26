package com.voidstrap.android;

import android.app.ActivityManager;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.TextView;

import androidx.activity.result.ActivityResultLauncher;
import androidx.activity.result.contract.ActivityResultContracts;
import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.core.app.NotificationManagerCompat;

import com.google.android.material.materialswitch.MaterialSwitch;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

public final class SettingsFragment extends Page {
    static final int APPEARANCE = 0;
    static final int NOTIFICATIONS = 1;
    static final int ROBLOX = 2;
    static final int BACKUP = 3;
    static final int ABOUT = 4;

    private static final int LIST = -1;
    private static final String STATE_SECTION = "settingsSection";
    private static final int[] TITLES = {R.string.settings_appearance, R.string.settings_notifications, R.string.settings_roblox, R.string.settings_backup, R.string.settings_about};

    private ScrollPane scroll;
    private LinearLayout body;
    private int section = LIST;
    private int listScroll;
    private View target;
    private Row access;

    private boolean diagnosing;
    private ActivityResultLauncher<String> exportLauncher;
    private ActivityResultLauncher<String[]> importLauncher;
    private ActivityResultLauncher<String> notifyPermission;
    private ActivityResultLauncher<String[]> fontLauncher;
    private ActivityResultLauncher<String[]> updateLauncher;
    private ActivityResultLauncher<androidx.activity.result.PickVisualMediaRequest> backgroundLauncher;
    private LinearLayout appearance;
    private final List<MaterialSwitch> notifySwitches = new ArrayList<>();
    private TextView notifyStatus;
    private View trackingOff;
    private Row updateRow;

    public SettingsFragment() {
        super(R.layout.fragment_settings);
    }

    @Override
    public void onCreate(@Nullable Bundle saved) {
        super.onCreate(saved);
        exportLauncher = registerForActivityResult(new ActivityResultContracts.CreateDocument("application/json"), this::onExport);
        importLauncher = registerForActivityResult(new ActivityResultContracts.OpenDocument(), this::onImport);
        fontLauncher = registerForActivityResult(new ActivityResultContracts.OpenDocument(), this::onFont);
        backgroundLauncher = registerForActivityResult(new ActivityResultContracts.PickVisualMedia(), this::onBackground);
        updateLauncher = registerForActivityResult(new ActivityResultContracts.OpenDocument(), uri -> {
            if (uri != null && isAdded()) Updater.openLocal(host(), uri);
        });
        notifyPermission = registerForActivityResult(new ActivityResultContracts.RequestPermission(), granted -> {
            if (!isAdded()) return;
            bindNotifications();
            com.google.android.material.snackbar.Snackbar bar = granted ? null : Ui.make(host(), getString(R.string.integrations_notify_blocked));
            if (bar != null) bar.setAction(R.string.notify_open, x -> openNotificationSettings()).show();
        });
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        scroll = v.findViewById(R.id.settings_scroll);
        body = v.findViewById(R.id.settings_body);
        if (saved != null) section = saved.getInt(STATE_SECTION, LIST);
        build();
    }

    @Override
    public void onSaveInstanceState(@NonNull Bundle out) {
        super.onSaveInstanceState(out);
        out.putInt(STATE_SECTION, section);
    }

    @Override
    protected CharSequence title() {
        return section == LIST ? null : getString(TITLES[section]);
    }

    @Override
    protected boolean back() {
        if (section == LIST) return false;
        show(LIST);
        return true;
    }

    @Override
    protected void open(int section) {
        show(section);
    }

    private void show(int next) {
        if (section == LIST) listScroll = scroll.getScrollY();
        section = next;
        build();
        LiveTranslator.translateTree(body);
        scroll.post(() -> scroll.scrollTo(0, next == LIST ? listScroll : 0));
        ((MainActivity) host()).pageChanged();
    }

    private void build() {
        target = null;
        access = null;
        appearance = null;
        notifyStatus = null;
        updateRow = null;
        body.removeAllViews();
        switch (section) {
            case APPEARANCE:
                appearance = SettingRows.card(body);
                buildAppearance();
                break;
            case NOTIFICATIONS:
                notifications(body);
                break;
            case ROBLOX:
                roblox();
                break;
            case BACKUP:
                backup();
                break;
            case ABOUT:
                about();
                break;
            default:
                list();
                break;
        }
        bind();
    }

    private void list() {
        MainActivity main = (MainActivity) host();
        LinearLayout roblox = SettingRows.card(body);
        target = getLayoutInflater().inflate(R.layout.view_target_button, roblox, false);
        target.setOnClickListener(x -> Actions.targetSheet(host()));
        roblox.addView(target);
        access = Row.inflate(roblox);
        roblox.addView(access.view);

        LinearLayout play = SettingRows.section(body, getString(R.string.settings_play));
        if (SmartJoin.available()) row(play, R.drawable.ic_globe, SmartJoin.title(requireContext()), getString(SmartJoin.openBody()), () -> main.go(R.id.nav_smart));
        row(play, R.drawable.ic_chat, R.string.settings_activity, R.string.integrations_open_body, () -> main.go(R.id.nav_integrations));
        section(play, R.drawable.ic_wrench_screwdriver, ROBLOX, R.string.settings_roblox_body);

        LinearLayout app = SettingRows.section(body, getString(R.string.settings_app));
        section(app, R.drawable.ic_paint_brush, APPEARANCE, R.string.settings_appearance_body);
        section(app, R.drawable.ic_alert, NOTIFICATIONS, R.string.settings_notifications_body);
        section(app, R.drawable.ic_archive, BACKUP, R.string.settings_backup_short);
        section(app, R.drawable.ic_info, ABOUT, R.string.settings_about_body);
    }

    private void section(LinearLayout parent, int icon, int id, int detail) {
        row(parent, icon, TITLES[id], detail, () -> show(id));
    }

    private void roblox() {
        LinearLayout rows = SettingRows.card(body);
        access = Row.inflate(rows);
        rows.addView(access.view);
        SettingRows.icon(FlagSync.rootRow(rows, host()), R.drawable.ic_wrench_screwdriver);
        row(rows, R.drawable.ic_history, R.string.settings_clear_history, R.string.settings_clear_history_body, () ->
                Ui.alert(requireContext())
                        .setTitle(R.string.history_clear_title)
                        .setMessage(R.string.history_clear_body)
                        .setPositiveButton(R.string.common_clear, (d, w) -> {
                            store.clearHistory();
                            Notify.say(host(), Notify.GENERAL, R.string.history_cleared);
                        })
                        .setNegativeButton(R.string.common_cancel, null)
                        .show());
    }

    private void backup() {
        LinearLayout rows = SettingRows.card(body);
        caption(rows, R.string.settings_backup_body);
        row(rows, R.drawable.ic_share, getString(R.string.settings_backup_export), null, () -> Ui.launch(host(), exportLauncher, "voidstrap-android-backup.json"));
        row(rows, R.drawable.ic_arrow_import, getString(R.string.settings_backup_import), null, () -> Ui.launch(host(), importLauncher, new String[]{"application/json", "text/plain", "application/octet-stream"}));
    }

    private void about() {
        body.addView(getLayoutInflater().inflate(R.layout.view_about, body, false));
        ((TextView) body.findViewById(R.id.version)).setText(getString(R.string.settings_version, BuildConfig.VERSION_NAME, getString(BuildConfig.DIRECT_UPDATES ? R.string.edition_direct : R.string.edition_play)));
        LinearLayout updates = SettingRows.section(body, getString(R.string.settings_updates_title));
        buildUpdates(updates);
        if (BuildConfig.DIRECT_UPDATES) {
            row(updates, R.drawable.ic_arrow_import, R.string.update_local, R.string.update_local_body,
                    () -> Ui.launch(host(), updateLauncher, new String[]{"application/vnd.android.package-archive", "application/x-android-package-archive", "application/octet-stream"}));
            row(updates, R.drawable.ic_globe, R.string.settings_releases, R.string.settings_updates_body, () -> Ui.openWeb(requireContext(), getString(R.string.url_releases)));
        }
        LinearLayout help = SettingRows.section(body, getString(R.string.settings_help));
        row(help, R.drawable.ic_bug, R.string.settings_diagnostics, R.string.settings_diagnostics_body, this::showDiagnostics);
        row(help, R.drawable.ic_globe, R.string.settings_website, R.string.settings_website_body, () -> Ui.openWeb(requireContext(), getString(R.string.url_website)));
        row(help, R.drawable.ic_shield_checkmark, R.string.settings_privacy, R.string.settings_privacy_body, () -> Ui.openWeb(requireContext(), getString(R.string.url_privacy)));
        row(help, R.drawable.ic_document, R.string.settings_licenses, R.string.settings_licenses_body, this::showLicenses);
    }

    private void row(LinearLayout parent, int icon, int title, int detail, Runnable r) {
        row(parent, icon, getString(title), getString(detail), r);
    }

    private void row(LinearLayout parent, int icon, String title, String detail, Runnable r) {
        Row row = Row.inflate(parent);
        row.set(icon, title, detail);
        row.detail.setMaxLines(3);
        row.chevron.setVisibility(View.VISIBLE);
        row.view.setOnClickListener(x -> r.run());
        parent.addView(row.view);
    }

    private void rebuildAppearance() {
        if (getView() == null || appearance == null) return;
        appearance.removeAllViews();
        buildAppearance();
        LiveTranslator.translateTree(appearance);
    }

    private void buildAppearance() {
        SettingRows.appearance(appearance, requireActivity(), R.id.nav_settings);
        String[] names = getResources().getStringArray(R.array.settings_fonts);
        CharSequence[] labels = new CharSequence[names.length];
        for (int i = 0; i < names.length; i++) {
            String family = AppFont.FAMILIES[i].isEmpty() ? "sans-serif" : AppFont.FAMILIES[i];
            android.text.SpannableString label = new android.text.SpannableString(names[i]);
            if (!AppFont.CUSTOM.equals(family)) label.setSpan(new android.text.style.TypefaceSpan(family), 0, label.length(), android.text.Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            labels[i] = label;
        }
        SettingRows.choice(appearance, getString(R.string.settings_font), getString(R.string.settings_font_body), labels, AppFont.index(store), i -> {
            if (AppFont.CUSTOM.equals(AppFont.FAMILIES[i])) {
                Ui.launch(host(), fontLauncher, AppFont.TYPES);
                return;
            }
            store.putSetting(AppFont.SETTING, AppFont.FAMILIES[i]);
            ThemeFade.restart(requireActivity(), R.id.nav_settings);
        });
        buildBackground();
        MaterialSwitch voidRpc = new MaterialSwitch(requireContext());
        voidRpc.setChecked(AppPresence.enabled(store));
        voidRpc.setContentDescription(getString(R.string.settings_void_rpc));
        SettingRows.row(appearance, getString(R.string.settings_void_rpc), getString(R.string.settings_void_rpc_body), voidRpc).setOnClickListener(x -> voidRpc.toggle());
        voidRpc.setOnCheckedChangeListener((b, on) -> store.putSetting(AppPresence.SETTING, on ? "1" : "0"));
    }

    private void buildBackground() {
        boolean on = AppBackground.enabled(requireContext());
        CharSequence[] labels = {getString(R.string.settings_background_none), getString(R.string.settings_background_custom)};
        SettingRows.choice(appearance, getString(R.string.settings_background), getString(R.string.settings_background_body), labels, on ? 1 : 0, i -> {
            if (i == 1) {
                pickBackground();
                return;
            }
            store.putSetting(AppBackground.SETTING, "");
            AppBackground.remove(requireContext());
            AppBackground.apply(requireActivity());
            rebuildAppearance();
        });
        if (!on) return;
        SettingRows.row(appearance, getString(R.string.settings_background_change), getString(R.string.settings_background_change_body), null).setOnClickListener(x -> pickBackground());
        com.google.android.material.slider.Slider dim = new com.google.android.material.slider.Slider(requireContext());
        dim.setValueFrom(0f);
        dim.setValueTo(90f);
        dim.setStepSize(5f);
        dim.setValue(Math.round(AppBackground.dim(requireContext()) / 5f) * 5f);
        dim.setLabelFormatter(value -> Math.round(value) + "%");
        dim.setContentDescription(getString(R.string.settings_background_dim));
        dim.setMinimumWidth(Ui.dp(requireContext(), 200));
        dim.addOnChangeListener((slider, value, fromUser) -> {
            if (fromUser) AppBackground.setDim(requireActivity(), Math.round(value));
        });
        dim.addOnSliderTouchListener(new com.google.android.material.slider.Slider.OnSliderTouchListener() {
            @Override
            public void onStartTrackingTouch(@NonNull com.google.android.material.slider.Slider slider) {
            }

            @Override
            public void onStopTrackingTouch(@NonNull com.google.android.material.slider.Slider slider) {
                store.putSetting(AppBackground.DIM, String.valueOf(Math.round(slider.getValue())));
            }
        });
        SettingRows.row(appearance, getString(R.string.settings_background_dim), getString(R.string.settings_background_dim_body), dim);
    }

    private void pickBackground() {
        Ui.launch(host(), backgroundLauncher, new androidx.activity.result.PickVisualMediaRequest.Builder()
                .setMediaType(ActivityResultContracts.PickVisualMedia.ImageOnly.INSTANCE)
                .build());
    }

    private void onBackground(Uri uri) {
        if (uri == null) {
            rebuildAppearance();
            return;
        }
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            boolean ok = AppBackground.install(app, uri);
            store.main.post(() -> {
                if (!isAdded() || getView() == null) return;
                if (ok) store.putSetting(AppBackground.SETTING, AppBackground.CUSTOM);
                else Ui.say(host(), R.string.settings_background_invalid);
                AppBackground.apply(requireActivity());
                rebuildAppearance();
            });
        });
    }

    private void onFont(Uri uri) {
        if (uri == null) {
            rebuildAppearance();
            return;
        }
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            boolean ok = AppFont.install(app, uri);
            store.main.post(() -> {
                if (!isAdded() || getView() == null) return;
                if (!ok) {
                    rebuildAppearance();
                    Ui.say(host(), R.string.settings_font_invalid);
                    return;
                }
                AppFont.reload();
                store.putSetting(AppFont.SETTING, AppFont.CUSTOM);
                ThemeFade.restart(requireActivity(), R.id.nav_settings);
            });
        });
    }

    private void notifications(LinearLayout root) {
        Context c = requireContext();
        notifySwitches.clear();
        LinearLayout system = SettingRows.section(root, getString(R.string.notify_system));
        LinearLayout allow = SettingRows.row(system, getString(R.string.notify_allow), getString(R.string.notify_blocked), null);
        notifyStatus = (TextView) ((LinearLayout) allow.getChildAt(0)).getChildAt(1);
        allow.setOnClickListener(x -> {
            if (Build.VERSION.SDK_INT >= 33 && !NotificationManagerCompat.from(c).areNotificationsEnabled()) notifyPermission.launch(android.Manifest.permission.POST_NOTIFICATIONS);
            else openNotificationSettings();
        });
        SettingRows.row(system, getString(R.string.notify_channels), getString(R.string.notify_channels_body), null).setOnClickListener(x -> openNotificationSettings());
        trackingOff = caption(system, R.string.notify_tracking_off);
        notifySwitch(system, getString(R.string.integrations_notify), getString(R.string.integrations_notify_body), Integrations.NOTIFY);
        notifySwitch(system, getString(R.string.notify_location), getString(R.string.notify_location_body), Integrations.LOCATION);
        notifySwitch(system, getString(R.string.notify_popup), getString(R.string.notify_popup_body), Notify.POPUP);
        SettingRows.choice(system, getString(R.string.notify_join_time), null, getResources().getStringArray(R.array.notify_join_times), Notify.index(store, Notify.JOIN_TIME, Notify.JOIN_TIMES.length, 0), i -> store.putSetting(Notify.JOIN_TIME, String.valueOf(i)));
        String alerts = SmartJoin.alertsTitle(c);
        if (alerts != null) notifySwitch(system, alerts, SmartJoin.alertsBody(c), Notify.SMART_ALERTS);
        notifySwitch(system, getString(R.string.notify_track_game), getString(R.string.notify_track_game_body), Notify.TRACK_GAME);

        LinearLayout inApp = SettingRows.section(root, getString(R.string.notify_in_app));
        caption(inApp, R.string.notify_in_app_body);
        SettingRows.choice(inApp, getString(R.string.notify_length), null, getResources().getStringArray(R.array.notify_lengths), Notify.index(store, Notify.LENGTH, Notify.LENGTHS.length, Notify.DEFAULT_LENGTH), i -> store.putSetting(Notify.LENGTH, String.valueOf(i)));
        notifySwitch(inApp, getString(R.string.notify_launch), getString(R.string.notify_launch_body), Notify.LAUNCH);
        if (SmartJoin.available()) notifySwitch(inApp, getString(R.string.notify_smart, SmartJoin.title(c)), getString(R.string.notify_smart_body), Notify.SMART);
        notifySwitch(inApp, getString(R.string.notify_flags), getString(R.string.notify_flags_body), Notify.FLAGS);
        notifySwitch(inApp, getString(R.string.notify_mods), getString(R.string.notify_mods_body), Notify.MODS);
        notifySwitch(inApp, getString(R.string.notify_library), getString(R.string.notify_library_body), Notify.LIBRARY);
        notifySwitch(inApp, getString(R.string.notify_shortcuts), getString(R.string.notify_shortcuts_body), Notify.SHORTCUTS);
        notifySwitch(inApp, getString(R.string.notify_copy), getString(R.string.notify_copy_body), Notify.COPY);
        notifySwitch(inApp, getString(R.string.notify_general), getString(R.string.notify_general_body), Notify.GENERAL);
    }

    private TextView caption(LinearLayout parent, int text) {
        Context c = parent.getContext();
        TextView t = new TextView(c);
        t.setTextAppearance(R.style.TextAppearance_Voidstrap_Caption);
        t.setText(text);
        t.setPadding(Ui.dp(c, 16), Ui.dp(c, 8), Ui.dp(c, 16), Ui.dp(c, 4));
        parent.addView(t);
        return t;
    }

    private void notifySwitch(LinearLayout parent, String title, String body, String key) {
        MaterialSwitch toggle = new MaterialSwitch(requireContext());
        toggle.setChecked(Notify.on(store, key));
        toggle.setContentDescription(title);
        toggle.setTag(key);
        SettingRows.row(parent, title, body, toggle).setOnClickListener(x -> toggle.toggle());
        toggle.setOnCheckedChangeListener((b, on) -> {
            if (Notify.on(store, key) == on) return;
            Notify.set(store, key, on);
            if (on && Integrations.NOTIFY.equals(key) && Build.VERSION.SDK_INT >= 33 && !NotificationManagerCompat.from(requireContext()).areNotificationsEnabled()) notifyPermission.launch(android.Manifest.permission.POST_NOTIFICATIONS);
        });
        notifySwitches.add(toggle);
    }

    private void openNotificationSettings() {
        Notify.openSettings(host());
    }

    private void bindNotifications() {
        if (notifyStatus == null) return;
        notifyStatus.setText(NotificationManagerCompat.from(requireContext()).areNotificationsEnabled() ? R.string.notify_allowed : R.string.notify_blocked);
        trackingOff.setVisibility(Integrations.on(store, Integrations.TRACKING) ? View.GONE : View.VISIBLE);
        for (MaterialSwitch s : notifySwitches) {
            boolean on = Notify.on(store, (String) s.getTag());
            if (s.isChecked() != on) s.setChecked(on);
        }
    }

    @Override
    protected void refresh() {
        bind();
    }

    private void bind() {
        if (target != null) Actions.bindTarget(target, true);
        if (access != null) FlagSync.bindAccess(host(), access);
        bindNotifications();
        bindUpdate();
    }

    private void buildUpdates(LinearLayout about) {
        updateRow = Row.inflate(about);
        updateRow.chevron.setVisibility(View.VISIBLE);
        updateRow.view.setOnClickListener(x -> onUpdateRow());
        about.addView(updateRow.view);
        MaterialSwitch auto = new MaterialSwitch(requireContext());
        auto.setChecked(Updater.autoOn(store));
        auto.setContentDescription(getString(BuildConfig.DIRECT_UPDATES ? R.string.update_auto_direct : R.string.update_auto));
        LinearLayout autoRow = SettingRows.row(about, getString(BuildConfig.DIRECT_UPDATES ? R.string.update_auto_direct : R.string.update_auto),
                getString(BuildConfig.DIRECT_UPDATES ? R.string.update_auto_direct_body : R.string.update_auto_body), auto);
        SettingRows.icon(autoRow, R.drawable.ic_arrow_download);
        autoRow.setOnClickListener(x -> auto.toggle());
        auto.setOnCheckedChangeListener((b, on) -> {
            if (Updater.autoOn(store) == on) return;
            Updater.setAuto(requireContext(), on);
            if (on) Updater.auto(host());
        });
        bindUpdate();
    }

    private void onUpdateRow() {
        Updater.State s = Updater.state();
        if (s == Updater.State.CHECKING || s == Updater.State.DOWNLOADING || s == Updater.State.INSTALLING) return;
        if (Updater.available() != null) Updater.start(host());
        else Updater.check(host(), true);
    }

    private void bindUpdate() {
        if (updateRow == null || !isAdded()) return;
        Context c = requireContext();
        Updater.State s = Updater.state();
        Updater.Release r = Updater.available();
        String title;
        String detail;
        if (s == Updater.State.CHECKING) {
            title = Updater.problem().isEmpty() ? getString(R.string.update_checking) : Updater.problem();
            detail = Updater.channel(c);
        } else if (s == Updater.State.DOWNLOADING) {
            title = getString(R.string.update_downloading, Updater.progress());
            detail = r == null ? Updater.channel(c) : r.version;
        } else if (s == Updater.State.INSTALLING) {
            title = getString(R.string.update_installing);
            detail = r == null ? Updater.channel(c) : r.version;
        } else if (s == Updater.State.READY) {
            title = getString(BuildConfig.DIRECT_UPDATES ? R.string.update_ready_to_install : R.string.update_restart);
            detail = Updater.problem().isEmpty() ? (r == null ? Updater.channel(c) : r.version) : Updater.problem();
        } else if (r != null) {
            title = getString(R.string.update_ready_title, r.version);
            detail = getString(R.string.update_ready_body, Updater.sizeText(c, r.size), Updater.channel(c));
        } else if (s == Updater.State.FAILED) {
            title = getString(R.string.update_check);
            detail = getString(R.string.update_failed, Updater.problem());
        } else {
            title = getString(R.string.update_check);
            detail = lastChecked(c);
        }
        updateRow.set(R.drawable.ic_arrow_sync, title, detail);
    }

    private String lastChecked(Context c) {
        long at = 0;
        try {
            at = Long.parseLong(store.setting(Updater.CHECKED_AT, "0"));
        } catch (NumberFormatException ignored) {
        }
        if (Updater.state() == Updater.State.UP_TO_DATE) return getString(R.string.update_current, Updater.installedVersion());
        if (at <= 0) return getString(R.string.update_never_checked, Updater.installedVersion());
        return getString(R.string.update_checked_ago, Updater.installedVersion(), Ui.ago(c, at));
    }

    private static String diagnostics(Context c, Store store, android.content.res.Configuration screen, String profile, String counts, String launch) {
        StringBuilder sb = new StringBuilder();
        sb.append("Voidstrap for Android ").append(BuildConfig.VERSION_NAME).append(" (").append(BuildConfig.VERSION_CODE).append(") ")
                .append(BuildConfig.FLAVOR).append(' ').append(BuildConfig.BUILD_TYPE).append('\n');
        sb.append("Android ").append(Build.VERSION.RELEASE).append(" API ").append(Build.VERSION.SDK_INT).append('\n');
        sb.append("Device ").append(Build.MANUFACTURER).append(' ').append(Build.MODEL).append('\n');
        sb.append("ABIs ").append(String.join(", ", Build.SUPPORTED_ABIS)).append('\n');
        ActivityManager am = (ActivityManager) c.getSystemService(Context.ACTIVITY_SERVICE);
        sb.append("Low RAM ").append(am != null && am.isLowRamDevice()).append('\n');
        sb.append("Screen ").append(screen.screenWidthDp).append('x').append(screen.screenHeightDp).append(" dp\n");
        sb.append("Locale ").append(Locale.getDefault().toLanguageTag()).append('\n');
        sb.append("Selected target ").append(Targets.selected(c)).append('\n');
        for (String p : Targets.ALL) {
            Targets.State s = Targets.resolve(c, p);
            sb.append("  ").append(p).append(": ");
            if (!s.installed) sb.append("not installed");
            else sb.append(s.versionName).append(" (").append(s.versionCode).append(")").append(s.enabled ? "" : " disabled").append(s.launchable ? "" : " no launcher");
            sb.append('\n');
        }
        sb.append("Helper uid ").append(Helper.uidNow()).append(", USB debugging ").append(android.provider.Settings.Global.getInt(c.getContentResolver(), android.provider.Settings.Global.ADB_ENABLED, 0) == 1).append('\n');
        sb.append("Root ").append(FlagWriter.rootAvailable(c)).append(", use root ").append(FlagWriter.rootEnabled(c)).append(", flag mode ").append(FlagWriter.mode(c)).append('\n');
        java.io.File flagFile = new java.io.File(FlagWriter.PATH);
        sb.append("Flags file ").append(flagFile.exists() ? flagFile.length() + " bytes, readable " + flagFile.canRead() + ", matches profile " + FlagWriter.readable(profile) : "absent").append('\n');
        android.hardware.display.DisplayManager dm = c.getSystemService(android.hardware.display.DisplayManager.class);
        android.view.Display disp = dm == null ? null : dm.getDisplay(android.view.Display.DEFAULT_DISPLAY);
        sb.append("Display refresh ").append(disp == null ? 0 : disp.getRefreshRate()).append(" Hz, max ").append(FlagWriter.maxRefresh(c)).append(" Hz\n");
        sb.append(counts);
        sb.append("Workspace items ").append(Mods.count(Mods.root(c))).append(", My Mods ").append(ManagedMods.load(c).size()).append('\n');
        String target = Targets.selected(c);
        java.io.File base = ModEngine.baseApk(c, target);
        sb.append("Mods ").append(ModEngine.enabled(c) ? "on" : "off").append(", loaded ").append(base != null && ModEngine.mountedFor(c, target, base.getAbsolutePath())).append(", files ").append(ModEngine.collect(c).size()).append(", root mode ").append(FlagWriter.rootMode(c)).append('\n');
        sb.append(launch);
        sb.append("Updates ").append(Updater.autoOn(store) ? "automatic" : "manual").append(" via ").append(Updater.channel(c))
                .append(", state ").append(Updater.state());
        Updater.Release pending = Updater.available();
        if (pending != null) sb.append(", offered ").append(pending.version);
        if (!Updater.problem().isEmpty()) sb.append(", last problem ").append(Updater.problem());
        sb.append('\n');
        sb.append("Mod activity\n").append(ModLog.dump());
        return sb.toString();
    }

    private void showDiagnostics() {
        if (diagnosing) return;
        diagnosing = true;
        Context app = requireContext().getApplicationContext();
        android.content.res.Configuration screen = new android.content.res.Configuration(getResources().getConfiguration());
        String profile = store.flags.active().valuesJson().toString();
        String counts = "Pinned games " + store.library.size() + "\nFlag profiles " + store.flags.profiles.size() + ", active entries " + store.flags.active().values.size() + "\n";
        Store.Launch last = store.history.isEmpty() ? null : store.history.get(0);
        String launch = last == null ? "" : "Last launch " + last.result + " via " + last.target + " " + Ui.ago(app, last.time) + "\n";
        store.work.execute(() -> {
            String report = Crash.call("diagnostics", () -> diagnostics(app, store, screen, profile, counts, launch), "");
            store.main.post(() -> {
                diagnosing = false;
                if (isAdded() && !report.isEmpty()) showReport(report);
            });
        });
    }

    private void showReport(String report) {
        LinearLayout box = new LinearLayout(requireContext());
        box.setOrientation(LinearLayout.VERTICAL);
        TextView t = new TextView(requireContext());
        t.setTextAppearance(R.style.TextAppearance_Voidstrap_Mono);
        t.setTextIsSelectable(true);
        t.setText(report);
        box.addView(t);
        TextView note = new TextView(requireContext());
        note.setTextAppearance(R.style.TextAppearance_Voidstrap_Tertiary);
        note.setText(R.string.diagnostics_note);
        note.setPadding(0, Ui.dp(requireContext(), 12), 0, 0);
        box.addView(note);
        com.google.android.material.button.MaterialButton copy = new com.google.android.material.button.MaterialButton(requireContext(), null, com.google.android.material.R.attr.materialButtonOutlinedStyle);
        copy.setText(R.string.common_copy);
        copy.setIconResource(R.drawable.ic_copy);
        copy.setOnClickListener(x -> {
            Ui.copy(requireContext(), getString(R.string.settings_diagnostics), report);
            Notify.say(host(), Notify.COPY, R.string.diagnostics_copied);
        });
        com.google.android.material.button.MaterialButton share = new com.google.android.material.button.MaterialButton(requireContext(), null, com.google.android.material.R.attr.materialButtonOutlinedStyle);
        share.setText(R.string.common_share);
        share.setIconResource(R.drawable.ic_share);
        share.setOnClickListener(x -> startActivity(Intent.createChooser(new Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, report), getString(R.string.common_share))));
        LinearLayout buttons = new LinearLayout(requireContext());
        buttons.setPadding(0, Ui.dp(requireContext(), 12), 0, 0);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.setMarginEnd(Ui.dp(requireContext(), 8));
        buttons.addView(copy, lp);
        buttons.addView(share);
        box.addView(buttons);
        Ui.surface(host(), R.string.settings_diagnostics, R.string.diagnostics_intro, box).show();
    }

    private void showLicenses() {
        TextView t = new TextView(requireContext());
        t.setTextAppearance(R.style.TextAppearance_Voidstrap_Caption);
        t.setTextIsSelectable(true);
        try (InputStream stream = requireContext().getAssets().open("licenses/THIRD-PARTY-NOTICES.txt")) {
            ByteArrayOutputStream output = new ByteArrayOutputStream();
            byte[] buffer = new byte[8192];
            int length;
            while ((length = stream.read(buffer)) != -1) {
                output.write(buffer, 0, length);
            }
            t.setText(new String(output.toByteArray(), StandardCharsets.UTF_8));
        } catch (IOException exception) {
            t.setText(R.string.licenses_text);
        }
        Ui.surface(host(), R.string.settings_licenses, 0, t).show();
    }

    private void onExport(Uri uri) {
        if (uri == null) return;
        String json;
        try {
            json = store.backup().toString(2);
        } catch (JSONException e) {
            Ui.say(host(), R.string.export_failed);
            return;
        }
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            int error = Ui.writeText(app, uri, json);
            store.main.post(() -> {
                if (isAdded()) Notify.say(host(), error == 0 ? Notify.GENERAL : null, error == 0 ? R.string.backup_exported : error);
            });
        });
    }

    private void onImport(Uri uri) {
        if (uri == null) return;
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            JSONObject parsed = null;
            try (InputStream in = app.getContentResolver().openInputStream(uri)) {
                if (in == null) throw new IOException("stream");
                parsed = new JSONObject(Flags.readBounded(in));
                if (!"voidstrap.android.backup".equals(parsed.optString("format"))) parsed = null;
            } catch (IOException | JSONException | Flags.FormatException | RuntimeException ignored) {
            }
            JSONObject backup = parsed;
            store.main.post(() -> {
                if (!isAdded()) return;
                if (backup == null) {
                    Ui.alert(requireContext()).setTitle(R.string.backup_invalid_title).setMessage(R.string.backup_invalid_body).setPositiveButton(R.string.common_ok, null).show();
                    return;
                }
                int games = backup.optJSONArray("library") == null ? 0 : backup.optJSONArray("library").length();
                JSONObject flags = backup.optJSONObject("flags");
                int profiles = flags == null || flags.optJSONArray("profiles") == null ? 0 : flags.optJSONArray("profiles").length();
                Ui.alert(requireContext())
                        .setTitle(R.string.backup_import_title)
                        .setMessage(getString(R.string.backup_import_body, games, profiles))
                        .setPositiveButton(R.string.common_import, (d, w) -> {
                            try {
                                store.restore(backup);
                                Notify.say(host(), Notify.GENERAL, R.string.backup_imported);
                                ThemeFade.restart(requireActivity(), R.id.nav_settings);
                            } catch (JSONException e) {
                                Ui.say(host(), R.string.backup_invalid_title);
                            }
                        })
                        .setNegativeButton(R.string.common_cancel, null)
                        .show();
            });
        });
    }
}
