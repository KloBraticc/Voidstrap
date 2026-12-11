using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public sealed class LinuxRosemaryRuntimeProvider : IRobloxRuntimeProvider
{
	private readonly IProcessService _processes;
	private readonly RuntimeKind _kind;
	private readonly RosemaryApplication _application;
	private readonly FeatureId _feature;

	public LinuxRosemaryRuntimeProvider(IProcessService processes, RuntimeKind kind)
	{
		_processes = processes ?? throw new ArgumentNullException(nameof(processes));
		_kind = kind;
		_application = kind == RuntimeKind.Studio ? RosemaryApplication.Studio : RosemaryApplication.Player;
		_feature = kind == RuntimeKind.Studio ? FeatureId.RobloxStudio : FeatureId.RobloxPlayer;
	}

	public RuntimeKind Kind => _kind;

	public CapabilityDescriptor PrerequisiteCapability => LinuxRosemary.IsSupportedHost
		? LinuxRosemary.IsRuntimeInstalled
			? new CapabilityDescriptor(_feature, CapabilityState.Experimental, "Roblox runs through Rosemary", null, true)
			: new CapabilityDescriptor(_feature, CapabilityState.RequiresExternalRuntime, "Rosemary is not installed. Voidstrap downloads it automatically on the first launch.", "Install Rosemary", true)
		: new CapabilityDescriptor(_feature, CapabilityState.Unavailable, "Rosemary only runs on x86_64 FreeBSD, this machine is " + RuntimeInformation.OSArchitecture);

	public Task<RuntimeInstallation> FindInstallationAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		string? runtime = LinuxRosemary.IsSupportedHost ? LinuxRosemary.RuntimeExecutable : null;
		if (runtime == null)
			return Task.FromResult(Unavailable(PrerequisiteCapability));
		RuntimeInstallation installation = new(
			_kind,
			"Rosemary",
			LinuxRosemary.InstalledRuntimeVersion,
			runtime,
			LinuxRosemary.Root,
			new CapabilityDescriptor(_feature, CapabilityState.Experimental, "Rosemary is available", null, true));
		return Task.FromResult(installation);
	}

	public async Task<OperationResult<LaunchSession>> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (request.Kind != _kind
			|| !RobloxDeeplink.TryExtract(request.Deeplink.AbsoluteUri, out Uri? deeplink)
			|| deeplink is null
			|| RobloxDeeplink.GetRuntimeKind(deeplink.AbsoluteUri) != _kind)
		{
			return OperationResult<LaunchSession>.Fail("RuntimeKindMismatch", "The requested runtime does not match the Rosemary provider");
		}

		if (!LinuxRosemary.IsSupportedHost)
			return OperationResult<LaunchSession>.Fail("RosemaryUnsupported", PrerequisiteCapability.Reason, CapabilityState.Unavailable);

		OperationResult<string> runtime = await LinuxRosemary.EnsureRuntimeAsync(LinuxSoberRuntimeProvider.StartupStatus, cancellationToken).ConfigureAwait(false);
		if (!runtime.Succeeded || runtime.Value is null)
		{
			return OperationResult<LaunchSession>.Fail(
				runtime.Failure?.Code ?? "RosemaryUnavailable",
				runtime.Failure?.Message ?? "Rosemary is not available",
				runtime.Failure?.State ?? CapabilityState.RequiresExternalRuntime);
		}

		OperationResult<string> application = await LinuxRosemary.EnsureRobloxAsync(_application, new RosemaryRobloxOptions(), LinuxSoberRuntimeProvider.StartupStatus, cancellationToken).ConfigureAwait(false);
		if (!application.Succeeded)
		{
			return OperationResult<LaunchSession>.Fail(
				application.Failure?.Code ?? "RosemaryLaunchFailed",
				application.Failure?.Message ?? "Roblox could not be prepared",
				application.Failure?.State ?? CapabilityState.Experimental);
		}

		if (LinuxRosemary.RunningProcessIds(_application).Count > 0
			&& !await LinuxRosemary.CloseAsync(_application, cancellationToken).ConfigureAwait(false))
		{
			return OperationResult<LaunchSession>.Fail(
				"RosemaryCloseFailed",
				"The current Rosemary session could not be closed before joining the requested server",
				CapabilityState.Experimental);
		}

		RuntimeInstallation installation = await FindInstallationAsync(cancellationToken).ConfigureAwait(false);
		List<string> arguments = ["run", LinuxRosemary.ApplicationPath(_application)];
		if (!string.IsNullOrWhiteSpace(request.Deeplink.AbsoluteUri) && !LinuxRosemary.IsPlaceholderLaunch(request.Deeplink.AbsoluteUri))
		{
			arguments.Add("-protocolString");
			arguments.Add(request.Deeplink.AbsoluteUri);
		}

		Dictionary<string, string> environment = new()
		{
			["ROSEMARY_PREFIX"] = LinuxRosemary.PrefixPath,
			["ROSEMARY_PREFIX_SETUP"] = "download",
			["LD_LIBRARY_PATH"] = string.Empty,
			["LD_PRELOAD"] = string.Empty
		};
		ProcessCommand command = new(runtime.Value, arguments, WorkingDirectory: LinuxRosemary.Root, CaptureOutput: false, Environment: environment);
		OperationResult<ProcessStartResult> result = await _processes.StartAsync(command, cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded || result.Value is null)
		{
			return OperationResult<LaunchSession>.Fail(
				result.Failure?.Code ?? "RosemaryLaunchFailed",
				result.Failure?.Message ?? "Rosemary did not start",
				result.Failure?.State ?? CapabilityState.Experimental);
		}

		return OperationResult<LaunchSession>.Success(new LaunchSession(
			_kind, "Rosemary", result.Value.ProcessId, DateTimeOffset.UtcNow, installation, false));
	}

	private RuntimeInstallation Unavailable(CapabilityDescriptor capability)
	{
		return new RuntimeInstallation(_kind, "Rosemary", null, null, null, capability);
	}
}
