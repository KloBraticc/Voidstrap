using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Voidstrap.Integrations.Overlays;

internal static class LinuxGameOverlay
{
    public const string LayerName = "VK_LAYER_VOIDSTRAP_overlay";

    private const uint Magic = 0x564f5356;
    private const uint Version = 2;
    private const int HeaderSize = 160;
    private const int RegionTable = 64;
    private const int RegionEntry = 48;
    private const int DamageEntry = 16;
    private const int SizeEntry = 32;
    private const int FrameInterval = 16;
    private const int IdleInterval = 250;
    private const int RefreshInterval = 250;
    private const int RecaptureInterval = 1000;
    private const int UntrackedInterval = 33;
    private const int MaxEdge = 4096;
    private const long SlotSize = (long)MaxEdge * MaxEdge * 4;
    private const string LayerLibraryResource = "Voidstrap.Resources.Linux.libvoidstrap_overlay.so";
    private const string LayerLibraryName = "libvoidstrap_overlay.so";
    private const string LayerManifestName = "VkLayer_VOIDSTRAP_overlay.json";

    private const string LayerManifest = """
		{
			"file_format_version": "1.1.2",
			"layer": {
				"name": "VK_LAYER_VOIDSTRAP_overlay",
				"type": "GLOBAL",
				"library_path": "./libvoidstrap_overlay.so",
				"api_version": "1.3.0",
				"implementation_version": "1",
				"description": "Voidstrap draw only overlay",
				"functions": {
					"vkNegotiateLoaderLayerInterfaceVersion": "voidstrap_overlay_NegotiateLoaderLayerInterfaceVersion",
					"vkGetInstanceProcAddr": "voidstrap_overlay_GetInstanceProcAddr",
					"vkGetDeviceProcAddr": "voidstrap_overlay_GetDeviceProcAddr"
				}
			}
		}

		""";

    private static readonly object Gate = new();
    private static MemoryMappedFile? _file;
    private static MemoryMappedViewAccessor? _view;
    private static string? _path;
    private static Timer? _timer;
    private static int _interval;
    private static readonly object SurfaceGate = new();
    private static readonly OverlayRegion[] Stale = new OverlayRegion[2];
    private static List<OverlaySurface> _surfaces = new();
    private static MemoryMappedViewAccessor? _composedView;
    private static OverlayRegion _pending;
    private static bool _visible;
    private static byte[] _pixels = Array.Empty<byte>();
    private static int _width;
    private static int _height;
    private static uint _sequence;
    private static volatile nint[] _windows = Array.Empty<nint>();
    private static volatile nint[] _painted = Array.Empty<nint>();
    private static readonly object WindowGate = new();
    private static readonly HashSet<nint> Concealed = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, double> Opacity = new();

    public static bool SetWindowOpacity(nint handle, double opacity)
    {
        if (handle == 0)
            return false;
        opacity = Math.Clamp(opacity, 0, 1);
        lock (WindowGate)
        {
            if (opacity == 1)
                Opacity.TryRemove(handle, out _);
            else
                Opacity[handle] = opacity;
            if (Active && Concealed.Contains(handle))
                opacity = 0;
            return Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowOpacity(handle, opacity);
        }
    }

    private static long _refreshAt;
    private static int _refreshPending;
    private static volatile bool _active;

    public static bool Active => _active;

    public static bool WantsLayer => Voidstrap.Utility.Platform.UsesLinuxHost;

    public static IReadOnlyDictionary<string, string>? PrepareLaunch()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || !WantsLayer)
            return null;
        lock (Gate)
        {
            try
            {
                string? layerDirectory = InstallLayer();
                if (layerDirectory == null)
                    return null;
                OpenShared();
                if (_path == null)
                    return null;
                string layers = Environment.GetEnvironmentVariable("VK_INSTANCE_LAYERS") ?? "";
                return new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["VK_ADD_LAYER_PATH"] = layerDirectory,
                    ["VK_INSTANCE_LAYERS"] = string.IsNullOrEmpty(layers) ? LayerName : LayerName + ":" + layers,
                    ["VOIDSTRAP_OVERLAY_SHM"] = _path,
                };
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("LinuxGameOverlay", "The in game overlay could not be prepared: " + ex.Message);
                return null;
            }
        }
    }

    public static void Start()
    {
        const string LOG_IDENT = "LinuxGameOverlay::Start";
        lock (Gate)
        {
            if (_view == null || _timer != null)
                return;
            _active = true;
            _interval = FrameInterval;
            _timer = new Timer(OnTick, null, 0, FrameInterval);
            App.Logger.WriteLine(LOG_IDENT, "The in game Vulkan overlay worker started");
        }
    }

    private static void RevealWindows()
    {
        Application? application = Application.Current;
        if (application == null || application.Dispatcher.HasShutdownStarted)
            return;
        application.Dispatcher.BeginInvoke(new Action(RestoreWindows));
    }

    private static void RestoreWindows()
    {
        lock (WindowGate)
        {
            if (Active)
                return;
            foreach (nint handle in Concealed)
                Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowOpacity(
                    handle,
                    Opacity.TryGetValue(handle, out double opacity) ? opacity : 1
                );
            Concealed.Clear();
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _timer?.Dispose();
            _timer = null;
            lock (WindowGate)
            {
                _active = false;
                _windows = Array.Empty<nint>();
            }
            _painted = Array.Empty<nint>();
            if (_view != null)
            {
                _view.Write(24, 0u);
                _view.Write(28, 0u);
            }
            _view?.Dispose();
            _view = null;
            _file?.Dispose();
            _file = null;
            if (_path != null)
            {
                try
                {
                    File.Delete(_path);
                }
                catch (IOException) { }
                _path = null;
            }
        }
        lock (SurfaceGate)
        {
            ReleaseSurfaces();
            _composedView = null;
            _pixels = Array.Empty<byte>();
        }
        RevealWindows();
    }

    private static string? InstallLayer()
    {
        using Stream? library = typeof(LinuxGameOverlay).Assembly.GetManifestResourceStream(LayerLibraryResource);
        if (library == null)
        {
            App.Logger.WriteLine("LinuxGameOverlay", "This build has no in game overlay layer");
            return null;
        }
        byte[] content;
        using (MemoryStream buffer = new())
        {
            library.CopyTo(buffer);
            content = buffer.ToArray();
        }
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content))[..16];
        string directory = Path.Combine(Voidstrap.Platform.Linux.LinuxRosemary.Root, "layer", hash);
        string libraryPath = Path.Combine(directory, LayerLibraryName);
        if (!File.Exists(libraryPath) || new FileInfo(libraryPath).Length != content.Length)
        {
            Directory.CreateDirectory(directory);
            string temporary = libraryPath + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, libraryPath, true);
        }
        string manifestPath = Path.Combine(directory, LayerManifestName);
        string manifest = LayerManifest.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!File.Exists(manifestPath) || File.ReadAllText(manifestPath) != manifest)
            File.WriteAllText(manifestPath, manifest);
        string parent = Path.Combine(Voidstrap.Platform.Linux.LinuxRosemary.Root, "layer");
        foreach (string old in Directory.EnumerateDirectories(parent))
        {
            if (string.Equals(old, directory, StringComparison.Ordinal))
                continue;
            try
            {
                Directory.Delete(old, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return directory;
    }

    private static void OpenShared()
    {
        if (_view != null)
            return;
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        string folder = !string.IsNullOrWhiteSpace(runtime) && Directory.Exists(runtime) ? runtime : Path.GetTempPath();
        _path = Path.Combine(folder, "voidstrap-overlay-" + Environment.ProcessId + ".shm");
        long size = HeaderSize + 3 * SlotSize;
        using (FileStream stream = new(_path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
            stream.SetLength(size);
        File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        _file = MemoryMappedFile.CreateFromFile(_path, FileMode.Open, null, size, MemoryMappedFileAccess.ReadWrite);
        _view = _file.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);
        _view.Write(0, Magic);
        _view.Write(4, Version);
        _view.Write(8, 0u);
        _view.Write(12, 0u);
        _view.Write(24, 0u);
        _view.Write(28, 0u);
        _view.Write(56, 0u);
        _view.Flush();
    }

    public static bool FramesAvailable => Active && _view != null;

    public static uint FrameSequence
    {
        get
        {
            lock (Gate)
                return _view?.ReadUInt32(56) ?? 0;
        }
    }

    public static void RequestFrames(bool wanted)
    {
        lock (Gate)
        {
            _view?.Write(28, wanted ? 1u : 0u);
        }
    }

    public static bool TryReadFrame(ref byte[] buffer, ref uint lastSequence, out int width, out int height, out bool rgba)
    {
        width = 0;
        height = 0;
        rgba = false;
        lock (Gate)
        {
            MemoryMappedViewAccessor? view = _view;
            if (view == null)
                return false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                uint sequence = view.ReadUInt32(56);
                if (sequence == 0 || sequence == lastSequence)
                    return false;
                uint format = view.ReadUInt32(60);
                width = (int)view.ReadUInt32(48);
                height = (int)view.ReadUInt32(52);
                if (format == 0 || width <= 0 || height <= 0 || width > MaxEdge || height > MaxEdge)
                    return false;
                int bytes = width * height * 4;
                if (buffer.Length < bytes)
                    buffer = new byte[bytes];
                view.ReadArray(HeaderSize + 2 * SlotSize, buffer, 0, bytes);
                if (view.ReadUInt32(56) != sequence)
                    continue;
                lastSequence = sequence;
                rgba = format == 2;
                return true;
            }
            return false;
        }
    }

    private static void OnTick(object? state)
    {
        if (!Monitor.TryEnter(SurfaceGate))
            return;
        try
        {
            Render();
        }
        catch (Exception ex)
        {
            _composedView = null;
            App.Logger.WriteWarning("LinuxGameOverlay", "The in game overlay frame could not be drawn: " + ex.Message);
        }
        finally
        {
            Monitor.Exit(SurfaceGate);
        }
    }

    public static void RefreshWindows()
    {
        if (!Active)
            return;
        Application? application = Application.Current;
        if (application == null || application.Dispatcher.HasShutdownStarted)
            return;
        if (Interlocked.Exchange(ref _refreshPending, 1) != 0)
            return;
        try
        {
            application.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(CollectWindows));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _refreshPending, 0);
        }
    }

    private static void CollectWindows()
    {
        try
        {
            if (!Active || Application.Current is not { } application)
                return;
            List<nint> handles = new();
            foreach (Window window in application.Windows)
            {
                if (
                    !window.IsVisible
                    || window.ShowInTaskbar
                    || !window.Topmost
                    || !LinuxOverlaySurface.IsOverlayWindow(window)
                    || Voidstrap.UI.PortableOverlay.IsDesktopSurface(window)
                )
                    continue;
                nint handle = Voidstrap.UI.LinuxWindowMode.ResolveExactNativeWindow(window);
                if (handle != 0)
                    handles.Add(handle);
            }
            lock (WindowGate)
            {
                if (!Active)
                    return;
                nint[] painted = _painted;
                Concealed.RemoveWhere(handle => RestoreUnpaintedWindow(handle, handles, painted));
                foreach (nint handle in painted)
                {
                    if (
                        handles.Contains(handle)
                        && !Concealed.Contains(handle)
                        && Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowOpacity(handle, 0)
                    )
                        Concealed.Add(handle);
                }
                _windows = handles.ToArray();
            }
            if (handles.Count != 0)
                SetInterval(FrameInterval);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshPending, 0);
        }
    }

    private static bool RestoreUnpaintedWindow(nint handle, List<nint> handles, nint[] painted)
    {
        if (handles.Contains(handle) && Array.IndexOf(painted, handle) >= 0)
            return false;
        if (!Voidstrap.Platform.Linux.LinuxWindowInterop.IsLiveWindow(handle))
        {
            Opacity.TryRemove(handle, out _);
            return true;
        }
        return Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowOpacity(
            handle,
            Opacity.TryGetValue(handle, out double opacity) ? opacity : 1
        );
    }

    private static void SetInterval(int interval)
    {
        lock (Gate)
        {
            if (_timer == null || _interval == interval)
                return;
            _interval = interval;
            _timer.Change(interval == FrameInterval ? 0 : interval, interval);
        }
    }

    private static void Render()
    {
        MemoryMappedViewAccessor? view;
        int width;
        int height;
        lock (Gate)
        {
            view = _view;
            if (!Active || view == null)
                return;
            width = (int)view.ReadUInt32(48);
            height = (int)view.ReadUInt32(52);
        }
        if (width <= 0 || height <= 0)
            return;
        long now = Environment.TickCount64;
        if (now >= _refreshAt)
        {
            _refreshAt = now + RefreshInterval;
            RefreshWindows();
        }
        nint[] windows = _windows;
        if (windows.Length == 0)
        {
            if (_surfaces.Count != 0)
                ClearSurfaces();
            PublishInvisible(view);
            SetInterval(IdleInterval);
            return;
        }
        width = Math.Min(width, MaxEdge);
        height = Math.Min(height, MaxEdge);
        Compose(view, windows, width, height, now);
    }

    private static void Compose(MemoryMappedViewAccessor view, nint[] windows, int width, int height, long now)
    {
        RobloxWindowRect game = RobloxWindowTracker.Current;
        (int gameLeft, int gameTop, int gameWidth, int gameHeight) =
            game.Valid && game.Width > 0 && game.Height > 0 ? (game.Left, game.Top, game.Width, game.Height) : (0, 0, width, height);
        if (
            !game.Valid
            && Voidstrap.Platform.Linux.LinuxWindowInterop.TryGetPrimaryMonitorBounds(
                out int monitorLeft, out int monitorTop, out int monitorWidth, out int monitorHeight
            )
            && monitorWidth > 0
            && monitorHeight > 0
        )
        {
            (gameLeft, gameTop, gameWidth, gameHeight) = (monitorLeft, monitorTop, monitorWidth, monitorHeight);
        }
        double scaleX = (double)width / gameWidth;
        double scaleY = (double)height / gameHeight;

        OverlayRegion frame = new(0, 0, width, height);
        OverlayRegion damage = default;
        if (_composedView != view || _width != width || _height != height)
        {
            _pixels = new byte[width * height * 4];
            _width = width;
            _height = height;
            _visible = false;
            _composedView = view;
            _pending = default;
            Array.Clear(Stale);
            damage = frame;
        }

        damage = damage.Union(ListSurfaces(windows));
        foreach (OverlaySurface surface in _surfaces)
        {
            double opacity = Opacity.TryGetValue(surface.Window, out double stored) ? stored : 1;
            damage = damage.Union(surface.Update(gameLeft, gameTop, scaleX, scaleY, opacity, now));
        }
        damage = damage.Intersect(frame);
        if (!damage.IsEmpty)
        {
            OverlayComposer.Clear(_pixels, width, damage);
            foreach (OverlaySurface surface in _surfaces)
                surface.Draw(_pixels, width, frame, damage);
            MarkChanged(damage);
        }

        OverlayRegion bounds = default;
        List<nint> painted = new(_surfaces.Count);
        foreach (OverlaySurface surface in _surfaces)
        {
            if (!surface.Drawn)
                continue;
            painted.Add(surface.Window);
            bounds = bounds.Union(surface.VisibleArea.Intersect(frame));
        }
        if (painted.Count == 0)
        {
            PublishInvisible(view);
            return;
        }
        Publish(view, painted, bounds);
    }

    private static OverlayRegion ListSurfaces(nint[] windows)
    {
        bool same = windows.Length == _surfaces.Count;
        for (int index = 0; same && index < windows.Length; index++)
            same = _surfaces[index].Window == windows[index];
        if (same)
            return default;
        OverlayRegion changed = default;
        List<OverlaySurface> next = new(windows.Length);
        foreach (nint window in windows)
            next.Add(_surfaces.Find(surface => surface.Window == window) ?? new OverlaySurface(window));
        foreach (OverlaySurface surface in _surfaces)
        {
            changed = changed.Union(surface.VisibleArea);
            if (!next.Contains(surface))
                surface.Release();
        }
        _surfaces = next;
        return changed;
    }

    private static void ReleaseSurfaces()
    {
        foreach (OverlaySurface surface in _surfaces)
            surface.Release();
        _surfaces.Clear();
    }

    private static void ClearSurfaces()
    {
        OverlayRegion region = default;
        foreach (OverlaySurface surface in _surfaces)
            region = region.Union(surface.VisibleArea);
        region = region.Intersect(new OverlayRegion(0, 0, _width, _height));
        ReleaseSurfaces();
        if (_composedView == null || region.IsEmpty)
            return;
        OverlayComposer.Clear(_pixels, _width, region);
        MarkChanged(region);
    }

    private static void MarkChanged(OverlayRegion region)
    {
        _pending = _pending.Union(region);
        Stale[0] = Stale[0].Union(region);
        Stale[1] = Stale[1].Union(region);
    }

    private static void Publish(MemoryMappedViewAccessor view, List<nint> painted, OverlayRegion bounds)
    {
        lock (Gate)
        {
            if (view != _view)
                return;
            _painted = painted.ToArray();
            if (_visible && _pending.IsEmpty)
                return;
            uint sequence = _sequence + 1;
            int slot = (int)(sequence & 1);
            WritePixels(view, HeaderSize + slot * SlotSize, Stale[slot]);
            WriteRegion(view, RegionTable + slot * RegionEntry, bounds);
            WriteRegion(view, RegionTable + slot * RegionEntry + DamageEntry, _pending);
            view.Write(RegionTable + slot * RegionEntry + SizeEntry, (uint)_width);
            view.Write(RegionTable + slot * RegionEntry + SizeEntry + 4, (uint)_height);
            Thread.MemoryBarrier();
            view.Write(8, sequence);
            view.Write(24, 1u);
            _sequence = sequence;
            _visible = true;
            _pending = default;
            Stale[slot] = default;
        }
    }

    private static void WritePixels(MemoryMappedViewAccessor view, long offset, OverlayRegion region)
    {
        for (int y = region.Top; y < region.Bottom; y++)
        {
            int start = (y * _width + region.Left) * 4;
            view.SafeMemoryMappedViewHandle.WriteSpan<byte>((ulong)(offset + start), _pixels.AsSpan(start, region.Width * 4));
        }
    }

    private static void WriteRegion(MemoryMappedViewAccessor view, int offset, OverlayRegion region)
    {
        view.Write(offset, (uint)region.Left);
        view.Write(offset + 4, (uint)region.Top);
        view.Write(offset + 8, (uint)region.Width);
        view.Write(offset + 12, (uint)region.Height);
    }

    private static void PublishInvisible(MemoryMappedViewAccessor view)
    {
        lock (Gate)
        {
            _visible = false;
            if (view != _view || _painted.Length == 0)
                return;
            view.Write(24, 0u);
            _painted = Array.Empty<nint>();
        }
    }

    private sealed class OverlaySurface
    {
        private readonly nint _damage;
        private readonly int _damageEvent;
        private byte[] _current = Array.Empty<byte>();
        private byte[] _spare = Array.Empty<byte>();
        private int _surfaceWidth;
        private int _surfaceHeight;
        private long _capturedAt;
        private bool _stale = true;
        private bool _shown;
        private OverlayPlacement _placement;

        public OverlaySurface(nint window)
        {
            Window = window;
            Voidstrap.Platform.Linux.LinuxWindowInterop.TryCreateWindowDamage(window, out _damage, out _damageEvent);
        }

        public nint Window { get; }

        public bool Drawn { get; private set; }

        public OverlayRegion VisibleArea => _shown ? _placement.Area : default;

        public OverlayRegion Update(int gameLeft, int gameTop, double scaleX, double scaleY, double opacity, long now)
        {
            OverlayRegion before = VisibleArea;
            OverlayPlacement previous = _placement;
            bool wasShown = _shown;
            _shown = Capture(opacity, now, out int left, out int top, out OverlayRegion changed);
            if (!_shown)
            {
                Drawn = false;
                return before;
            }
            _placement = new OverlayPlacement(left - gameLeft, top - gameTop, _surfaceWidth, _surfaceHeight, scaleX, scaleY, opacity);
            return wasShown && _placement == previous ? _placement.ToTarget(changed) : before.Union(_placement.Area);
        }

        public void Draw(byte[] target, int width, OverlayRegion frame, OverlayRegion region)
        {
            if (!_shown || _placement.Area.Intersect(frame).IsEmpty)
            {
                Drawn = false;
                return;
            }
            if (region.Intersect(_placement.Area).IsEmpty)
                return;
            OverlayComposer.Blend(target, width, _current, _placement, region);
            Drawn = OverlayComposer.HasContent(_current, _placement, frame);
        }

        public void Release()
        {
            Voidstrap.Platform.Linux.LinuxWindowInterop.DestroyWindowDamage(_damage, _damageEvent);
        }

        private bool Capture(double opacity, long now, out int left, out int top, out OverlayRegion changed)
        {
            left = 0;
            top = 0;
            changed = default;
            if (
                opacity <= 0
                || !Voidstrap.Platform.Linux.LinuxWindowInterop.TryGetOverlayBounds(
                    Window, out left, out top, out int width, out int height, out bool opaque
                )
            )
            {
                _stale = true;
                return false;
            }
            bool resized = width != _surfaceWidth || height != _surfaceHeight;
            bool damaged = Voidstrap.Platform.Linux.LinuxWindowInterop.TryConsumeWindowDamage(_damage, _damageEvent);
            if (!resized && !damaged && !_stale && now - _capturedAt < (_damage != 0 ? RecaptureInterval : UntrackedInterval))
                return true;
            int bytes = width * height * 4;
            if (_spare.Length < bytes)
                _spare = new byte[bytes];
            if (!Voidstrap.Platform.Linux.LinuxWindowInterop.TryCaptureOverlayPremultiplied(Window, width, height, opaque, _spare))
            {
                _stale = true;
                return false;
            }
            changed = resized
                ? new OverlayRegion(0, 0, width, height)
                : OverlayComposer.FindChange(_current, _spare, width, height);
            (_current, _spare) = (_spare, _current);
            _surfaceWidth = width;
            _surfaceHeight = height;
            _capturedAt = now;
            _stale = false;
            return true;
        }
    }
}
