package com.voidstrap.android;

import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.view.LayoutInflater;
import android.view.View;
import android.widget.ImageView;
import android.widget.TextView;

import androidx.activity.result.ActivityResultLauncher;
import androidx.activity.result.contract.ActivityResultContracts;
import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.appcompat.app.AlertDialog;

import com.google.android.material.materialswitch.MaterialSwitch;
import com.google.android.material.chip.ChipGroup;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.Consumer;

public final class ModsFragment extends Page {
    static final String[] ARCHIVE_TYPES = {"application/zip", "application/x-zip-compressed", "application/x-rar-compressed", "application/vnd.rar", "application/rar", "application/x-rar", "application/x-7z-compressed", "application/octet-stream"};
    static final int CUSTOMIZE = 0;
    static final int PACKS = 1;
    static final int LIBRARY = 2;
    static final int FILES = 3;
    private static final int[] LABELS = {R.string.mods_tab_customize, R.string.mods_tab_packs, R.string.mods_tab_library, R.string.mods_tab_files};
    private static final String STATE_TAB = "modsTab";
    static final String GAMEBANANA = "https://gamebanana.com/games/2879";

    interface Job {
        String run(Context app, AtomicBoolean cancel) throws IOException;
    }

    private int tab;
    private View[] pages;
    private View chips;
    private ModsFilesTab files;
    private ModsLibraryTab library;
    private ModsCustomizeTab customize;
    private ModsPacksTab packs;
    private TextView statusText;
    private ImageView statusIcon;
    private MaterialSwitch enabled;
    private ChipGroup actions;
    private volatile int statusGeneration;
    private AlertDialog progress;
    private boolean applying;

    private Consumer<Uri> onPick;
    private Consumer<List<Uri>> onPickMany;
    private Consumer<Uri> onSave;
    private String saveMime = "application/octet-stream";
    private ActivityResultLauncher<String[]> pickOne;
    private ActivityResultLauncher<String[]> pickMany;
    private ActivityResultLauncher<String> saveOne;

    public ModsFragment() {
        super(R.layout.fragment_mods);
    }

    @Override
    public void onCreate(@Nullable Bundle saved) {
        super.onCreate(saved);
        pickOne = registerForActivityResult(new ActivityResultContracts.OpenDocument(), uri -> {
            Consumer<Uri> cb = onPick;
            onPick = null;
            if (cb != null && uri != null) cb.accept(uri);
        });
        pickMany = registerForActivityResult(new ActivityResultContracts.OpenMultipleDocuments(), uris -> {
            Consumer<List<Uri>> cb = onPickMany;
            onPickMany = null;
            if (cb != null && uris != null && !uris.isEmpty()) cb.accept(uris);
        });
        saveOne = registerForActivityResult(new ActivityResultContracts.CreateDocument("application/octet-stream") {
            @NonNull
            @Override
            public Intent createIntent(@NonNull Context context, @NonNull String input) {
                return super.createIntent(context, input).setType(saveMime);
            }
        }, uri -> {
            Consumer<Uri> cb = onSave;
            onSave = null;
            if (cb != null && uri != null) cb.accept(uri);
        });
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        statusText = v.findViewById(R.id.mods_status_text);
        statusIcon = v.findViewById(R.id.mods_status_icon);
        enabled = v.findViewById(R.id.mods_enabled);
        actions = v.findViewById(R.id.mods_actions);
        enabled.setChecked(ModEngine.enabled(requireContext()));
        enabled.setOnCheckedChangeListener((b, on) -> {
            ModEngine.setEnabled(requireContext(), on);
            refreshStatus();
        });
        v.findViewById(R.id.mods_status_row).setOnClickListener(x -> enabled.toggle());
        pages = new View[]{v.findViewById(R.id.tab_customize), v.findViewById(R.id.tab_packs), v.findViewById(R.id.tab_library), v.findViewById(R.id.tab_files)};
        customize = new ModsCustomizeTab(this, v);
        packs = new ModsPacksTab(this, pages[PACKS]);
        library = new ModsLibraryTab(this, pages[LIBRARY]);
        files = new ModsFilesTab(this, pages[FILES], saved);
        chips = v.findViewById(R.id.mods_chips);
        tab = saved == null ? CUSTOMIZE : saved.getInt(STATE_TAB, CUSTOMIZE);
        Chips.fill(chips, LABELS, tab, this::showTab);
        showTab(tab);
        Context app = requireContext().getApplicationContext();
        store.work.execute(() -> {
            Mods.sweepStaging(app);
            ModMigration.run(app);
        });
    }

    @Override
    public void onSaveInstanceState(@NonNull Bundle out) {
        super.onSaveInstanceState(out);
        out.putInt(STATE_TAB, tab);
        if (files != null) files.save(out);
    }

    @Override
    public void onStop() {
        if (files != null) files.stop();
        super.onStop();
    }

    @Override
    public void onDestroyView() {
        if (files != null) files.destroy();
        if (packs != null) packs.destroy();
        if (progress != null) closeProgress(progress);
        super.onDestroyView();
    }

    @Override
    protected void refresh() {
        refreshStatus();
        refreshTab();
    }

    @Override
    protected void open(int section) {
        selectTab(section);
    }

    Store store() {
        return store;
    }

    void changed() {
        if (!isAdded() || getView() == null) return;
        refresh();
    }

    private void showTab(int index) {
        tab = index;
        for (int i = 0; i < pages.length; i++) pages[i].setVisibility(i == index ? View.VISIBLE : View.GONE);
        requireView().findViewById(R.id.mods_status).setVisibility(index == CUSTOMIZE || index == LIBRARY ? View.VISIBLE : View.GONE);
        refreshTab();
        publishPresence();
    }

    void publishPresence() {
        String activity;
        if (tab == CUSTOMIZE) activity = "Customizing cursors, sounds and the interface";
        else if (tab == PACKS) activity = "Browsing community mod packs";
        else if (tab == LIBRARY) activity = "Managing installed mods";
        else activity = "Cursors, sounds, overlays, skyboxes";
        AppPresence.set(R.id.nav_mods, "Mods, " + getString(LABELS[tab]), activity);
    }

    void selectTab(int index) {
        Chips.select(chips, index);
    }

    private void refreshTab() {
        switch (tab) {
            case CUSTOMIZE:
                customize.reload();
                break;
            case PACKS:
                packs.refresh();
                break;
            case LIBRARY:
                library.reload();
                break;
            default:
                files.reload();
                break;
        }
    }

    void openManaged(ManagedMods.Record r) {
        files.showFolder(ManagedMods.folder(requireContext(), r.id), r.name);
        selectTab(FILES);
    }

    void pick(String[] types, Consumer<Uri> cb) {
        onPick = cb;
        Ui.launch(host(), pickOne, types);
    }

    void pickMany(String[] types, Consumer<List<Uri>> cb) {
        onPickMany = cb;
        Ui.launch(host(), pickMany, types);
    }

    void save(String name, String mime, Consumer<Uri> cb) {
        onSave = cb;
        saveMime = mime;
        Ui.launch(host(), saveOne, name);
    }

    private void show(AlertDialog dialog) {
        progress = dialog;
        dialog.show();
    }

    private void closeProgress(AlertDialog dialog) {
        if (dialog.isShowing()) dialog.dismiss();
        if (progress == dialog) progress = null;
    }

    void runTask(int message, Job job) {
        Context app = requireContext().getApplicationContext();
        AtomicBoolean cancel = new AtomicBoolean();
        View content = LayoutInflater.from(requireContext()).inflate(R.layout.view_progress, null, false);
        ((TextView) content.findViewById(R.id.progress_text)).setText(message);
        AlertDialog dialog = Ui.alert(requireContext())
                .setView(content)
                .setCancelable(false)
                .setNegativeButton(R.string.common_cancel, (dlg, w) -> cancel.set(true))
                .create();
        show(dialog);
        store.work.execute(() -> {
            String result;
            boolean ok = true;
            try {
                result = job.run(app, cancel);
                if (result != null && !result.isEmpty() && ModEngine.state(app, Targets.selected(app)) == ModEngine.State.NO_ROOT) {
                    result = app.getString(R.string.mods_saved_no_root, result);
                    ok = false;
                }
            } catch (Throwable e) {
                ok = false;
                if (!(e instanceof IOException)) Crash.report("mod task", e);
                result = cancel.get() ? app.getString(R.string.mods_error_cancelled_full) : describe(app, e);
            }
            String text = result;
            String topic = ok ? Notify.MODS : null;
            store.main.post(() -> {
                closeProgress(dialog);
                finished(app, topic, text);
            });
        });
    }

    private void finished(Context app, String topic, CharSequence text) {
        if (isAdded()) {
            if (text != null && text.length() > 0) Notify.say(host(), topic, text);
            changed();
            return;
        }
        Notify.toast(app, topic, text);
        store.changed();
    }

    static String describe(Context c, Throwable e) {
        String m = e.getMessage();
        if (e instanceof ModArchives.Rejected && m != null) return m;
        if (m != null && m.length() > 8 && Character.isUpperCase(m.charAt(0)) && m.indexOf(' ') > 0) return m;
        if (e instanceof java.net.UnknownHostException || e instanceof java.net.SocketTimeoutException || e instanceof java.net.ConnectException)
            return c.getString(R.string.mods_error_network);
        return c.getString(R.string.mods_error_generic);
    }

    void importPack(Uri uri) {
        runTask(R.string.mods_importing, (app, cancel) -> {
            String display = Mods.displayName(app.getContentResolver(), uri);
            String name = display == null ? "Mod" : display.replaceAll("(?i)\\.(zip|rar|7z)$", "");
            File tmp = new File(app.getCacheDir(), "import_" + System.nanoTime());
            try {
                try (InputStream in = app.getContentResolver().openInputStream(uri); OutputStream out = new FileOutputStream(tmp)) {
                    if (in == null) throw new IOException("stream");
                    byte[] buf = new byte[65536];
                    long total = 0;
                    int n;
                    while ((n = in.read(buf)) > 0) {
                        total += n;
                        if (total > ModArchives.MAX_PACKAGE) throw new ModArchives.Rejected(app.getString(R.string.mods_error_package_size));
                        if (cancel.get()) throw new IOException("cancelled");
                        out.write(buf, 0, n);
                    }
                }
                ManagedMods.Record r = ModArchives.installManaged(app, tmp, name, null, cancel);
                try {
                    ModVariants.capture(app, r.id, tmp, cancel);
                } catch (IOException ignored) {
                }
                store.main.post(() -> {
                    if (isAdded()) selectTab(LIBRARY);
                });
                return app.getString(R.string.mods_library_added, r.name);
            } finally {
                tmp.delete();
            }
        });
    }

    private void refreshStatus() {
        if (statusText == null) return;
        int gen = ++statusGeneration;
        Context app = requireContext().getApplicationContext();
        String pkg = Targets.selected(app);
        store.work.execute(() -> {
            if (gen != statusGeneration) return;
            ModEngine.State s = ModEngine.state(app, pkg);
            int count = ModEngine.collect(app).size() + ModAssetCache.wanted(app).size();
            long at = ModEngine.appliedAt(app, pkg);
            boolean rootAvailable = FlagWriter.rootAvailable(app);
            boolean mounted = false;
            File base = ModEngine.baseApk(app, pkg);
            if (base != null) mounted = ModEngine.mountedFor(app, pkg, base.getAbsolutePath());
            boolean isMounted = mounted;
            store.main.post(() -> {
                if (gen != statusGeneration || !isAdded()) return;
                showStatus(s, count, at, rootAvailable, isMounted);
            });
        });
    }

    private void showStatus(ModEngine.State s, int count, long at, boolean rootAvailable, boolean mounted) {
        Context c = requireContext();
        enabled.setOnCheckedChangeListener(null);
        enabled.setChecked(ModEngine.enabled(c));
        enabled.setOnCheckedChangeListener((b, on) -> {
            ModEngine.setEnabled(requireContext(), on);
            refreshStatus();
        });
        int tint = R.color.vs_caution;
        int icon = R.drawable.ic_info;
        CharSequence text;
        boolean canApply = false;
        switch (s) {
            case NOT_INSTALLED:
                text = c.getString(R.string.mods_state_not_installed, c.getString(Targets.nameRes(Targets.selected(c))));
                break;
            case NO_ROOT:
                text = c.getString(rootAvailable ? R.string.mods_state_root_off : R.string.mods_state_no_root);
                break;
            case OFF:
                text = c.getString(R.string.mods_state_off);
                tint = 0;
                break;
            case EMPTY:
                text = c.getString(R.string.mods_state_empty);
                tint = 0;
                break;
            case APPLIED:
                text = c.getResources().getQuantityString(R.plurals.mods_state_applied, count, count, Ui.ago(c, at));
                tint = R.color.vs_success;
                icon = R.drawable.ic_checkmark_circle;
                break;
            default:
                canApply = true;
                text = !ModEngine.enabled(c) || count == 0
                        ? c.getString(R.string.mods_state_pending_remove)
                        : c.getResources().getQuantityString(R.plurals.mods_state_pending, count, count);
                icon = R.drawable.ic_warning;
                break;
        }
        statusText.setText(text);
        statusIcon.setImageResource(icon);
        statusIcon.setImageTintList(android.content.res.ColorStateList.valueOf(tint == 0 ? Ui.attr(c, com.google.android.material.R.attr.colorSecondary) : c.getColor(tint)));
        boolean hasRoot = FlagWriter.rootMode(c) != FlagWriter.Mode.NONE;
        actions.removeAllViews();
        if (hasRoot && canApply) Chips.action(actions, R.drawable.ic_checkmark_circle, R.string.mods_apply_now, this::applyNow);
        if (s == ModEngine.State.NO_ROOT && rootAvailable) Chips.action(actions, R.drawable.ic_shield_checkmark, R.string.mods_use_root, this::useRoot);
        if (hasRoot && mounted) Chips.action(actions, R.drawable.ic_arrow_sync, R.string.mods_restore, this::restore);
        actions.setVisibility(actions.getChildCount() == 0 ? View.GONE : View.VISIBLE);
        LiveTranslator.translateTree(actions);
    }

    private void applyNow() {
        if (applying) return;
        Context app = requireContext().getApplicationContext();
        String pkg = Targets.selected(app);
        AtomicBoolean cancel = new AtomicBoolean();
        View content = LayoutInflater.from(requireContext()).inflate(R.layout.view_progress, null, false);
        TextView label = content.findViewById(R.id.progress_text);
        label.setText(R.string.mods_apply_preparing);
        AlertDialog dialog = Ui.alert(requireContext())
                .setView(content)
                .setCancelable(false)
                .setNegativeButton(R.string.common_cancel, (dlg, w) -> cancel.set(true))
                .create();
        show(dialog);
        applying = true;
        store.work.execute(() -> {
            ModEngine.Result r = Crash.call("mods apply", () -> {
                Helper.ensureRunning(app);
                return ModEngine.apply(app, pkg, false, cancel, stage -> store.main.post(() -> {
                    if (dialog.isShowing()) label.setText(stage == 0 ? R.string.mods_apply_preparing : stage == 1 ? R.string.mods_apply_building : R.string.mods_apply_mounting);
                }));
            }, ModEngine.Result.FAILED);
            store.main.post(() -> {
                applying = false;
                closeProgress(dialog);
                finished(app, ModEngine.ok(r) ? Notify.MODS : null, app.getString(resultMessage(r)));
            });
        });
    }

    private int resultMessage(ModEngine.Result r) {
        switch (r) {
            case APPLIED:
                return R.string.mods_result_applied;
            case UNCHANGED:
                return R.string.mods_result_unchanged;
            case REMOVED:
                return R.string.mods_result_removed;
            case NO_ROOT:
                return R.string.mods_result_no_root;
            case NOT_INSTALLED:
                return R.string.launch_not_installed;
            case NO_SPACE:
                return R.string.mods_error_space_full;
            case CANCELLED:
                return R.string.mods_error_cancelled_full;
            default:
                return R.string.mods_result_failed;
        }
    }

    private void restore() {
        if (applying) return;
        Context app = requireContext().getApplicationContext();
        String pkg = Targets.selected(app);
        applying = true;
        store.work.execute(() -> {
            ModEngine.Result r = Crash.call("mods removal", () -> {
                Helper.ensureRunning(app);
                return ModEngine.remove(app, pkg, false);
            }, ModEngine.Result.FAILED);
            store.main.post(() -> {
                applying = false;
                finished(app, ModEngine.ok(r) ? Notify.MODS : null, app.getString(resultMessage(r)));
            });
        });
    }

    private void useRoot() {
        if (applying) return;
        Context app = requireContext().getApplicationContext();
        applying = true;
        store.work.execute(() -> {
            int r = Crash.call("root test", () -> {
                int tested = FlagWriter.testRoot();
                if (tested == FlagWriter.OK) {
                    FlagWriter.setRootEnabled(app, true);
                    Helper.keepRootHelper(app);
                }
                return tested;
            }, FlagWriter.DENIED);
            store.main.post(() -> {
                applying = false;
                if (r != FlagWriter.OK) FlagWriter.setRootEnabled(app, false);
                store.changed();
                if (!isAdded()) return;
                Notify.say(host(), r == FlagWriter.OK ? Notify.MODS : null, r == FlagWriter.OK ? R.string.settings_root_ready : R.string.settings_root_denied);
            });
        });
    }
}
