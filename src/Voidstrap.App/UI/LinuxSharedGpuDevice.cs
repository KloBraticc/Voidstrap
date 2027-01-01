using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI;

public static class LinuxSharedGpuDevice
{
#if CROSSPLAT
	private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

	private const int MaxHostRecoveries = 4;

	private const int QuickReopens = 8;

	private const int SlowestRecoverySeconds = 4;

	private const int SlowestReopenSeconds = 15;

	private static readonly TimeSpan ReopenPause = TimeSpan.FromMilliseconds(500);

	private static string? _adapterName;

	private static long _lastFailedOpen;

	private static long _lastOpen;

	private static int _reopens;

	private static readonly TimeSpan SettledAfter = TimeSpan.FromSeconds(15);

	private static readonly int[] ShortageRetrySeconds = [2, 5, 10, 20, 30, 30];

	private static readonly TimeSpan ShortageOverAfter = TimeSpan.FromMinutes(1);

	private static int _shortageQueued;

	private static int _refusalLogged;

	private static int _shortageRetries;

	private static long _lastShortageRetry;

	private static readonly string[] DeviceFields =
	[
		"<Wgpu>k__BackingField",
		"<Api>k__BackingField",
		"<Instance>k__BackingField",
		"<Adapter>k__BackingField",
		"<Device>k__BackingField",
		"<Queue>k__BackingField",
		"<MaxSampledTexturesPerShaderStage>k__BackingField",
		"<MaxSamplersPerShaderStage>k__BackingField",
		"<MaxBindGroups>k__BackingField",
		"<SupportsReadOnlyAndReadWriteStorageTextures>k__BackingField",
		"<SupportsTextureFormatsTier1>k__BackingField",
		"<AdapterBackendType>k__BackingField",
		"<AdapterName>k__BackingField",
		"RenderLock",
		"_deviceResourceDomain",
	];

	private static readonly PropertyInfo? SharedContextProperty = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowOptions).GetProperty(
		"SharedRenderDeviceContext",
		InstanceMembers
	);

	private static readonly PropertyInfo? CompositorOptionsProperty =
		typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowOptions).GetProperty("CompositorOptions", InstanceMembers);

	private static readonly FieldInfo? HostOptionsField = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetField(
		"_options",
		InstanceMembers
	);

	private static readonly FieldInfo? HostDisposedField = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetField(
		"_isDisposed",
		InstanceMembers
	);

	private static readonly FieldInfo? HostClosingField = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetField(
		"_hasNativeWindowCloseStarted",
		InstanceMembers
	);

	private static readonly MethodInfo? HostDisposeTargetMethod = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetMethod(
		"DisposeTarget",
		InstanceMembers
	);

	private static readonly MethodInfo? HostEnsureTargetMethod = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetMethod(
		"EnsureCompositionTargetLoaded",
		InstanceMembers
	);

	private static readonly FieldInfo? HostForceFullReplayField = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetField(
		"_forceFullWpfReplay",
		InstanceMembers
	);

	private static readonly MethodInfo? HostRequestRenderMethod = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetMethod(
		"RequestRenderAndWakeNativeLoop",
		InstanceMembers
	);

	private static readonly EventInfo? HostUpdateTickEvent = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetEvent(
		"UpdateTick",
		InstanceMembers
	);

	private static readonly MethodInfo? HostUpdateTickAddMethod = HostUpdateTickEvent?.GetAddMethod(true);

	private static readonly MethodInfo? HostUpdateTickRemoveMethod = HostUpdateTickEvent?.GetRemoveMethod(true);

	private static readonly FieldInfo? TargetDisposedField = typeof(System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget).GetField(
		"_isDisposed",
		InstanceMembers
	);

	private static readonly FieldInfo? ContextDeviceLossGenerationField = typeof(ProGPU.Backend.WgpuContext).GetField(
		"_deviceLossGeneration",
		InstanceMembers
	);

	private static readonly FieldInfo? StaticDeviceLossGenerationField = typeof(ProGPU.Backend.WgpuContext).GetField(
		"s_deviceLossGeneration",
		StaticMembers
	);

	private static readonly MethodInfo? RaiseDeviceLostMethod = typeof(ProGPU.Backend.WgpuContext).GetMethod(
		"RaiseWebGpuDeviceLost",
		StaticMembers
	);

	private static readonly string[] SoftwareAdapters = ["llvmpipe", "lavapipe", "softpipe", "swiftshader"];

	private static bool? _softwareRenderer;

	private static readonly FieldInfo? LifetimeField = typeof(ProGPU.Backend.WgpuContext).GetField(
		"_sharedDeviceLifetime",
		InstanceMembers
	);

	private static ProGPU.Backend.WgpuContext? _keeper;

	private static bool _keeperUnavailable;

	private static bool _shareDevice;

	private static volatile bool _shuttingDown;

	private static bool _diagnosticsSubscribed;

	private static readonly object GuardSync = new();

	private static readonly object ProbeSync = new();

	private static int _probeErrorType;

	private static string? _probeErrorMessage;

	private static readonly List<WeakReference<System.Windows.Media.ProGPU.ProGpuWpfWindowHost>> TrackedHosts = [];

	private static readonly ConditionalWeakTable<System.Windows.Media.ProGPU.ProGpuWpfWindowHost, HostGuard> HostGuards = new();

	private static readonly PropertyInfo? ImageAdapterProperty = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetProperty(
		"WpfImageSourceAdapter",
		InstanceMembers
	);

	private static readonly Type? BitmapAdapterType = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).Assembly.GetType(
		"System.Windows.Media.ProGPU.Composition.Mil.WpfBitmapSourceImageAdapter",
		false
	);

	private static readonly PropertyInfo? ReplayRegistrationProperty = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetProperty(
		"RenderDataSinkProviderRegistrationFactory",
		InstanceMembers
	);

	private static readonly FieldInfo? PopupHostField = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).Assembly
		.GetType("System.Windows.Media.ProGPU.WpfPortableNativePopupHost", false)
		?.GetField("_popupHost", InstanceMembers);

	private static readonly FieldInfo? RenderGateField = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetField(
		"VoidstrapRenderGate",
		StaticMembers
	);

	internal static readonly MethodInfo? HostConsumeRenderMethod = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetMethod(
		"ConsumeScheduledRenderRequest",
		InstanceMembers
	);

	private static readonly ConditionalWeakTable<System.Windows.Media.ProGPU.ProGpuWpfWindowHost, object> CoveredHosts = new();

	private static readonly object CoveredMarker = new();

	private const uint PopupAtlasSize = 4096;

	private const uint PopupGlyphAtlasSize = 2048;

	private static bool _imageAdapterFailed;

	private static bool _opaqueReported;
#endif

    internal const uint MaxSurfaceSize = 8192;

    internal static void StopForShutdown()
    {
#if CROSSPLAT
		_shuttingDown = true;
		DetachDiagnostics();
		foreach (System.Windows.Media.ProGPU.ProGpuWpfWindowHost host in SnapshotTrackedHosts())
		{
			if (HostGuards.TryGetValue(host, out HostGuard? guard))
				guard.Detach();
		}
		Dispatcher? dispatcher = Application.Current?.Dispatcher;
		if (dispatcher is null || dispatcher.CheckAccess() || dispatcher.HasShutdownFinished)
			InvalidateSharedKeeper();
#endif
    }

#if CROSSPLAT
	internal static System.Windows.Media.ProGPU.ProGpuWpfWindowHost? PopupHost(object? nativePopupHost) =>
		nativePopupHost is null ? null : PopupHostField?.GetValue(nativePopupHost) as System.Windows.Media.ProGPU.ProGpuWpfWindowHost;
#endif

    internal static nint NativePopupCocoaWindow(object? nativePopupHost)
    {
#if CROSSPLAT
		if (PopupHost(nativePopupHost)?.SilkWindow?.Native?.Cocoa is { } cocoa)
			return cocoa;
#endif
        return 0;
    }

    internal static void AttachPopupImageContext(object? nativePopupHost)
    {
#if CROSSPLAT
		if (nativePopupHost is System.Windows.Media.ProGPU.ProGpuWpfWindowHost directHost)
		{
			AttachRenderGuard(WithOwnImageContext(directHost));
			return;
		}
		if (PopupHost(nativePopupHost) is { } popupHost)
		{
			RaisePopupAtlasLimits(popupHost);
			AttachRenderGuard(WithOwnImageContext(popupHost));
		}
#endif
    }

    public static void Install()
    {
#if CROSSPLAT
		if (!Voidstrap.Utility.Platform.UsesLinuxHost && !OperatingSystem.IsMacOS())
			return;

		_shuttingDown = false;
		AttachDiagnostics();
		if (OperatingSystem.IsMacOS())
			InstallCoveredWindowGate();
		else
		{
			LinuxGameControllers.SkipSearch();
			LinuxWaylandGate.Install();
			LinuxSleepWatch.Start();
		}
		_shareDevice =
			Environment.GetEnvironmentVariable("VOIDSTRAP_SHARED_GPU_DEVICE") != "0"
			&& SharedContextProperty is not null
			&& !Voidstrap.Utility.LinuxStartup.SafeMode;
		if (!_shareDevice)
			App.Logger.WriteLine("LinuxSharedGpuDevice", "Every window gets its own GPU device");

		bool registered = System.Windows.Media.ProGPU.WpfPortableWindowActivation.TryRegisterPresentationFrameworkActivation(CreateHost);
		App.Logger.Write(
			registered ? LogSeverity.Info : LogSeverity.Warning,
			"LinuxSharedGpuDevice",
			registered
				? (_shareDevice ? "New windows reuse one GPU device" : "New windows use the Voidstrap host setup")
				: "The window activation service was unavailable, windows use the default host setup"
		);
#endif
    }

#if CROSSPLAT
	private static void InstallCoveredWindowGate()
	{
		const string LOG_IDENT = "LinuxSharedGpuDevice::InstallCoveredWindowGate";
		if (RenderGateField is null || HostConsumeRenderMethod is null || HostRequestRenderMethod is null)
		{
			App.Logger.WriteWarning(LOG_IDENT, "The renderer has no render gate, covered windows keep drawing");
			return;
		}
		RenderGateField.SetValue(null, (Func<System.Windows.Media.ProGPU.ProGpuWpfWindowHost, bool>)RenderUnlessCovered);
	}

	private static bool RenderUnlessCovered(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		const string LOG_IDENT = "LinuxSharedGpuDevice::RenderUnlessCovered";
		if (host.HasPresentedFrame && Voidstrap.Platform.MacOS.MacOSWindow.IsOccluded(host.SilkWindow?.Native?.Cocoa ?? 0))
		{
			if (!CoveredHosts.TryGetValue(host, out _))
			{
				CoveredHosts.Add(host, CoveredMarker);
				App.Logger.WriteLine(LOG_IDENT, "Paused drawing " + host.SilkWindow?.Title + " while it is covered");
			}
			HostConsumeRenderMethod!.Invoke(host, null);
			return false;
		}
		if (CoveredHosts.Remove(host))
		{
			App.Logger.WriteLine(LOG_IDENT, "Resumed drawing " + host.SilkWindow?.Title);
			HostRequestRenderMethod!.Invoke(host, null);
		}
		return true;
	}

	private static System.Windows.Media.ProGPU.ProGpuWpfWindowHost CreateHost(object window)
	{
		if (OperatingSystem.IsMacOS() && window is System.Windows.Window macWindow)
			macWindow.Closed += OnMacWindowClosed;
		if (Voidstrap.Utility.Platform.UsesLinuxHost && window is System.Windows.Window created)
			LinuxGpuMessages.Watch(created);
		if (window is System.Windows.Window wpf && !RoundedWindowChrome.IsOverlaySurface(wpf))
		{
			LinuxWindowSize.RespectLimits(wpf);
			LinuxLauncherTile.Prepare(wpf);
			LinuxInterfaceScale.PrepareWindow(wpf);
			LinuxTextGuard.PrepareWindow(wpf);
		}
		try
		{
			return CreateTunedHost(window);
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "The tuned window host failed, falling back to the default host: " + ex.Message);
			_shareDevice = false;
			return AttachRenderGuard(
				WithOwnImageContext(
					new System.Windows.Media.ProGPU.ProGpuWpfWindowHost(
						ApplySurfaceOptions(System.Windows.Media.ProGPU.WpfPortableWindowActivation.CreateHostOptions(window), window)
					)
				)
			);
		}
	}

	private static void OnMacWindowClosed(object? sender, EventArgs e)
	{
		if (sender is not System.Windows.Window window)
			return;
		window.Closed -= OnMacWindowClosed;
		LinuxWindowMemory.ReleaseAfterClose(window, window.ShowInTaskbar);
	}

	private static System.Windows.Media.ProGPU.ProGpuWpfWindowOptions ApplySurfaceOptions(
		System.Windows.Media.ProGPU.ProGpuWpfWindowOptions options,
		object window
	)
	{
		if (Voidstrap.Utility.Platform.UsesLinuxHost)
			NeverWaitForDisplay(options);
		if (
			Voidstrap.Utility.Platform.UsesLinuxHost
			&& Voidstrap.Platform.Linux.LinuxSteamOS.Current.IsGameMode
			&& window is System.Windows.Window wpf
			&& !RoundedWindowChrome.IsOverlaySurface(wpf)
		)
			options.TransparentFramebuffer = false;
		if (Voidstrap.Utility.LinuxStartup.OpaqueWindows && options.TransparentFramebuffer)
		{
			options.TransparentFramebuffer = false;
			if (!_opaqueReported)
			{
				_opaqueReported = true;
				App.Logger.WriteLine(
					"LinuxSharedGpuDevice",
					"Windows use opaque surfaces on the "
						+ Voidstrap.Utility.LinuxStartup.ActiveStage
						+ " renderer stage, overlays lose transparency on this graphics setup"
				);
			}
		}
		return options;
	}

	// The desktop never asks for frames from a window it does not show, such as one behind a fullscreen game. Waiting
	// for the display there froze the whole app, so the dock, its shortcut and every notification stopped responding.
	private static void NeverWaitForDisplay(System.Windows.Media.ProGPU.ProGpuWpfWindowOptions options)
	{
		options.VSync = false;
	}

	private static System.Windows.Media.ProGPU.ProGpuWpfWindowHost CreateTunedHost(object window)
	{
		LinuxAnimationParity.ForgetDroppedFrame();
		System.Windows.Media.ProGPU.ProGpuWpfWindowOptions options = ApplySurfaceOptions(
			System.Windows.Media.ProGPU.WpfPortableWindowActivation.CreateHostOptions(window),
			window
		);
		if (Voidstrap.Utility.Platform.UsesLinuxHost)
			ApplyCompositorOptions(options);
		if (_shareDevice)
		{
			try
			{
				ProGPU.Backend.WgpuContext? owner = ResolveOwner();
				if (owner is not null)
					SharedContextProperty!.SetValue(options, owner);
			}
			catch (Exception ex)
			{
				App.Logger.WriteWarning("LinuxSharedGpuDevice", "Could not share the GPU device: " + ex.Message);
			}
		}

		System.Windows.Media.ProGPU.ProGpuWpfWindowHost host = AttachRenderGuard(WithOwnImageContext(new(options)));
		if (Voidstrap.Utility.Platform.UsesLinuxHost)
		{
			LinuxWindowErrors.Contain(host);
			LinuxWindowReveal.Prepare(window, host);
			LinuxModalWindows.Prepare(window, host);
			if (window is System.Windows.Window wpf)
				LinuxLauncherTile.ApplyLimitsBeforeShow(wpf, host);
		}
		else if (OperatingSystem.IsMacOS())
		{
			LinuxWindowReveal.PrepareMac(window, host);
		}
		return host;
	}

	private static System.Windows.Media.ProGPU.ProGpuWpfWindowHost WithOwnImageContext(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (ImageAdapterProperty is not null && BitmapAdapterType is not null && !_imageAdapterFailed)
		{
			try
			{
				object adapter = DispatchProxy.Create(ImageAdapterProperty.PropertyType, typeof(HostImageAdapter));
				((HostImageAdapter)adapter).Attach(host, Activator.CreateInstance(BitmapAdapterType)!);
				ImageAdapterProperty.SetValue(host, adapter);
			}
			catch (Exception ex)
			{
				_imageAdapterFailed = true;
				App.Logger.WriteWarning("LinuxSharedGpuDevice", "Images keep the default texture context: " + ex.Message);
			}
		}

		try
		{
			if (ReplayRegistrationProperty?.GetValue(host) is Delegate registration)
			{
				Type[] types = ReplayRegistrationProperty.PropertyType.GetGenericArguments();
				MethodInfo wrap = typeof(LinuxSharedGpuDevice)
					.GetMethod(nameof(WrapReplay), BindingFlags.NonPublic | BindingFlags.Static)!
					.MakeGenericMethod(types[0], types[1]);
				ReplayRegistrationProperty.SetValue(host, wrap.Invoke(null, [registration, host]));
			}
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "Could not attach the frame safety guard: " + ex.Message);
		}
		return host;
	}

	private static Func<TFrame, TAdapter, IDisposable?> WrapReplay<TFrame, TAdapter>(
		Func<TFrame, TAdapter, IDisposable?> registration,
		System.Windows.Media.ProGPU.ProGpuWpfWindowHost host
	)
	{
		return (frame, adapter) =>
		{
			ProGPU.Backend.WgpuContext? context = host.CompositionTarget?.Context;
			if (context is null || context.IsDisposed || context.IsDeviceLost)
				return new ReplayScope(host, registration(frame, adapter), null);
			ProGPU.Backend.WgpuContext.CurrentContextScope scope = ProGPU.Backend.WgpuContext.PushCurrent(context);
			try
			{
				return new ReplayScope(host, registration(frame, adapter), scope);
			}
			catch
			{
				scope.Dispose();
				throw;
			}
		};
	}

	private sealed class ReplayScope(
		System.Windows.Media.ProGPU.ProGpuWpfWindowHost host,
		IDisposable? registration,
		ProGPU.Backend.WgpuContext.CurrentContextScope? scope
	) : IDisposable
	{
		public void Dispose()
		{
			try
			{
				registration?.Dispose();
			}
			finally
			{
				scope?.Dispose();
				ValidateHostBeforePresent(host);
				LinuxOverlayCutout.BeforePresent(host);
			}
		}
	}

	public class HostImageAdapter : DispatchProxy
	{
		private System.Windows.Media.ProGPU.ProGpuWpfWindowHost? _host;
		private object? _inner;
		private readonly ConditionalWeakTable<ImageSource, SteadyImage> _steadyImages = new();

		private sealed record SteadyImage(ProGPU.Backend.WgpuContext Context, object Image, int Version);

		private static readonly ConditionalWeakTable<System.Windows.Media.Imaging.WriteableBitmap, PictureVersion> PictureVersions = new();

		private sealed class PictureVersion
		{
			internal int Number { get; private set; }

			internal void Advance(object? sender, EventArgs e) => Number++;
		}

		// The renderer copies and compares every picture that can change for each frame of the window, even while it stays
		// the same. This tells whether it changed since the last time, a frozen picture never does.
		private static bool TryGetVersion(ImageSource source, out int version)
		{
			version = 0;
			if (source.IsFrozen)
				return true;
			if (source is not System.Windows.Media.Imaging.WriteableBitmap picture || !Voidstrap.Utility.Platform.UsesLinuxHost)
				return false;
			version = PictureVersions
				.GetValue(
					picture,
					static created =>
					{
						PictureVersion watched = new();
						created.Changed += watched.Advance;
						return watched;
					}
				)
				.Number;
			return true;
		}

		internal void Attach(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host, object inner)
		{
			_host = host;
			_inner = inner;
		}

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			if (targetMethod is null || _inner is null)
				return null;
			ProGPU.Backend.WgpuContext? context = _host?.CompositionTarget?.Context;
			if (context is null || context.IsDisposed || context.IsDeviceLost)
				return targetMethod.Name == "AdaptImageSource" ? null : targetMethod.Invoke(_inner, args);
			using (ProGPU.Backend.WgpuContext.PushCurrent(context))
			{
				int version = 0;
				ImageSource? steady =
					targetMethod.Name == "AdaptImageSource" && args is [ImageSource source] && TryGetVersion(source, out version)
						? source
						: null;
				if (
					steady is not null
					&& _steadyImages.TryGetValue(steady, out SteadyImage? cached)
					&& ReferenceEquals(cached.Context, context)
					&& cached.Version == version
					&& !context.IsDeviceLost
				)
					return cached.Image;
				object? image = targetMethod.Invoke(_inner, args);
				if (Voidstrap.Utility.Platform.UsesLinuxHost)
					LinuxWindowImages.Track(context, image);
				if (steady is not null && image is not null)
					_steadyImages.AddOrUpdate(steady, new SteadyImage(context, image, version));
				return image;
			}
		}
	}

	private static void ApplyCompositorOptions(System.Windows.Media.ProGPU.ProGpuWpfWindowOptions options)
	{
		if (CompositorOptionsProperty is null)
			return;

		try
		{
			ProGPU.Scene.CompositorOptions current =
				CompositorOptionsProperty.GetValue(options) as ProGPU.Scene.CompositorOptions ?? ProGPU.Scene.CompositorOptions.Default;
			// Pointer hits are resolved on the UI thread, and keeping the GPU index makes every clipped picture stall the frame.
			ProGPU.Scene.CompositorOptions tuned = current with { EnableGpuHitTesting = false };
			if (!Voidstrap.Utility.Platform.IsLinux)
				tuned = tuned with { PathAtlasSize = Math.Max(current.PathAtlasSize, MaxSurfaceSize) };
			if (IsSoftwareRenderer())
				tuned = tuned with { PrimarySampleCount = 1 };
			CompositorOptionsProperty.SetValue(options, tuned);
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "Could not tune the window renderer: " + ex.Message);
		}
	}

	private static void RaisePopupAtlasLimits(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (HostOptionsField?.GetValue(host) is not System.Windows.Media.ProGPU.ProGpuWpfWindowOptions options)
			return;
		if (Voidstrap.Utility.Platform.UsesLinuxHost)
			NeverWaitForDisplay(options);
		if (CompositorOptionsProperty is null)
			return;

		try
		{
			ProGPU.Scene.CompositorOptions current =
				CompositorOptionsProperty.GetValue(options) as ProGPU.Scene.CompositorOptions ?? ProGPU.Scene.CompositorOptions.Default;
			CompositorOptionsProperty.SetValue(
				options,
				current with
				{
					PathAtlasSize = Math.Max(current.PathAtlasSize, PopupAtlasSize),
					GlyphAtlasSize = Math.Max(current.GlyphAtlasSize, PopupGlyphAtlasSize),
				}
			);
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "Could not raise the popup atlas limits: " + ex.Message);
		}
	}

	private static bool IsSoftwareRenderer()
	{
		if (ProGPU.Backend.WgpuContext.TryGetFirstActiveContext(out ProGPU.Backend.WgpuContext? context))
		{
			string adapter = context.AdapterName ?? string.Empty;
			bool software = Array.Exists(SoftwareAdapters, name => adapter.Contains(name, StringComparison.OrdinalIgnoreCase));
			LinuxUiPerformance.Renderer(adapter, software);
			if (_softwareRenderer != software)
			{
				_softwareRenderer = software;
				if (software)
					App.Logger.WriteLine(
						"LinuxSharedGpuDevice",
						"Rendering on the CPU through " + adapter + ", windows skip multisampling to stay responsive"
					);
				else
					App.Logger.WriteLine(
						"LinuxSharedGpuDevice",
						"Rendering on the GPU through "
							+ (adapter.Length > 0 ? adapter : "an unnamed adapter")
							+ " with "
							+ context.AdapterBackendType
					);
			}
			return software;
		}

		if (_softwareRenderer is bool known)
			return known;

		bool guess = Voidstrap.Utility.LinuxStartup.ActiveStage == "software" || !HasRenderNode();
		if (guess && Voidstrap.Utility.LinuxStartup.ActiveStage == "software")
			LinuxUiPerformance.Renderer("software fallback", true);
		if (guess)
			App.Logger.WriteLine("LinuxSharedGpuDevice", "No GPU render node was found, windows skip multisampling to stay responsive");
		return guess;
	}

	private static bool HasRenderNode()
	{
		try
		{
			return System.IO.Directory.Exists("/dev/dri") && System.IO.Directory.GetFiles("/dev/dri", "renderD*").Length > 0;
		}
		catch (Exception)
		{
			return true;
		}
	}

	internal static bool CanHostRender(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (IsShuttingDown() || IsHostClosedOrDisposed(host) || !IsNativeWindowLive(host))
			return false;

		System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget? target = host.CompositionTarget;
		if (target is null)
		{
			ClearStaleSharedContext(host);
			if (Voidstrap.Utility.Platform.UsesLinuxHost)
			{
				RefreshSharedContext(host);
				if (_lastFailedOpen != 0 && HostGuards.TryGetValue(host, out HostGuard? waiting) && !HasDevice())
					return !waiting.WaitForDevice();
			}
			return true;
		}
		if (IsTargetDisposed(target))
			return false;

		ProGPU.Backend.WgpuContext? context = target.Context;
		if (context is null || !IsContextHealthy(context, out _))
			return false;

		return true;
	}

	internal static bool IsWaitingToRecover(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host) =>
		HostGuards.TryGetValue(host, out HostGuard? guard) && guard.IsWaiting;

	internal static bool TryRecoverHost(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (IsShuttingDown() || IsHostClosedOrDisposed(host) || !IsNativeWindowLive(host))
		{
			DetachTargetQuietly(host);
			return false;
		}

		System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget? target = host.CompositionTarget;
		if (target is null)
		{
			ClearStaleSharedContext(host);
			return true;
		}

		ProGPU.Backend.WgpuContext? context = target.Context;
		if (context is not null && !IsTargetDisposed(target) && IsContextHealthy(context, out _))
			return true;

		if (context is not null)
			MarkLostDeviceForContext(context, "WebGPU device became unavailable");
		ClearStaleSharedContext(host);
		DetachBeforeRecovery(host);
		if (!HostGuards.TryGetValue(host, out HostGuard? guard))
			return false;
		return guard.ScheduleRecovery();
	}

	private static System.Windows.Media.ProGPU.ProGpuWpfWindowHost AttachRenderGuard(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (HostGuards.TryGetValue(host, out _))
			return host;

		HostGuard guard = new(host);
		HostGuards.Add(host, guard);
		lock (GuardSync)
		{
			TrackedHosts.RemoveAll(static entry => !entry.TryGetTarget(out _));
			TrackedHosts.Add(new WeakReference<System.Windows.Media.ProGPU.ProGpuWpfWindowHost>(host));
		}
		return host;
	}

	private static System.Windows.Media.ProGPU.ProGpuWpfWindowHost[] SnapshotTrackedHosts()
	{
		lock (GuardSync)
		{
			List<System.Windows.Media.ProGPU.ProGpuWpfWindowHost> active = new(TrackedHosts.Count);
			for (int index = TrackedHosts.Count - 1; index >= 0; index--)
			{
				if (TrackedHosts[index].TryGetTarget(out System.Windows.Media.ProGPU.ProGpuWpfWindowHost? host))
					active.Add(host);
				else
					TrackedHosts.RemoveAt(index);
			}
			return [.. active];
		}
	}

	private static void AttachDiagnostics()
	{
		if (_diagnosticsSubscribed)
			return;
		_diagnosticsSubscribed = true;
		ProGPU.Backend.WgpuContext.OnWebGpuDeviceLost += OnWebGpuDeviceLost;
		ProGPU.Backend.WgpuContext.OnWebGpuError += OnWebGpuError;
		if (Voidstrap.Utility.Platform.UsesLinuxHost)
			ProGPU.Backend.WgpuContext.Disposing += LinuxWindowImages.Release;
	}

	private static void DetachDiagnostics()
	{
		if (!_diagnosticsSubscribed)
			return;
		_diagnosticsSubscribed = false;
		ProGPU.Backend.WgpuContext.OnWebGpuDeviceLost -= OnWebGpuDeviceLost;
		ProGPU.Backend.WgpuContext.OnWebGpuError -= OnWebGpuError;
		if (Voidstrap.Utility.Platform.UsesLinuxHost)
			ProGPU.Backend.WgpuContext.Disposing -= LinuxWindowImages.Release;
	}

	private static void OnWebGpuDeviceLost(Silk.NET.WebGPU.DeviceLostReason reason, string message)
	{
		if (_shuttingDown)
			return;
		App.Logger?.WriteWarning(
			"LinuxSharedGpuDevice",
			"WebGPU device lost (" + reason + "): " + (string.IsNullOrWhiteSpace(message) ? "no details" : message)
		);
		if (Voidstrap.Utility.Platform.UsesLinuxHost)
		{
			LinuxFrameStall.ExpectFrame();
			App.Logger?.WriteWarning("LinuxSharedGpuDevice", "Windows before the loss: " + LinuxGpuMessages.DescribeRecentWindows());
		}
		DispatchRecoveryForLostHosts();
	}

	private static void OnWebGpuError(Silk.NET.WebGPU.ErrorType type, string message)
	{
		if (_shuttingDown)
			return;
		bool deviceLost =
			type == Silk.NET.WebGPU.ErrorType.DeviceLost
			|| (!string.IsNullOrWhiteSpace(message)
				&& (message.Contains("device is lost", StringComparison.OrdinalIgnoreCase)
					|| message.Contains("device lost", StringComparison.OrdinalIgnoreCase)));
		if (!deviceLost)
		{
			if (
				Voidstrap.Utility.Platform.UsesLinuxHost
				&& (type == Silk.NET.WebGPU.ErrorType.OutOfMemory
					|| message?.Contains("Not enough memory left", StringComparison.OrdinalIgnoreCase) == true)
			)
				RedrawAfterShortage();
			else if (
				message?.Contains("SurfaceConfigure", StringComparison.OrdinalIgnoreCase) == true
				&& Interlocked.Exchange(ref _refusalLogged, 1) == 0
			)
				App.Logger?.WriteWarning("LinuxSharedGpuDevice", "The graphics driver refused a window: " + message.ReplaceLineEndings(" "));
			return;
		}

		App.Logger?.WriteWarning(
			"LinuxSharedGpuDevice",
			"WebGPU reported device loss (" + type + "): " + (string.IsNullOrWhiteSpace(message) ? "no details" : message)
		);
		bool notified = false;
		try
		{
			if (RaiseDeviceLostMethod is not null)
			{
				RaiseDeviceLostMethod.Invoke(null, [Silk.NET.WebGPU.DeviceLostReason.Unknown, message ?? string.Empty]);
				notified = true;
			}
		}
		catch (Exception)
		{
		}
		if (!notified)
			DispatchRecoveryForLostHosts();
	}

	// Whatever could not be drawn while video memory was full stays missing, even once there is room again. Only a new
	// device brings all of it back.
	private static void RedrawAfterShortage()
	{
		Dispatcher? dispatcher = Application.Current?.Dispatcher;
		if (
			dispatcher is null
			|| dispatcher.HasShutdownStarted
			|| dispatcher.HasShutdownFinished
			|| Interlocked.Exchange(ref _shortageQueued, 1) != 0
		)
			return;
		try
		{
			_ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(QueueShortageRetry));
		}
		catch (Exception)
		{
			Volatile.Write(ref _shortageQueued, 0);
		}
	}

	private static void QueueShortageRetry()
	{
		if (_lastShortageRetry != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastShortageRetry) > ShortageOverAfter)
			_shortageRetries = 0;
		if (_shortageRetries >= ShortageRetrySeconds.Length)
		{
			Volatile.Write(ref _shortageQueued, 0);
			return;
		}
		int seconds = ShortageRetrySeconds[_shortageRetries++];
		App.Logger?.WriteWarning("LinuxSharedGpuDevice", "Video memory is full, drawing every window again in " + seconds + " s");
		DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(seconds) };
		timer.Tick += delegate
		{
			timer.Stop();
			_lastShortageRetry = System.Diagnostics.Stopwatch.GetTimestamp();
			Volatile.Write(ref _shortageQueued, 0);
			ReplaceDevice("Video memory was full");
		};
		timer.Start();
	}

	internal static void ReplaceDevice(string reason)
	{
		foreach (System.Windows.Media.ProGPU.ProGpuWpfWindowHost host in SnapshotTrackedHosts())
		{
			if (host.CompositionTarget?.Context is { } context)
				MarkLostDeviceForContext(context, reason);
		}
		RecoverLostHostsOnDispatcher();
	}

	private static void InvalidateSharedKeeper()
	{
		ProGPU.Backend.WgpuContext? keeper = Interlocked.Exchange(ref _keeper, null);
		if (keeper is null)
			return;
		ReleaseKeeper(keeper);
	}

	private static void DispatchRecoveryForLostHosts()
	{
		Dispatcher? dispatcher = Application.Current?.Dispatcher;
		if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
			return;
		// On Linux the loss is reported from inside the draw call that failed, and that call still uses the window's render
		// target. It may only be replaced once the call has returned.
		if (!Voidstrap.Utility.Platform.UsesLinuxHost && dispatcher.CheckAccess())
		{
			RecoverLostHostsOnDispatcher();
			return;
		}
		try
		{
			_ = dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(RecoverLostHostsOnDispatcher));
		}
		catch (Exception)
		{
		}
	}

	private static void RecoverLostHostsOnDispatcher()
	{
		if (IsShuttingDown())
			return;
		ProGPU.Backend.WgpuContext? keeper = _keeper;
		if (keeper is not null && (keeper.IsDisposed || keeper.IsDeviceLost || !IsNativeDeviceAlive(keeper, out _)))
			InvalidateSharedKeeper();
		foreach (System.Windows.Media.ProGPU.ProGpuWpfWindowHost host in SnapshotTrackedHosts())
		{
			if (IsHostClosedOrDisposed(host))
				continue;
			ClearStaleSharedContext(host);
			ProGPU.Backend.WgpuContext? context = host.CompositionTarget?.Context;
			if (context is null || IsContextHealthy(context, out _))
				continue;
			MarkLostDeviceForContext(context, "WebGPU device lost");
			DetachBeforeRecovery(host);
			if (HostGuards.TryGetValue(host, out HostGuard? guard))
				_ = guard.ScheduleRecovery();
		}
	}

	private static bool IsShuttingDown()
	{
		if (_shuttingDown)
			return true;
		Dispatcher? dispatcher = Application.Current?.Dispatcher;
		return dispatcher is not null && (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished);
	}

	internal static void ResumeDrawing(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (!IsShuttingDown() && !IsHostClosedOrDisposed(host) && IsNativeWindowLive(host))
			HostRequestRenderMethod?.Invoke(host, null);
	}

	private static bool IsHostClosedOrDisposed(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host) =>
		HostDisposedField?.GetValue(host) is true || HostClosingField?.GetValue(host) is true;

	private static bool IsTargetDisposed(System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget target) =>
		TargetDisposedField?.GetValue(target) is true;

	private static bool IsNativeWindowLive(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (!Voidstrap.Utility.Platform.UsesLinuxHost)
			return true;
		try
		{
			Silk.NET.Windowing.IWindow? nativeWindow = host.SilkWindow;
			if (nativeWindow is null)
				return true;
			if (nativeWindow.IsClosing)
				return false;
			if (nativeWindow.Native?.X11 is { } x11 && x11.Window != 0)
				return Voidstrap.Platform.Linux.LinuxWindowInterop.IsLiveWindow((nint)x11.Window);
		}
		catch (Exception)
		{
			return false;
		}
		return true;
	}

	private static unsafe bool IsContextHealthy(ProGPU.Backend.WgpuContext context, out string? reason)
	{
		reason = null;
		if (context.IsDisposed)
		{
			reason = "context disposed";
			return false;
		}
		if (context.IsDeviceLost)
		{
			reason = "context marked lost";
			return false;
		}
		if (context.Device == null)
		{
			reason = "device handle missing";
			return false;
		}
		if (context.Surface == null)
		{
			reason = "surface handle missing";
			return false;
		}
		if (context.BackendKind != ProGPU.Backend.WgpuBackendKind.SilkNative)
			return true;
		return IsNativeDeviceAlive(context, out reason);
	}

	private static unsafe bool IsNativeDeviceAlive(ProGPU.Backend.WgpuContext context, out string? reason)
	{
		reason = null;
		lock (context.RenderLock)
		{
			if (context.IsDisposed)
			{
				reason = "context disposed";
				return false;
			}
			if (context.IsDeviceLost)
			{
				reason = "context marked lost";
				return false;
			}
			if (context.BackendKind != ProGPU.Backend.WgpuBackendKind.SilkNative)
				return true;
			Silk.NET.WebGPU.WebGPU? wgpu = context.Wgpu;
			Silk.NET.WebGPU.Device* device = context.Device;
			if (wgpu is null || device == null)
			{
				reason = "device unavailable";
				return false;
			}

			lock (ProbeSync)
			{
				_probeErrorType = (int)Silk.NET.WebGPU.ErrorType.NoError;
				_probeErrorMessage = null;
				wgpu.DevicePushErrorScope(device, Silk.NET.WebGPU.ErrorFilter.Validation);
				Silk.NET.WebGPU.CommandEncoder* encoder = wgpu.DeviceCreateCommandEncoder(device, (Silk.NET.WebGPU.CommandEncoderDescriptor*)null);
				if (encoder != null)
					wgpu.CommandEncoderRelease(encoder);
				Silk.NET.WebGPU.PfnErrorCallback callback = new(&OnProbeError);
				wgpu.DevicePopErrorScope(device, callback, null);
				if (_probeErrorType == (int)Silk.NET.WebGPU.ErrorType.NoError)
					return true;
				reason = string.IsNullOrWhiteSpace(_probeErrorMessage)
					? "error " + (Silk.NET.WebGPU.ErrorType)_probeErrorType
					: _probeErrorMessage;
				return false;
			}
		}
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static unsafe void OnProbeError(Silk.NET.WebGPU.ErrorType type, byte* message, void* userData)
	{
		_probeErrorType = (int)type;
		_probeErrorMessage = message == null ? null : Marshal.PtrToStringUTF8((nint)message);
	}

	private static unsafe void MarkLostDeviceForContext(ProGPU.Backend.WgpuContext lostContext, string reason)
	{
		if (lostContext.IsDeviceLost)
			return;
		nint lostDevice = (nint)lostContext.Device;
		if (ContextDeviceLossGenerationField is not null && StaticDeviceLossGenerationField is not null)
		{
			try
			{
				long generation = (long)StaticDeviceLossGenerationField.GetValue(null)!;
				long stale = generation - 1;
				ContextDeviceLossGenerationField.SetValue(lostContext, stale);
				if (lostDevice != 0)
				{
					ProGPU.Backend.WgpuContext? keeper = _keeper;
					if (keeper is not null && (nint)keeper.Device == lostDevice)
						ContextDeviceLossGenerationField.SetValue(keeper, stale);
					foreach (ProGPU.Backend.WgpuContext active in ProGPU.Backend.WgpuContext.ActiveContexts)
					{
						if ((nint)active.Device == lostDevice)
							ContextDeviceLossGenerationField.SetValue(active, stale);
					}
				}
				return;
			}
			catch (Exception)
			{
			}
		}

		try
		{
			RaiseDeviceLostMethod?.Invoke(null, [Silk.NET.WebGPU.DeviceLostReason.Unknown, reason]);
		}
		catch (Exception)
		{
		}
	}

	private static void ClearStaleSharedContext(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (HostOptionsField is null || SharedContextProperty is null)
			return;
		try
		{
			object? options = HostOptionsField.GetValue(host);
			if (options is null)
				return;
			if (SharedContextProperty.GetValue(options) is ProGPU.Backend.WgpuContext shared && (shared.IsDisposed || shared.IsDeviceLost))
				SharedContextProperty.SetValue(options, null);
		}
		catch (Exception)
		{
		}
	}

	private static void RefreshSharedContext(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (!_shareDevice || HostOptionsField is null || SharedContextProperty is null)
			return;
		try
		{
			object? options = HostOptionsField.GetValue(host);
			if (options is null)
				return;
			if (SharedContextProperty.GetValue(options) is null)
			{
				ProGPU.Backend.WgpuContext? owner = ResolveOwner();
				if (owner is not null)
					SharedContextProperty.SetValue(options, owner);
			}
		}
		catch (Exception)
		{
		}
	}

	private static void DetachTargetQuietly(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (host.CompositionTarget is null || HostDisposeTargetMethod is null)
			return;
		try
		{
			HostDisposeTargetMethod.Invoke(host, null);
		}
		catch (Exception ex)
		{
			App.Logger?.WriteWarning("LinuxSharedGpuDevice", "Could not release a lost render target: " + ex.Message);
		}
	}

	// A window without a target opens a GPU device of its own, and the window whose loop runs the dispatcher stands still
	// without one. On Linux they keep the lost target until a new device is there to take over.
	private static void DetachBeforeRecovery(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (!Voidstrap.Utility.Platform.UsesLinuxHost)
			DetachTargetQuietly(host);
	}

	private static void ValidateHostBeforePresent(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (HostGuards.TryGetValue(host, out HostGuard? guard))
		{
			guard.ValidateBeforePresent();
			return;
		}
		if (IsShuttingDown() || IsHostClosedOrDisposed(host) || !IsNativeWindowLive(host))
		{
			DetachTargetQuietly(host);
			return;
		}
		System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget? target = host.CompositionTarget;
		if (target is null)
			return;
		if (IsTargetDisposed(target))
		{
			DetachTargetQuietly(host);
			return;
		}
		ProGPU.Backend.WgpuContext? context = target.Context;
		if (context is not null && !IsContextHealthy(context, out string? failure))
		{
			MarkLostDeviceForContext(context, failure ?? "Parent device is lost");
			ProGPU.Backend.WgpuContext? keeper = _keeper;
			if (keeper is not null && keeper.IsDeviceLost)
				InvalidateSharedKeeper();
			ClearStaleSharedContext(host);
			DetachTargetQuietly(host);
		}
	}

	private sealed class HostGuard
	{
		private readonly System.Windows.Media.ProGPU.ProGpuWpfWindowHost _host;
		private readonly EventHandler? _updateTickHandler;
		private volatile bool _detached;
		private int _recoveries;
		private bool _recoveryQueued;
		private long _lastRecovery;
		private int _slowRetries;
		private DispatcherTimer? _retry;
		private bool _keepsPicture;

		internal bool IsWaiting => _recoveryQueued && Voidstrap.Utility.Platform.UsesLinuxHost;

		internal HostGuard(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
		{
			_host = host;
			if (HostUpdateTickAddMethod is not null)
			{
				try
				{
					_updateTickHandler = OnHostUpdateTick;
					HostUpdateTickAddMethod.Invoke(_host, [_updateTickHandler]);
				}
				catch (Exception)
				{
					_updateTickHandler = null;
				}
			}
		}

		internal void Detach()
		{
			if (_detached)
				return;
			_detached = true;
			if (HostUpdateTickRemoveMethod is not null && _updateTickHandler is not null)
			{
				try
				{
					HostUpdateTickRemoveMethod.Invoke(_host, [_updateTickHandler]);
				}
				catch (Exception)
				{
				}
			}
		}

		private void OnHostUpdateTick(object? sender, EventArgs e)
		{
			if (_detached || IsHostClosedOrDisposed(_host))
			{
				Detach();
				return;
			}
			if (Voidstrap.Utility.Platform.UsesLinuxHost)
			{
				LinuxFrameStall.FinishAttempt();
				if (_host.CompositionTarget?.Context is { } context)
					LinuxGpuMessages.Attach(context);
			}
			if (_host.HasPresentedFrame && !_host.WpfRenderScheduler.HasPendingRenderRequest)
				return;
			ValidateBeforePresent();
		}

		internal void ValidateBeforePresent()
		{
			if (_detached)
			{
				DetachTargetQuietly(_host);
				return;
			}
			if (IsShuttingDown() || IsHostClosedOrDisposed(_host) || !IsNativeWindowLive(_host))
			{
				DetachTargetQuietly(_host);
				return;
			}
			if (!_keepsPicture && Voidstrap.Utility.Platform.UsesLinuxHost && _host.SilkWindow?.Native?.X11 is { } x11)
			{
				_keepsPicture = true;
				Voidstrap.Platform.Linux.LinuxWindowInterop.KeepOwnPicture((nint)x11.Window);
			}

			System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget? target = _host.CompositionTarget;
			if (target is null || IsWaiting)
				return;
			if (IsTargetDisposed(target))
			{
				DetachTargetQuietly(_host);
				return;
			}

			ProGPU.Backend.WgpuContext? context = target.Context;
			if (context is null || IsContextHealthy(context, out string? failure))
				return;

			App.Logger?.WriteWarning(
				"LinuxSharedGpuDevice",
				"Prevented surface presentation on a lost GPU device (" + (failure ?? "unknown") + "), rebuilding the render target"
			);
			MarkLostDeviceForContext(context, failure ?? "Parent device is lost");
			ProGPU.Backend.WgpuContext? keeper = _keeper;
			if (keeper is not null && keeper.IsDeviceLost)
				InvalidateSharedKeeper();
			ClearStaleSharedContext(_host);
			DetachBeforeRecovery(_host);
			_ = ScheduleRecovery();
		}

		internal bool ScheduleRecovery()
		{
			if (_detached || IsShuttingDown() || IsHostClosedOrDisposed(_host) || !IsNativeWindowLive(_host))
				return false;
			if (Voidstrap.Utility.Platform.UsesLinuxHost)
			{
				if (_recoveryQueued)
					return true;
				if (_lastRecovery != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastRecovery) > SettledAfter)
					_slowRetries = 0;
				_lastRecovery = System.Diagnostics.Stopwatch.GetTimestamp();
				if (KeepsLosingDevices())
					return RetryLater(SlowestRecoverySeconds, "keeps losing the GPU device");
			}
			else if (_recoveries >= MaxHostRecoveries)
			{
				App.Logger?.WriteWarning("LinuxSharedGpuDevice", "Stopped recreating a window render target after repeated GPU device losses");
				return false;
			}
			if (_recoveryQueued)
				return true;
			_recoveryQueued = true;
			_recoveries++;

			Dispatcher? dispatcher = Application.Current?.Dispatcher;
			if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
			{
				_recoveryQueued = false;
				return false;
			}
			try
			{
				_ = dispatcher.BeginInvoke(
					Voidstrap.Utility.Platform.UsesLinuxHost ? DispatcherPriority.Normal : DispatcherPriority.Background,
					new Action(WakeAfterRecovery)
				);
				return true;
			}
			catch (Exception)
			{
				_recoveryQueued = false;
				return false;
			}
		}

		// A window that stays without a device would be blank until Voidstrap restarts, so it keeps trying, only slower.
		private bool RetryLater(int slowestSeconds, string reason)
		{
			_recoveryQueued = true;
			int seconds = Math.Min(1 << Math.Min(_slowRetries++, 5), slowestSeconds);
			App.Logger?.WriteWarning("LinuxSharedGpuDevice", "'" + _host.SilkWindow?.Title + "' " + reason + ", trying again in " + seconds + " s");
			_retry ??= new DispatcherTimer(DispatcherPriority.Background);
			_retry.Interval = TimeSpan.FromSeconds(seconds);
			_retry.Tick -= OnRetry;
			_retry.Tick += OnRetry;
			_retry.Start();
			return true;
		}

		internal bool WaitForDevice() => _recoveryQueued || RetryLater(SlowestReopenSeconds, "has no GPU device yet");

		private void OnRetry(object? sender, EventArgs e)
		{
			_retry?.Stop();
			_lastRecovery = System.Diagnostics.Stopwatch.GetTimestamp();
			WakeAfterRecovery();
		}

		private void WakeAfterRecovery()
		{
			_recoveryQueued = false;
			if (_detached || IsShuttingDown() || IsHostClosedOrDisposed(_host) || !IsNativeWindowLive(_host))
				return;
			ClearStaleSharedContext(_host);
			if (Voidstrap.Utility.Platform.UsesLinuxHost)
			{
				if (
					_host.CompositionTarget is { } current
					&& !IsTargetDisposed(current)
					&& current.Context is { } context
					&& IsContextHealthy(context, out _)
				)
					return;
				if (!HasDevice())
				{
					_ = WaitForDevice();
					return;
				}
				DetachTargetQuietly(_host);
			}
			if (_host.CompositionTarget is null)
				RefreshSharedContext(_host);
			try
			{
				if (_host.CompositionTarget is null && HostEnsureTargetMethod is not null)
					_ = HostEnsureTargetMethod.Invoke(_host, null);
				HostForceFullReplayField?.SetValue(_host, true);
				HostRequestRenderMethod?.Invoke(_host, null);
			}
			catch (Exception ex)
			{
				App.Logger?.WriteWarning("LinuxSharedGpuDevice", "Could not rebuild a lost render target: " + ex.GetBaseException().Message);
				if (Voidstrap.Utility.Platform.UsesLinuxHost)
					_ = ScheduleRecovery();
			}
		}
	}

	private static ProGPU.Backend.WgpuContext? ResolveOwner()
	{
		ProGPU.Backend.WgpuContext? owner = FindOwner();
		if (owner is null && _adapterName is not null && Voidstrap.Utility.Platform.UsesLinuxHost && OpenDevice())
			owner = _keeper;
		return owner;
	}

	private static bool HasDevice() => (_shareDevice && FindOwner() is not null) || OpenDevice();

	// Opening a device takes a moment, so all windows together only get a few quick attempts in a row.
	internal static bool KeepsLosingDevices()
	{
		if (_lastOpen != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastOpen) > SettledAfter)
			_reopens = 0;
		return _reopens >= QuickReopens;
	}

	// A replacement is opened without any window, so nothing is taken apart before there really is a new device.
	private static bool OpenDevice()
	{
		if (_lastFailedOpen != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastFailedOpen) < ReopenPause)
			return false;
		if (KeepsLosingDevices() && System.Diagnostics.Stopwatch.GetElapsedTime(_lastOpen) < ReopenPause)
			return false;
		_reopens++;
		_lastOpen = System.Diagnostics.Stopwatch.GetTimestamp();
		ProGPU.Backend.WgpuContext device = new();
		try
		{
			device.Initialize(null!);
			if (_shareDevice && !_keeperUnavailable && device.AdapterName == _adapterName)
				_keeper = TryCreateKeeper(device);
			_lastFailedOpen = 0;
			return true;
		}
		catch (Exception ex)
		{
			_lastFailedOpen = System.Diagnostics.Stopwatch.GetTimestamp();
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "No new GPU device could be opened: " + ex.GetBaseException().Message.ReplaceLineEndings(" "));
			return false;
		}
		finally
		{
			device.Dispose();
		}
	}

	private static ProGPU.Backend.WgpuContext? FindOwner()
	{
		ProGPU.Backend.WgpuContext? keeper = _keeper;
		if (keeper is { IsDeviceLost: false, IsDisposed: false } && IsNativeDeviceAlive(keeper, out _))
			return keeper;

		if (keeper is not null)
		{
			InvalidateSharedKeeper();
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "The shared GPU device was lost, the next window starts a new one");
		}

		if (
			!ProGPU.Backend.WgpuContext.TryGetFirstActiveContext(out ProGPU.Backend.WgpuContext? owner)
			|| owner.IsDisposed
			|| owner.IsDeviceLost
			|| !IsNativeDeviceAlive(owner, out _)
		)
			return null;

		if (!_keeperUnavailable)
		{
			_keeper = TryCreateKeeper(owner);
			_adapterName = owner.AdapterName;
			if (_keeper is not null)
				App.Logger.WriteLine("LinuxSharedGpuDevice", "Keeping the " + owner.AdapterName + " device for every window");
			else
				_keeperUnavailable = true;
		}

		return _keeper ?? owner;
	}

	private static ProGPU.Backend.WgpuContext? TryCreateKeeper(ProGPU.Backend.WgpuContext owner)
	{
		try
		{
			object? lifetime = LifetimeField?.GetValue(owner);
			MethodInfo? acquire = lifetime?.GetType().GetMethod("Acquire", InstanceMembers);
			if (lifetime is null || acquire is null)
				return null;

			List<FieldInfo> fields = new(DeviceFields.Length);
			foreach (string name in DeviceFields)
			{
				FieldInfo? field = typeof(ProGPU.Backend.WgpuContext).GetField(name, InstanceMembers);
				if (field is null)
				{
					App.Logger.WriteWarning("LinuxSharedGpuDevice", "The renderer changed, no long lived device keeper");
					return null;
				}
				fields.Add(field);
			}

			ProGPU.Backend.WgpuContext keeper = new();
			foreach (FieldInfo field in fields)
				field.SetValue(keeper, field.GetValue(owner));
			LifetimeField!.SetValue(keeper, acquire.Invoke(lifetime, null));
			return keeper;
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "Could not keep the GPU device alive: " + ex.Message);
			return null;
		}
	}

	private static void ReleaseKeeper(ProGPU.Backend.WgpuContext keeper)
	{
		try
		{
			object? lifetime = LifetimeField?.GetValue(keeper);
			lifetime?.GetType().GetMethod("Release", InstanceMembers)?.Invoke(lifetime, null);
			LifetimeField?.SetValue(keeper, null);
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxSharedGpuDevice", "Could not release the old GPU device: " + ex.Message);
		}
	}
#endif
}
