using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Jint;
using Jint.Native;
using Jint.Native.Function;

namespace Voidstrap.Integrations.Plugins;

public static partial class PluginHost
{
    private const string LogIdent = "VoidstrapMods";

    private const int ReloadDelayMs = 750;

    private static readonly object Gate = new();

    private static readonly object ReloadGate = new();

    internal static readonly SemaphoreSlim MutationGate = new(1, 1);

    private static string? _reloadSignature;

    private static readonly List<LoadedPlugin> Loaded = [];

    private static readonly List<PaneInfo> OpenPanes = [];

    private static readonly List<BannerInfo> OpenBanners = [];

    private static readonly Dictionary<string, string> Statuses = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, JsonObject> SessionState = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, List<string>> Problems = new(StringComparer.Ordinal);

    private const int MaxProblems = 50;

    [ThreadStatic]
    private static int _renderDepth;

    public static event Action? ModsChanged;

    private static readonly Lazy<string> IconList = new(() =>
        new JsonArray(
            Enum.GetNames<Wpf.Ui.Common.SymbolRegular>().Where(name => name != "Empty").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name => (JsonNode?)name).ToArray()
        ).ToJsonString()
    );

    public sealed record ModInfo(
        string Name,
        string Version,
        string Description,
        string Directory,
        string Consent,
        bool Loaded,
        IReadOnlyList<string> Hooks,
        IReadOnlyList<string> Problems
    );

    public const string InvalidState = "invalid";

    private static readonly HashSet<string> KnownEvents = new(StringComparer.Ordinal)
    {
        "session.start",
        "session.end",
        "roblox.launch",
        "game.join",
        "game.leave",
        "page.navigate",
        "settings.changed",
        "ui.render",
        "ui.event",
        "cursor.move",
        "cursor.down",
        "cursor.up",
        "cursor.enter",
        "cursor.leave",
        "cursor.scroll",
    };

    private static readonly HashSet<string> PendingRestarts = new(StringComparer.Ordinal);

    private static int _forceReload;

    private static int _askingForApproval;

    private static int _approvalSkipped;

    private static volatile bool _replacingMods;

    public static bool IsReplacingMods => _replacingMods;

    private static readonly TaskCompletionSource FirstLoad = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static readonly TimeSpan FirstLoadLimit = TimeSpan.FromSeconds(5);

    public static void Problem(string mod, string text)
    {
        lock (Gate)
        {
            if (!Problems.TryGetValue(mod, out List<string>? list))
                Problems[mod] = list = [];
            if (list.Count > 0 && list[^1].EndsWith(" " + text, StringComparison.Ordinal))
                return;
            App.Logger.WriteLine(LogIdent, mod + ": " + text);
            list.Add(DateTime.Now.ToString("HH:mm:ss") + " " + text);
            if (list.Count > MaxProblems)
                list.RemoveAt(0);
        }
        ModsChanged?.Invoke();
    }

    public static void ClearProblems(string mod)
    {
        bool removed;
        lock (Gate)
            removed = Problems.Remove(mod);
        if (removed)
            ModsChanged?.Invoke();
    }

    public static IReadOnlyList<ModInfo> ListMods()
    {
        List<PluginManifest> manifests = PluginManifest.Discover(Paths.Plugins, report: false);
        List<LoadedPlugin> snapshot;
        lock (Gate)
            snapshot = Loaded.ToList();
        foreach (LoadedPlugin plugin in snapshot)
            if (!manifests.Any(manifest => manifest.Name == plugin.Name))
                manifests.Add(plugin.Manifest);
        List<ModInfo> result = [];
        lock (Gate)
        {
            foreach (PluginManifest manifest in manifests)
            {
                LoadedPlugin? loaded = snapshot.FirstOrDefault(plugin => plugin.Name == manifest.Name);
                result.Add(
                    new ModInfo(
                        manifest.Name,
                        manifest.Version,
                        manifest.Description,
                        manifest.Directory,
                        "",
                        loaded != null,
                        [],
                        Problems.TryGetValue(manifest.Name, out List<string>? list) ? list.ToList() : []
                    )
                );
            }
        }
        for (int i = 0; i < manifests.Count; i++)
        {
            LoadedPlugin? loaded = snapshot.FirstOrDefault(plugin => plugin.Name == manifests[i].Name);
            List<string> hooks = loaded?.DescribeHooks().ToList() ?? [];
            result[i] = result[i] with { Consent = PluginConsent.GetState(manifests[i]), Hooks = hooks };
        }
        lock (Gate)
        {
            foreach (KeyValuePair<string, List<string>> entry in Problems)
            {
                string folder = Path.Combine(Paths.Plugins, entry.Key);
                if (!manifests.Any(manifest => manifest.Name == entry.Key) && Directory.Exists(folder))
                    result.Add(new ModInfo(entry.Key, "", "", folder, InvalidState, false, [], entry.Value.ToList()));
            }
        }
        return result;
    }

    public static void SetEnabled(string name, bool enabled, bool reload = true)
    {
        PluginConsent.SetEnabledState(name, enabled);
        if (!enabled)
        {
            PluginRollback.Restore(name);
            PluginWeb.CloseFor(name);
        }
        if (enabled && System.Windows.Application.Current?.Dispatcher.CheckAccess() == true)
        {
            PluginManifest? manifest = PluginManifest
                .Discover(Paths.Plugins, report: false)
                .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));
            if (manifest != null && manifest.HasPermission(PluginManifest.RobloxAccountPermission))
                _ = PluginConsent.IsAllowedAsync(manifest);
        }
        App.Settings.SaveDeferred();
        App.Logger.WriteLine(LogIdent, name + ": turned " + (enabled ? "on" : "off") + " by the user");
        ModsChanged?.Invoke();
        if (reload)
            Task.Run(Reload);
    }

    public static void DeleteMod(string name)
    {
        PluginConsent.SetEnabledState(name, false);
        string folder = Path.Combine(Paths.Plugins, name);
        MutationGate.Wait();
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
        finally
        {
            MutationGate.Release();
        }
        ForgetConsent(name);
        Reload();
        lock (Gate)
        {
            SessionState.Remove(name);
            Problems.Remove(name);
        }
        PluginRollback.Restore(name);
        PluginWeb.CloseFor(name);
        PluginFiles.DeleteAll(name);
        PluginStore.DeleteData(name);
        PluginOptions.Delete(name);
        ModsChanged?.Invoke();
    }

    public static void ReloadNow()
    {
        Interlocked.Exchange(ref _forceReload, 1);
        Reload();
    }

    public static void RestartMod(string name)
    {
        lock (Gate)
            PendingRestarts.Add(name);
        ReloadNow();
    }

    public static void ForgetConsent(string name)
    {
        PluginConsent.Forget(name);
        App.Settings.SaveDeferred();
    }

    private static FileSystemWatcher? _watcher;

    private static Timer? _reloadTimer;

    private static int _reloadQueued;

    private static bool _started;

    public static event Action? PanesChanged;

    public static event Action? BannersChanged;

    public static event Action<string>? PaneInvalidated;

    public static event Action? StatusChanged;

    public sealed record PaneInfo(string Plugin, string Id, string Title);

    public sealed record BannerInfo(string Plugin, string Id, string Position);

    public static IReadOnlyList<PaneInfo> Panes
    {
        get
        {
            lock (Gate)
                return OpenPanes.ToList();
        }
    }

    public static IReadOnlyList<BannerInfo> Banners
    {
        get
        {
            lock (Gate)
                return OpenBanners.ToList();
        }
    }

    public static IReadOnlyList<string> StatusLines
    {
        get
        {
            lock (Gate)
                return Statuses.Select(pair => pair.Key + ": " + pair.Value).ToList();
        }
    }

    public static void Start()
    {
        lock (Gate)
        {
            if (_started)
                return;
            _started = true;
        }
        PluginCursor.Start();
        try
        {
            Directory.CreateDirectory(Paths.Plugins);
            _reloadTimer = new Timer(OnReloadTimer, null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(Paths.Plugins)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            };
            _watcher.Changed += OnPluginsChanged;
            _watcher.Created += OnPluginsChanged;
            _watcher.Deleted += OnPluginsChanged;
            _watcher.Renamed += OnPluginsRenamed;
            _watcher.Error += OnPluginsWatcherError;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The mods folder could not be watched: " + ex.Message);
        }
        if (!PluginConsent.GetStates().Any(state => state.Value && !state.Key.Contains('#')))
            FirstLoad.TrySetResult();
        Reload();
        ModLibrary.StartTakedownWatcher();
    }

    public static void WaitForFirstLoad()
    {
        if (!_started || FirstLoad.Task.IsCompleted)
            return;
        Task waiting = Task.WhenAny(FirstLoad.Task, Task.Delay(FirstLoadLimit));
        if (System.Windows.Application.Current?.Dispatcher.CheckAccess() != true)
        {
            waiting.Wait();
            return;
        }
        System.Windows.Threading.DispatcherFrame frame = new();
        waiting.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    public static void Shutdown()
    {
        ModLibrary.StopTakedownWatcher();
        List<LoadedPlugin> doomed;
        lock (Gate)
        {
            _started = false;
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Changed -= OnPluginsChanged;
                _watcher.Created -= OnPluginsChanged;
                _watcher.Deleted -= OnPluginsChanged;
                _watcher.Renamed -= OnPluginsRenamed;
                _watcher.Error -= OnPluginsWatcherError;
                _watcher.Dispose();
                _watcher = null;
            }
            _watcherRetryTimer?.Dispose();
            _watcherRetryTimer = null;
            _reloadTimer?.Dispose();
            _reloadTimer = null;
            doomed = Loaded.ToList();
            Loaded.Clear();
            OpenPanes.Clear();
            OpenBanners.Clear();
            Statuses.Clear();
            _reloadSignature = null;
        }
        foreach (LoadedPlugin plugin in doomed)
        {
            plugin.Dispose();
            PluginWeb.CloseFor(plugin.Name);
        }
        PluginModPages.ClearAll();
        PluginAnchors.RemovePlugins(doomed.Select(plugin => plugin.Name).ToHashSet(StringComparer.Ordinal));
        PluginRestyle.ClearAll();
        PluginCursor.Shutdown();
    }

    private static bool IsGenerated(string path)
    {
        string marker = Path.DirectorySeparatorChar + PluginManifest.ManifestFolder;
        return path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || path.Contains(marker + Path.DirectorySeparatorChar + "types", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(marker, StringComparison.OrdinalIgnoreCase);
    }

    internal static string GetReloadSignature(string root, string? mod = null)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (Directory.Exists(root))
        {
            EnumerationOptions options = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (
                string path in Directory.EnumerateFiles(root, "*", options).Where(path => !IsGenerated(path)).Order(StringComparer.Ordinal)
            )
            {
                hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root, path) + "\0"));
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                byte[] buffer = new byte[8192];
                int count;
                while ((count = stream.Read(buffer)) > 0)
                    hash.AppendData(buffer.AsSpan(0, count));
                hash.AppendData([0]);
            }
        }
        foreach (KeyValuePair<string, bool> consent in PluginConsent.GetStates().OrderBy(pair => pair.Key, StringComparer.Ordinal))
            if (mod == null || consent.Key == mod || consent.Key.StartsWith(mod + "#", StringComparison.Ordinal))
                hash.AppendData(Encoding.UTF8.GetBytes(consent.Key + "\0" + consent.Value + "\0"));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void OnPluginsChanged(object sender, FileSystemEventArgs e)
    {
        if (!IsGenerated(e.FullPath))
            _reloadTimer?.Change(ReloadDelayMs, Timeout.Infinite);
    }

    private static int _watcherErrors;
    private static DateTime _lastWatcherErrorUtc;
    private static Timer? _watcherRetryTimer;

    private static void OnPluginsRenamed(object sender, RenamedEventArgs e)
    {
        if (!IsGenerated(e.FullPath) || !IsGenerated(e.OldFullPath))
            _reloadTimer?.Change(ReloadDelayMs, Timeout.Infinite);
    }

    private static void OnPluginsWatcherError(object sender, ErrorEventArgs e)
    {
        try
        {
            App.Logger.WriteWarning(LogIdent, "The mods folder watch hit an error: " + Describe(e.GetException()));
            lock (Gate)
            {
                if (!_started)
                    return;
                _watcher?.Dispose();
                _watcher = null;
                DateTime now = DateTime.UtcNow;
                if (now - _lastWatcherErrorUtc > TimeSpan.FromMinutes(1))
                    _watcherErrors = 0;
                _lastWatcherErrorUtc = now;
                _watcherErrors++;
                if (_watcherErrors > 5)
                {
                    App.Logger.WriteWarning(LogIdent, "Paused automatic mods folder watching after repeated errors");
                    return;
                }
                int delayMs = Math.Min(16000, 500 * (1 << Math.Min(_watcherErrors - 1, 5)));
                _watcherRetryTimer?.Dispose();
                _watcherRetryTimer = new Timer(_ => RecreateWatcher(), null, delayMs, Timeout.Infinite);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The mods folder watch error could not be handled: " + ex.Message);
        }
    }

    private static void RecreateWatcher()
    {
        lock (Gate)
        {
            if (!_started || _watcher != null)
                return;
            try
            {
                Directory.CreateDirectory(Paths.Plugins);
                FileSystemWatcher replacement = new(Paths.Plugins)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                };
                replacement.Changed += OnPluginsChanged;
                replacement.Created += OnPluginsChanged;
                replacement.Deleted += OnPluginsChanged;
                replacement.Renamed += OnPluginsRenamed;
                replacement.Error += OnPluginsWatcherError;
                replacement.EnableRaisingEvents = true;
                _watcher = replacement;
                _reloadTimer?.Change(ReloadDelayMs, Timeout.Infinite);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LogIdent, "The mods folder could not be watched again: " + ex.Message);
            }
        }
    }

    private static void OnReloadTimer(object? state)
    {
        try
        {
            App.Logger.WriteLine(LogIdent, "The mods folder changed, reloading Voidstrap mods");
            Reload();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("PluginHost::OnReloadTimer", ex);
        }
    }

    public static void Reload()
    {
        if (System.Windows.Application.Current?.Dispatcher.CheckAccess() == true)
        {
            Task.Run(Reload);
            return;
        }
        Interlocked.Exchange(ref _reloadQueued, 1);
        if (Monitor.IsEntered(ReloadGate))
            return;
        while (Volatile.Read(ref _reloadQueued) != 0)
        {
            if (!Monitor.TryEnter(ReloadGate))
                return;
            try
            {
                while (Interlocked.Exchange(ref _reloadQueued, 0) != 0)
                    ReloadOnce();
            }
            finally
            {
                Monitor.Exit(ReloadGate);
            }
        }
    }

    private static void ReloadOnce()
    {
        MutationGate.Wait();
        try
        {
            ReloadCore();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("PluginHost::Reload", ex);
        }
        finally
        {
            _replacingMods = false;
            FirstLoad.TrySetResult();
            MutationGate.Release();
        }
    }

    private static void ReloadCore()
    {
        _reloadTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        bool forced = Interlocked.Exchange(ref _forceReload, 0) != 0;
        string signature = GetReloadSignature(Paths.Plugins);
        if (!forced && signature == _reloadSignature)
            return;
        List<LoadedPlugin> old;
        HashSet<string> restarts;
        lock (Gate)
        {
            old = Loaded.ToList();
            restarts = PendingRestarts.ToHashSet(StringComparer.Ordinal);
            PendingRestarts.Clear();
        }
        List<PluginManifest> manifests = PluginManifest.Discover(Paths.Plugins);
        List<LoadedPlugin> fresh = [];
        List<PluginManifest> unanswered = [];
        foreach (PluginManifest manifest in manifests)
        {
            LoadedPlugin? kept = restarts.Contains(manifest.Name)
                ? null
                : old.FirstOrDefault(plugin =>
                    plugin.Name == manifest.Name && plugin.SourceSignature == GetReloadSignature(manifest.Directory, manifest.Name)
                );
            if (kept == null)
                ClearProblems(manifest.Name);
            PluginConsent.Answer answer = PluginConsent.GetAnswer(manifest);
            if (answer == PluginConsent.Answer.Unanswered)
                unanswered.Add(manifest);
            if (answer != PluginConsent.Answer.Allowed)
                continue;
            if (kept != null)
            {
                fresh.Add(kept);
                continue;
            }
            try
            {
                fresh.Add(LoadedPlugin.Load(manifest));
                App.Logger.WriteLine(LogIdent, manifest.Name + ": loaded " + manifest.Version);
            }
            catch (Exception ex)
            {
                Problem(manifest.Name, "the module did not load: " + Describe(ex));
                LoadedPlugin? previous = old.FirstOrDefault(plugin => plugin.Name == manifest.Name);
                if (previous != null && PluginConsent.GetState(previous.Manifest) == "on")
                    fresh.Add(previous);
            }
        }
        _reloadSignature = signature;
        foreach (LoadedPlugin plugin in old)
            if (
                !manifests.Any(manifest => manifest.Name == plugin.Name)
                && Directory.Exists(plugin.Manifest.Directory)
                && PluginConsent.GetState(plugin.Manifest) == "on"
            )
                fresh.Add(plugin);
        ApplyLoaded(old, fresh);
        foreach (PluginManifest manifest in manifests)
            if (PluginConsent.GetState(manifest) == "off")
                PluginRollback.Restore(manifest.Name);
        AskForApproval(unanswered);
    }

    private static void ApplyLoaded(List<LoadedPlugin> old, List<LoadedPlugin> fresh)
    {
        List<LoadedPlugin> replaced = old.Where(plugin => !fresh.Contains(plugin)).ToList();
        List<LoadedPlugin> added = fresh.Where(plugin => !old.Contains(plugin)).ToList();
        HashSet<string> changed = replaced.Concat(added).Select(plugin => plugin.Name).ToHashSet(StringComparer.Ordinal);
        HashSet<string> unchangedNames = old.Where(plugin => fresh.Contains(plugin))
            .Select(plugin => plugin.Name)
            .ToHashSet(StringComparer.Ordinal);
        lock (Gate)
        {
            Loaded.Clear();
            OpenPanes.RemoveAll(pane => changed.Contains(pane.Plugin));
            OpenBanners.RemoveAll(banner => changed.Contains(banner.Plugin));
            foreach (string plugin in changed)
                Statuses.Remove(plugin);
            Loaded.AddRange(fresh);
        }
        if (fresh.Count > 0)
            Voidstrap.Utility.MediaContentFilter.EnsurePrewarmed();
        PluginDialogManager.ClosePluginDialogs(unchangedNames);
        foreach (LoadedPlugin plugin in replaced)
        {
            plugin.Dispose();
            PluginWeb.CloseFor(plugin.Name);
        }
        _replacingMods = true;
        PluginSidebar.RemovePluginPages(unchangedNames);
        PluginModPages.RemovePlugins(changed);
        PluginAnchors.RemovePlugins(changed);
        PluginRestyle.RemovePlugins(changed);
        PluginRollback.RestoreMissing();
        PluginWindow.RemovePlugins(changed);
        JsonObject started = new() { ["source"] = old.Count > 0 ? "reload" : "startup" };
        foreach (LoadedPlugin plugin in added)
            RunOwn(plugin, "session.start", started);
        _replacingMods = false;
        PluginSidebar.ApplyToWindows();
        PluginModPages.ApplyToWindows();
        PluginAnchors.ApplyAll();
        PluginCursor.RefreshHooks();
        ModsChanged?.Invoke();
        PanesChanged?.Invoke();
        BannersChanged?.Invoke();
        StatusChanged?.Invoke();
    }

    private static void AskForApproval(List<PluginManifest> unanswered)
    {
        if (unanswered.Count == 0)
            return;
        if (Interlocked.Exchange(ref _askingForApproval, 1) != 0)
        {
            Interlocked.Exchange(ref _approvalSkipped, 1);
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (PluginManifest manifest in unanswered)
                    await PluginConsent.IsAllowedAsync(manifest).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("PluginHost::AskForApproval", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _askingForApproval, 0);
            }
            if (Interlocked.Exchange(ref _approvalSkipped, 0) != 0)
                Interlocked.Exchange(ref _forceReload, 1);
            Reload();
        });
    }

    internal static string? ModRunningOnThisThread()
    {
        List<LoadedPlugin> snapshot;
        lock (Gate)
            snapshot = Loaded.ToList();
        return snapshot.FirstOrDefault(static plugin => plugin.IsRunningOnThisThread)?.Name;
    }

    public static bool HasHook(string eventName)
    {
        List<LoadedPlugin> snapshot;
        lock (Gate)
            snapshot = Loaded.ToList();
        foreach (LoadedPlugin plugin in snapshot)
        {
            if (plugin.HasHook(eventName))
                return true;
        }
        return false;
    }

    public static JsonNode? Invoke(string eventName, JsonNode? input, Func<JsonNode?, JsonNode?>? bottom = null, string? scope = null)
    {
        List<LoadedPlugin> snapshot;
        lock (Gate)
            snapshot = Loaded.ToList();
        if (eventName == "ui.render")
            snapshot = snapshot.Where(plugin => input?["plugin"]?.ToString() == plugin.Name).ToList();
        else if (eventName != "roblox.launch")
        {
            foreach (LoadedPlugin plugin in snapshot)
                RunOwn(plugin, eventName, input);
            return input;
        }
        List<HookEntry> hooks = snapshot
            .SelectMany(plugin => plugin.HooksFor(eventName))
            .Where(hook => Matches(hook.Matcher, input))
            .ToList();
        bottom ??= static e => e;
        if (hooks.Count == 0)
            return bottom(input);
        return Run(hooks, 0, eventName, input, bottom, scope);
    }

    private static void RunOwn(LoadedPlugin plugin, string eventName, JsonNode? input)
    {
        List<HookEntry> hooks = plugin.HooksFor(eventName).Where(hook => Matches(hook.Matcher, input)).ToList();
        if (hooks.Count > 0)
            Run(hooks, 0, eventName, input, static e => e, null);
    }

    private static bool Matches(JsonObject? matcher, JsonNode? input)
    {
        if (matcher == null)
            return true;
        JsonObject? values = input as JsonObject;
        foreach (KeyValuePair<string, JsonNode?> rule in matcher)
        {
            string actual = values?[rule.Key]?.ToString() ?? "";
            bool hit = rule.Value is JsonArray options
                ? options.Any(option => string.Equals(option?.ToString(), actual, StringComparison.Ordinal))
                : string.Equals(rule.Value?.ToString(), actual, StringComparison.Ordinal);
            if (!hit)
                return false;
        }
        return true;
    }

    private static JsonNode? Run(
        List<HookEntry> hooks,
        int index,
        string eventName,
        JsonNode? input,
        Func<JsonNode?, JsonNode?> bottom,
        string? scope
    )
    {
        if (index >= hooks.Count)
            return bottom(input);
        HookEntry hook = hooks[index];
        bool nextCalled = false;
        JsonNode? nextResult = null;
        try
        {
            bool settlePromises = eventName == "roblox.launch" || scope == "test";
            return hook.Plugin.Call(
                hook.Function,
                input,
                next =>
                {
                    if (nextCalled)
                        throw new InvalidOperationException("a hook may call next only once");
                    nextCalled = true;
                    nextResult = Run(hooks, index + 1, eventName, next ?? input?.DeepClone(), bottom, scope);
                    return nextResult;
                },
                scope,
                settlePromises
            );
        }
        catch (Exception ex)
        {
            Problem(hook.Plugin.Name, eventName + " hook skipped: " + Describe(ex));
            return nextCalled ? nextResult : Run(hooks, index + 1, eventName, input, bottom, scope);
        }
    }

    public static JsonNode? RenderPane(PaneInfo pane) => Render(pane.Plugin, "Pane", pane.Id);

    public static JsonNode? RenderCustomPage(string plugin, string id) => Render(plugin, "Page", id);

    public static JsonNode? RenderWidget(string plugin, string id) => Render(plugin, "Widget", id);

    public static JsonNode? RenderBanner(BannerInfo banner) => Render(banner.Plugin, "Banner", banner.Id);

    public static JsonNode? RenderDialog(string plugin, string id) => Render(plugin, "Dialog", id);

    private static JsonNode? Render(string plugin, string component, string id)
    {
        JsonObject input = new()
        {
            ["component"] = component,
            ["requestId"] = id,
            ["plugin"] = plugin,
            ["surface"] = "desktop",
        };
        LoadedPlugin? owner;
        lock (Gate)
            owner = Loaded.FirstOrDefault(candidate => candidate.Name == plugin);
        if (owner != null && !owner.HooksFor("ui.render").Any(hook => Matches(hook.Matcher, input)))
            Problem(
                plugin,
                "nothing draws the "
                    + component
                    + " "
                    + id
                    + ", add on('ui.render', { component: '"
                    + component
                    + "', requestId: '"
                    + id
                    + "' }, ...)"
            );
        _renderDepth++;
        try
        {
            return Invoke("ui.render", input, static _ => null, component.ToLowerInvariant() + "." + id);
        }
        finally
        {
            _renderDepth--;
        }
    }

    public static void InvokeHandler(string handlerId, JsonNode? argument)
    {
        int split = handlerId.IndexOf('|');
        if (split <= 0)
            return;
        string name = handlerId[..split];
        LoadedPlugin? plugin;
        lock (Gate)
            plugin = Loaded.FirstOrDefault(candidate => candidate.Name == name);
        if (plugin == null)
            return;
        try
        {
            plugin.InvokeHandler(handlerId, argument);
        }
        catch (Exception ex)
        {
            Problem(name, "a UI handler failed: " + Describe(ex));
        }
        PaneInvalidated?.Invoke(name);
    }

    internal static JsonNode OpenPane(string plugin, string id, string title)
    {
        if (id.Length == 0 || id.Length > 64)
            throw new InvalidOperationException("a pane needs an id of 1 to 64 characters");
        string resolvedTitle = title.Length > 0 ? title : id;
        bool changed = false;
        lock (Gate)
        {
            PaneInfo? existing = OpenPanes.FirstOrDefault(pane => pane.Plugin == plugin && pane.Id == id);
            if (existing == null || !string.Equals(existing.Title, resolvedTitle, StringComparison.Ordinal))
            {
                OpenPanes.RemoveAll(pane => pane.Plugin == plugin && pane.Id == id);
                OpenPanes.Add(new PaneInfo(plugin, id, resolvedTitle));
                changed = true;
            }
        }
        if (changed && _renderDepth == 0)
            PanesChanged?.Invoke();
        return new JsonObject { ["isPlaced"] = true };
    }

    internal static void ClosePane(string plugin, string id)
    {
        int removed;
        lock (Gate)
            removed = OpenPanes.RemoveAll(pane => pane.Plugin == plugin && pane.Id == id);
        if (removed > 0 && _renderDepth == 0)
            PanesChanged?.Invoke();
    }

    internal static JsonNode OpenBanner(string plugin, string id, string position)
    {
        if (id.Length == 0 || id.Length > 64)
            throw new InvalidOperationException("a banner needs an id of 1 to 64 characters");
        string pos = string.Equals(position, "bottom", StringComparison.OrdinalIgnoreCase) ? "bottom" : "top";
        bool changed = false;
        lock (Gate)
        {
            BannerInfo? existing = OpenBanners.FirstOrDefault(b => b.Plugin == plugin && b.Id == id);
            if (existing == null || !string.Equals(existing.Position, pos, StringComparison.Ordinal))
            {
                OpenBanners.RemoveAll(b => b.Plugin == plugin && b.Id == id);
                OpenBanners.Add(new BannerInfo(plugin, id, pos));
                changed = true;
            }
        }
        if (changed && _renderDepth == 0)
            BannersChanged?.Invoke();
        return new JsonObject { ["isPlaced"] = true, ["position"] = pos };
    }

    internal static void CloseBanner(string plugin, string id)
    {
        int removed;
        lock (Gate)
            removed = OpenBanners.RemoveAll(b => b.Plugin == plugin && b.Id == id);
        if (removed > 0 && _renderDepth == 0)
            BannersChanged?.Invoke();
    }

    internal static void SetStatus(string plugin, string? text)
    {
        lock (Gate)
        {
            if (string.IsNullOrEmpty(text))
                Statuses.Remove(plugin);
            else
                Statuses[plugin] = text.Length > 200 ? text[..200] : text;
        }
        if (_renderDepth == 0)
            StatusChanged?.Invoke();
    }

    internal static void Invalidate(string plugin)
    {
        if (_renderDepth == 0)
            PaneInvalidated?.Invoke(plugin);
    }

    internal static string? GetState(string plugin, string key)
    {
        lock (Gate)
            return SessionState.TryGetValue(plugin, out JsonObject? values) && values.TryGetPropertyValue(key, out JsonNode? value)
                ? value?.ToJsonString() ?? "null"
                : null;
    }

    internal static void SetState(string plugin, string key, string json)
    {
        lock (Gate)
        {
            if (!SessionState.TryGetValue(plugin, out JsonObject? values))
                SessionState[plugin] = values = new JsonObject();
            values[key] = JsonNode.Parse(json);
        }
        if (_renderDepth == 0)
            PaneInvalidated?.Invoke(plugin);
    }

    internal static string Describe(Exception ex)
    {
        string message = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
        return message.Length > 300 ? message[..300] : message;
    }

    internal sealed record HookEntry(LoadedPlugin Plugin, string Event, JsonObject? Matcher, JsValue Function);
}
