package com.voidstrap.android;

import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.view.MenuItem;
import android.view.View;
import android.widget.TextView;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.appcompat.app.AppCompatActivity;
import androidx.core.graphics.Insets;
import androidx.core.view.ViewCompat;
import androidx.core.view.WindowCompat;
import androidx.core.view.WindowInsetsCompat;
import androidx.fragment.app.Fragment;
import androidx.fragment.app.FragmentManager;
import androidx.fragment.app.FragmentTransaction;

import com.google.android.material.bottomnavigation.BottomNavigationView;
import com.google.android.material.button.MaterialButton;
import com.google.android.material.navigation.NavigationBarView;

import java.util.ArrayDeque;

public class MainActivity extends AppCompatActivity {
    public static final String EXTRA_TAB = "tab";
    public static final String EXTRA_PROBLEM = "problem";

    private static final long TRANSLATE_DELAY_MS = 40;
    private static final int[] TABS = {R.id.nav_home, R.id.nav_library, R.id.nav_mods, R.id.nav_flags, R.id.nav_settings, R.id.nav_flag_editor, R.id.nav_integrations, R.id.nav_smart, R.id.nav_month, R.id.nav_search, R.id.nav_game};
    private static final String STATE_TRAIL = "trail";
    private static final String STATE_GAME = "game";

    private Store store;
    private int current = R.id.nav_home;
    private final ArrayDeque<Integer> trail = new ArrayDeque<>();
    private LibraryData.Game game;
    private NavigationBarView nav;
    private static long lastJoinImport;
    private TextView topTitle;
    private View topBack;
    private View topLogo;
    private View topSearch;
    private MaterialButton topTarget;
    private View applyBar;
    private TextView applyText;
    private MaterialButton applyNow;
    private String waiting = "";
    private String dismissed = "";
    private boolean typing;
    private boolean saving;
    private String styled;
    private final Runnable barRefresh = this::updateBar;
    private final Runnable checkPending = this::checkPending;
    private final Runnable translate = this::translate;
    private final android.view.ViewTreeObserver.OnGlobalLayoutListener translateSoon = this::translateSoon;
    private boolean translateQueued;
    private final androidx.activity.result.ActivityResultLauncher<Intent> launchPage = registerForActivityResult(
            new androidx.activity.result.contract.ActivityResultContracts.StartActivityForResult(), r -> onLaunchPage(r.getResultCode()));
    private final Runnable presenceRefresh = AppPresence::update;
    private final androidx.activity.OnBackPressedCallback back = new androidx.activity.OnBackPressedCallback(false) {
        @Override
        public void handleOnBackPressed() {
            goBack();
        }
    };

    @Override
    protected void onCreate(Bundle saved) {
        store = Store.get(this);
        styled = VoidstrapApp.styleKey(store);
        VoidstrapApp.style(this);
        WindowCompat.setDecorFitsSystemWindows(getWindow(), false);
        super.onCreate(saved);
        setContentView(R.layout.activity_main);
        ThemeFade.play(this);
        VoidstrapApp.bars(this);
        if (saved != null) {
            current = saved.getInt(EXTRA_TAB, R.id.nav_home);
            int[] past = saved.getIntArray(STATE_TRAIL);
            if (past != null) for (int id : past) trail.addLast(id);
            String opened = saved.getString(STATE_GAME);
            if (opened != null) game = Crash.call("opened game", () -> LibraryData.Game.from(new org.json.JSONObject(opened)), null);
            if (current == R.id.nav_game && game == null) current = R.id.nav_library;
        }
        nav = findViewById(R.id.nav);
        nav.setOnItemSelectedListener(item -> {
            trail.clear();
            show(item.getItemId());
            return true;
        });
        nav.setOnItemReselectedListener(item -> {
            trail.clear();
            if (current != item.getItemId()) show(item.getItemId());
            else {
                Page page = page();
                if (page != null) page.home();
            }
        });
        setupBars();
        applyInsets();
        AppBackground.apply(this);
        getOnBackPressedDispatcher().addCallback(this, back);
        show(current);
        if (saved == null && (getIntent().getFlags() & Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY) == 0) handle(getIntent());
        if (saved == null && LaunchMenuActivity.due(getIntent())) {
            if (OnboardingActivity.due(this)) startActivity(new Intent(this, OnboardingActivity.class).addFlags(Intent.FLAG_ACTIVITY_NO_ANIMATION));
            else launchPage.launch(new Intent(this, LaunchMenuActivity.class).addFlags(Intent.FLAG_ACTIVITY_NO_ANIMATION));
        }
    }

    @Override
    protected void onRestoreInstanceState(@NonNull Bundle saved) {
        super.onRestoreInstanceState(saved);
        highlight();
    }

    @Override
    public boolean dispatchTouchEvent(android.view.MotionEvent ev) {
        Flyout.track(ev);
        return super.dispatchTouchEvent(ev);
    }

    @Override
    public boolean dispatchGenericMotionEvent(android.view.MotionEvent ev) {
        Flyout.track(ev);
        return super.dispatchGenericMotionEvent(ev);
    }

    @Override
    protected void onNewIntent(@NonNull Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handle(intent);
    }

    private boolean isString(int id) {
        try {
            return "string".equals(getResources().getResourceTypeName(id));
        } catch (android.content.res.Resources.NotFoundException e) {
            return false;
        }
    }

    private void handle(Intent intent) {
        if (intent == null) return;
        if (Updater.selfInstalls() && (Intent.ACTION_VIEW.equals(intent.getAction()) || Intent.ACTION_SEND.equals(intent.getAction()))
                && ("application/vnd.android.package-archive".equals(intent.getType()) || "application/x-android-package-archive".equals(intent.getType()))) {
            Uri uri = Intent.ACTION_VIEW.equals(intent.getAction()) ? intent.getData() : Crash.call("shared apk", () -> androidx.core.content.IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri.class), null);
            intent.setAction(null);
            Updater.openLocal(this, uri);
            return;
        }
        if (Intent.ACTION_SEND.equals(intent.getAction())) {
            CharSequence text = Crash.call("shared text", () -> intent.getCharSequenceExtra(Intent.EXTRA_TEXT), null);
            if (text != null) {
                LibraryFragment.incoming = Store.clip(text.toString().trim(), Deeplink.MAX_INPUT);
                select(R.id.nav_library);
                store.changed();
            }
            intent.setAction(null);
        }
        int tab = Crash.call("intent tab", () -> intent.getIntExtra(EXTRA_TAB, 0), 0);
        if (tab != 0 && java.util.Arrays.stream(TABS).anyMatch(t -> t == tab)) {
            select(tab);
            intent.removeExtra(EXTRA_TAB);
        }
        int problem = Crash.call("intent problem", () -> intent.getIntExtra(EXTRA_PROBLEM, 0), 0);
        if (problem != 0 && isString(problem)) {
            intent.removeExtra(EXTRA_PROBLEM);
            View content = findViewById(R.id.content);
            if (content != null) content.post(() -> Ui.say(this, problem));
        }
    }

    @Override
    protected void onDestroy() {
        if (isFinishing()) AppPresence.hidden();
        super.onDestroy();
    }

    private void onLaunchPage(int code) {
        if (code == LaunchMenuActivity.LAUNCH) {
            Actions.launch(this, null, getString(Targets.nameRes(Targets.selected(this))));
        } else if (code == LaunchMenuActivity.SETTINGS) {
            select(R.id.nav_settings);
        }
    }

    @Override
    protected void onRestart() {
        super.onRestart();
        if (!styled.equals(VoidstrapApp.styleKey(store))) recreate();
    }

    @Override
    protected void onStart() {
        super.onStart();
        store.observe(barRefresh);
        getWindow().getDecorView().getViewTreeObserver().addOnGlobalLayoutListener(translateSoon);
        store.observe(presenceRefresh);
        updateBar();
        pageChanged();
        AppPresence.shown(this, current);
    }

    @Override
    protected void onStop() {
        store.unobserve(barRefresh);
        store.main.removeCallbacks(checkPending);
        getWindow().getDecorView().getViewTreeObserver().removeOnGlobalLayoutListener(translateSoon);
        store.main.removeCallbacks(translate);
        translateQueued = false;
        store.unobserve(presenceRefresh);
        super.onStop();
        if (!isChangingConfigurations() && !isFinishing()) release();
    }

    private void setupBars() {
        topTitle = findViewById(R.id.top_title);
        topBack = findViewById(R.id.top_back);
        topLogo = findViewById(R.id.top_logo);
        topSearch = findViewById(R.id.top_search);
        topTarget = findViewById(R.id.top_target);
        topBack.setOnClickListener(v -> goBack());
        topSearch.setOnClickListener(v -> {
            go(R.id.nav_search);
            if (page() instanceof SearchFragment) ((SearchFragment) page()).focus();
        });
        topTarget.setOnClickListener(v -> Actions.targetSheet(this));
        MaterialButton launch = findViewById(R.id.top_launch);
        launch.setOnClickListener(v -> save(true));
        android.content.res.Configuration cfg = getResources().getConfiguration();
        if (cfg.screenWidthDp / Math.max(1f, cfg.fontScale) < 340) {
            launch.setContentDescription(launch.getText());
            launch.setText(null);
            launch.setIconPadding(0);
        }
        applyBar = findViewById(R.id.apply_bar);
        applyText = findViewById(R.id.apply_text);
        applyNow = findViewById(R.id.apply_now);
        applyNow.setOnClickListener(v -> {
            if (Pending.reachable(this)) save(false);
            else FlagSync.setup(this);
        });
        findViewById(R.id.apply_later).setOnClickListener(v -> {
            dismissed = waiting;
            showApplyBar();
        });
    }

    private void updateBar() {
        String pkg = Targets.selected(this);
        topTarget.setContentDescription(getString(R.string.bar_target_description, getString(Targets.nameRes(pkg)), Actions.status(this, Targets.resolve(this, pkg))));
        store.main.removeCallbacks(checkPending);
        store.main.postDelayed(checkPending, 300);
    }

    private void translateSoon() {
        if (translateQueued || Translator.DEFAULT.equals(Translator.language(store))) return;
        translateQueued = true;
        store.main.postDelayed(translate, TRANSLATE_DELAY_MS);
    }

    private void translate() {
        translateQueued = false;
        LiveTranslator.apply(this);
    }

    private void checkPending() {
        Pending.check(this, state -> {
            if (isFinishing() || isDestroyed()) return;
            waiting = state;
            showApplyBar();
        });
    }

    private void showApplyBar() {
        boolean shown = !waiting.isEmpty() && !waiting.equals(dismissed) && !typing;
        if (shown) {
            boolean reachable = Pending.reachable(this);
            applyText.setText(reachable ? R.string.apply_pending : R.string.apply_access);
            applyNow.setText(reachable ? R.string.apply_now : R.string.apply_setup);
        }
        applyBar.setVisibility(shown ? View.VISIBLE : View.GONE);
    }

    private void save(boolean launch) {
        if (saving) return;
        saving = true;
        store.saveAll(ok -> {
            saving = false;
            if (isFinishing() || isDestroyed()) return;
            if (!ok) {
                Ui.alert(this)
                        .setTitle(R.string.save_failed_title)
                        .setMessage(R.string.save_failed_body)
                        .setPositiveButton(R.string.common_ok, null)
                        .show();
                return;
            }
            if (launch) Actions.launch(this, null, getString(Targets.nameRes(Targets.selected(this))));
            else applySavedChanges();
        });
    }

    private void applySavedChanges() {
        Context app = getApplicationContext();
        String pkg = Targets.selected(app);
        org.json.JSONObject values = store.flags.active().valuesJson();
        int flagCount = values.length();
        String json = values.toString();
        boolean flagsRemoved = FlagWriter.removedFromRoblox(app);
        String renderScale = flagsRemoved ? "" : RenderScale.ratio(app, store.flags.active().values);
        String pendingFlags = Pending.flags(app);
        store.work.execute(() -> {
            String state = Pending.state(app, pendingFlags);
            boolean wantMods = ModEngine.enabled(app) && ModEngine.hasMods(app);
            Helper.ensureRunning(app);
            boolean syncedFlags = false;
            boolean flagsFailed = false;
            int appliedFlagCount = 0;
            if (!flagsRemoved && !FlagWriter.tooLarge(json) && !FlagWriter.readable(json)) {
                FlagWriter.Mode flagMode = FlagWriter.mode(app);
                if (flagMode == FlagWriter.Mode.HELPER || flagMode == FlagWriter.Mode.ROOT) {
                    int fw = flagCount == 0 ? FlagWriter.remove(app, flagMode, false) : FlagWriter.write(flagMode, json);
                    if (fw == FlagWriter.OK && FlagWriter.readable(json)) {
                        syncedFlags = true;
                        appliedFlagCount = flagCount;
                    } else {
                        flagsFailed = true;
                        ModLog.add("save flags failed for " + pkg + ", mode " + flagMode + ", exit " + fw);
                    }
                } else {
                    flagsFailed = true;
                }
            }
            if (RenderScale.sync(app, pkg, renderScale, false) != 0) flagsFailed = true;
            ModEngine.Result modResult = null;
            boolean noRootForMods = false;
            if (FlagWriter.rootMode(app) == FlagWriter.Mode.NONE) {
                if (wantMods) noRootForMods = true;
            } else if (wantMods || ModEngine.state(app, pkg) == ModEngine.State.PENDING) {
                modResult = ModEngine.apply(app, pkg, false, null, null);
            }
            if (!flagsFailed && !noRootForMods && (modResult == null || ModEngine.ok(modResult))) Pending.mark(app, state);
            boolean appliedFlagsFinal = syncedFlags;
            boolean flagsFailedFinal = flagsFailed;
            int flagCountFinal = appliedFlagCount;
            ModEngine.Result modResultFinal = modResult;
            boolean noRootModsFinal = noRootForMods;
            store.main.post(() -> {
                if (isFinishing() || isDestroyed()) return;
                store.changed();
                if (modResultFinal == ModEngine.Result.APPLIED || modResultFinal == ModEngine.Result.REMOVED) {
                    if (appliedFlagsFinal) Notify.say(this, Notify.MODS, R.string.bar_saved_all_applied);
                    else Notify.say(this, Notify.MODS, modsResult(modResultFinal));
                    return;
                }
                if (modResultFinal != null && !ModEngine.ok(modResultFinal)) {
                    Notify.say(this, null, modsResult(modResultFinal));
                    return;
                }
                if (noRootModsFinal) {
                    Ui.say(this, R.string.bar_saved_no_root);
                    return;
                }
                if (flagsFailedFinal) {
                    Ui.say(this, R.string.bar_saved_sync_partial);
                    return;
                }
                if (appliedFlagsFinal) {
                    if (flagCountFinal == 0) Notify.say(this, Notify.FLAGS, R.string.flags_sync_removed);
                    else Notify.say(this, Notify.FLAGS, getResources().getQuantityString(R.plurals.bar_saved_flags_applied, flagCountFinal, flagCountFinal));
                    return;
                }
                Notify.say(this, Notify.GENERAL, R.string.bar_saved);
            });
        });
    }

    private int modsResult(ModEngine.Result r) {
        switch (r) {
            case APPLIED:
                return R.string.bar_saved_mods_applied;
            case UNCHANGED:
                return R.string.bar_saved;
            case REMOVED:
                return R.string.bar_saved_mods_removed;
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

    @Override
    protected void onResume() {
        super.onResume();
        Updater.resumed(this);
        store.changed();
        Crash.run("update resume", () -> Updater.resume(this));
        Crash.run("update check", () -> Updater.auto(this));
        offerPendingLaunch();
        long now = android.os.SystemClock.elapsedRealtime();
        if (now - lastJoinImport > 15_000) {
            lastJoinImport = now;
            android.content.Context app = getApplicationContext();
            store.work.execute(() -> {
                Helper.keepRootHelper(app);
                Crash.run("shizuku helper", () -> ShizukuHelper.keepHelper(app));
                LibraryData.importJoins(app);
            });
        }
    }

    @Override
    protected void onPause() {
        Updater.paused(this);
        super.onPause();
    }

    @Override
    protected void onSaveInstanceState(@NonNull Bundle out) {
        super.onSaveInstanceState(out);
        out.putInt(EXTRA_TAB, current);
        int[] past = new int[trail.size()];
        int i = 0;
        for (int id : trail) past[i++] = id;
        out.putIntArray(STATE_TRAIL, past);
        if (game != null) out.putString(STATE_GAME, game.json().toString());
    }

    @Override
    public void onTrimMemory(int level) {
        super.onTrimMemory(level);
        if (level >= TRIM_MEMORY_UI_HIDDEN) release();
    }

    private void release() {
        releaseHiddenTabs();
        Net.trim();
        store.work.execute(System::gc);
    }

    private void releaseHiddenTabs() {
        FragmentManager fm = getSupportFragmentManager();
        if (fm.isDestroyed()) return;
        FragmentTransaction t = null;
        for (int tab : TABS) {
            Fragment f = fm.findFragmentByTag("tab" + tab);
            if (f == null || !f.isHidden()) continue;
            if (t == null) t = fm.beginTransaction().setReorderingAllowed(true);
            t.remove(f);
        }
        if (t != null) t.commitNowAllowingStateLoss();
    }

    private void offerPendingLaunch() {
        String pending = store.setting("pending", null);
        if (pending == null) return;
        String pkg = Targets.selected(this);
        if (!Targets.resolve(this, pkg).ready()) return;
        Deeplink d = Deeplink.parse(pending);
        String name = store.setting("pendingName", "");
        if (d == null) {
            clearPending();
            return;
        }
        clearPending();
        Actions.launch(this, d, name);
    }

    private void clearPending() {
        store.putSetting("pending", null);
        store.putSetting("pendingName", null);
    }

    public void select(int id) {
        if (nav.getMenu().findItem(id) != null && nav.getSelectedItemId() != id) nav.setSelectedItemId(id);
        else {
            if (top(id)) trail.clear();
            show(id);
        }
    }

    public void go(int id) {
        if (id == current) return;
        trail.remove(id);
        trail.push(current);
        show(id);
    }

    public void open(int id, int section, @Nullable String row) {
        go(id);
        Page page = page();
        if (page != null) page.reveal(section, row);
    }

    void openGame(LibraryData.Game g) {
        game = g;
        go(R.id.nav_game);
        Page page = page();
        if (page instanceof GameFragment) ((GameFragment) page).show(g);
    }

    @Nullable
    LibraryData.Game openedGame() {
        return game;
    }

    private void goBack() {
        Page page = page();
        if (page != null && page.back()) {
            pageChanged();
            return;
        }
        if (!trail.isEmpty()) show(trail.pop());
        else if (!top(current)) show(parent(current));
        else if (current != R.id.nav_home) select(R.id.nav_home);
    }

    @Nullable
    private Page page() {
        Fragment f = getSupportFragmentManager().findFragmentByTag("tab" + current);
        return f instanceof Page ? (Page) f : null;
    }

    public void pageChanged() {
        Page page = page();
        CharSequence title = page == null ? null : page.title();
        boolean home = current == R.id.nav_home;
        topTitle.setText(title != null ? title : getString(name(current)));
        topLogo.setVisibility(home ? View.VISIBLE : View.GONE);
        boolean inner = title != null || !top(current);
        topBack.setVisibility(inner ? View.VISIBLE : View.GONE);
        findViewById(R.id.top_launch).setVisibility(inner ? View.GONE : View.VISIBLE);
        topTarget.setVisibility(inner ? View.GONE : View.VISIBLE);
        topSearch.setVisibility(current == R.id.nav_search ? View.GONE : View.VISIBLE);
        back.setEnabled(title != null || !home || !trail.isEmpty());
        if (topTitle.isAttachedToWindow()) LiveTranslator.translateTree(topTitle);
    }

    private static boolean top(int id) {
        return parent(id) == id;
    }

    private static int parent(int id) {
        if (id == R.id.nav_flag_editor) return R.id.nav_flags;
        if (id == R.id.nav_integrations || id == R.id.nav_smart) return R.id.nav_settings;
        if (id == R.id.nav_month || id == R.id.nav_search) return R.id.nav_home;
        if (id == R.id.nav_game) return R.id.nav_library;
        return id;
    }

    private static int name(int id) {
        if (id == R.id.nav_library) return R.string.nav_library;
        if (id == R.id.nav_mods) return R.string.nav_mods;
        if (id == R.id.nav_flags) return R.string.nav_flags;
        if (id == R.id.nav_settings) return R.string.nav_settings;
        if (id == R.id.nav_flag_editor) return R.string.flags_title;
        if (id == R.id.nav_integrations) return R.string.settings_activity;
        if (id == R.id.nav_smart) return R.string.nav_smart;
        if (id == R.id.nav_month) return R.string.month_title;
        if (id == R.id.nav_search) return R.string.top_search;
        if (id == R.id.nav_game) return R.string.game_page;
        return R.string.app_name;
    }

    private void highlight() {
        MenuItem item = nav.getMenu().findItem(parent(current));
        if (item != null) item.setChecked(true);
    }

    private void show(int id) {
        FragmentManager fm = getSupportFragmentManager();
        FragmentTransaction t = fm.beginTransaction().setReorderingAllowed(true);
        for (int tab : TABS) {
            String tag = "tab" + tab;
            Fragment f = fm.findFragmentByTag(tag);
            if (tab == id) {
                if (f == null) t.add(R.id.content, create(tab), tag);
                else t.show(f);
            } else if (f != null && !f.isHidden()) {
                t.hide(f);
            }
        }
        boolean moved = id != current;
        current = id;
        Crash.run("tab switch", t::commitNowAllowingStateLoss);
        Page shown = page();
        if (moved && shown != null && shown.getView() != null) enter(shown.getView());
        View content = findViewById(R.id.content);
        content.post(() -> Crash.run("translate tab", () -> LiveTranslator.apply(this)));
        AppPresence.page(id);
        highlight();
        pageChanged();
    }

    private static final android.view.animation.Interpolator ENTER_EASE = new android.view.animation.DecelerateInterpolator(1.5f);

    private void enter(View v) {
        v.animate().cancel();
        v.setAlpha(0f);
        v.setTranslationY(Ui.dp(this, 12));
        v.post(() -> v.animate().alpha(1f).translationY(0f).setDuration(220).setInterpolator(ENTER_EASE).withLayer().start());
    }

    private static Fragment create(int id) {
        if (id == R.id.nav_library) return new LibraryFragment();
        if (id == R.id.nav_mods) return new ModsFragment();
        if (id == R.id.nav_flags) return new FlagSettingsFragment();
        if (id == R.id.nav_flag_editor) return new FlagsFragment();
        if (id == R.id.nav_settings) return new SettingsFragment();
        if (id == R.id.nav_integrations) return new IntegrationsFragment();
        if (id == R.id.nav_month) return new MonthFragment();
        if (id == R.id.nav_search) return new SearchFragment();
        if (id == R.id.nav_game) return new GameFragment();
        if (id == R.id.nav_smart) {
            Page smart = SmartJoin.page();
            if (smart != null) return smart;
        }
        return new HomeFragment();
    }

    private void applyInsets() {
        View root = findViewById(R.id.root);
        View column = findViewById(R.id.column);
        boolean bottom = nav instanceof BottomNavigationView;
        if (!bottom) getWindow().setBackgroundDrawable(new android.graphics.drawable.ColorDrawable(Ui.attr(this, R.attr.vsSidebar)));
        ViewCompat.setOnApplyWindowInsetsListener(root, (v, insets) -> {
            Insets bars = insets.getInsets(WindowInsetsCompat.Type.systemBars() | WindowInsetsCompat.Type.displayCutout());
            Insets ime = insets.getInsets(WindowInsetsCompat.Type.ime());
            typing = ime.bottom > bars.bottom;
            showApplyBar();
            if (bottom) {
                nav.setVisibility(typing ? View.GONE : View.VISIBLE);
                column.setPadding(bars.left, bars.top, bars.right, typing ? ime.bottom : 0);
            } else {
                root.setPadding(bars.left, 0, 0, 0);
                nav.setPadding(0, bars.top, 0, bars.bottom);
                column.setPadding(0, bars.top, bars.right, typing ? ime.bottom : bars.bottom);
            }
            return insets;
        });
    }
}
