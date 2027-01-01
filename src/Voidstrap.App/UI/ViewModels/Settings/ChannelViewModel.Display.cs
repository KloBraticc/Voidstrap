using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace Voidstrap.UI.ViewModels.Settings;

public partial class ChannelViewModel
{
    public sealed record MonitorChoice(string DeviceName, string Name);

    public sealed record RefreshRateChoice(int Rate)
    {
        public string Name => $"{Rate} Hz";
    }

    private const int KeepResolutionSeconds = 15;

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private List<DisplayMode> _monitorModes = [];

    private MonitorChoice? _selectedMonitor;

    private DisplayMode? _currentMode;

    private bool _changingResolution;

    private ICommand? _identifyMonitorsCommand;

    public ICommand IdentifyMonitorsCommand => _identifyMonitorsCommand ??= new RelayCommand(DisplaySystem.IdentifyDisplays);

    public IReadOnlyList<MonitorChoice> Monitors { get; private set; } = [];

    public bool HasMultipleMonitors => Monitors.Count > 1;

    public IReadOnlyList<ResolutionChoice> Resolutions { get; private set; } = [];

    public IReadOnlyList<RefreshRateChoice> RefreshRates { get; private set; } = [];

    public MonitorChoice? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (value == null || value == _selectedMonitor)
                return;
            _selectedMonitor = value;
            OnPropertyChanged(nameof(SelectedMonitor));
            LoadSelectedMonitor();
        }
    }

    public ResolutionChoice? SelectedResolution
    {
        get => _currentMode == null ? null : new ResolutionChoice(_currentMode.Width, _currentMode.Height);
        set
        {
            if (value != null && value != SelectedResolution)
                QueueResolutionChange(value.Width, value.Height, _currentMode?.RefreshRate ?? 0);
        }
    }

    public RefreshRateChoice? SelectedRefreshRate
    {
        get => _currentMode == null ? null : new RefreshRateChoice(_currentMode.RefreshRate);
        set
        {
            if (value != null && _currentMode != null && value != SelectedRefreshRate)
                QueueResolutionChange(_currentMode.Width, _currentMode.Height, value.Rate);
        }
    }

    private void WatchDisplays(bool watch)
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        if (watch)
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(RefreshDisplays);

    private void RefreshDisplays()
    {
        if (!_disposed && !_suspended)
            LoadDisplays();
    }

    private void LoadDisplays()
    {
        List<DisplayInfo> displays = DisplaySystem.GetDisplays();
        DisplayInfo selected = displays.Find(display => display.DeviceName == _selectedMonitor?.DeviceName)
            ?? displays.Find(static display => display.IsPrimary)
            ?? displays[0];
        Monitors = displays.Select(CreateMonitorChoice).ToList();
        _selectedMonitor = CreateMonitorChoice(selected);
        OnPropertyChanged(nameof(Monitors));
        OnPropertyChanged(nameof(HasMultipleMonitors));
        OnPropertyChanged(nameof(SelectedMonitor));
        LoadSelectedMonitor();
        LoadInGameResolutions(displays);
    }

    private static MonitorChoice CreateMonitorChoice(DisplayInfo display)
    {
        string name = string.Format(Strings.Ui_Channel_Monitor_Name, display.Number);
        return new MonitorChoice(display.DeviceName, display.FriendlyName.Length > 0 ? name + ": " + display.FriendlyName : name);
    }

    private void LoadSelectedMonitor()
    {
        string? device = _selectedMonitor?.DeviceName;
        _currentMode = DisplaySystem.GetCurrentMode(device);
        _monitorModes = DisplaySystem.GetModes(device);
        if (_currentMode is { } current)
            _monitorModes.Add(current);
        Resolutions = _monitorModes
            .Select(static mode => new ResolutionChoice(mode.Width, mode.Height))
            .Distinct()
            .OrderByDescending(static choice => choice.Width)
            .ThenByDescending(static choice => choice.Height)
            .ToList();
        RefreshRates = _monitorModes
            .Where(mode => mode.Width == _currentMode?.Width && mode.Height == _currentMode.Height)
            .Select(static mode => new RefreshRateChoice(mode.RefreshRate))
            .Distinct()
            .OrderByDescending(static choice => choice.Rate)
            .ToList();
        OnPropertyChanged(nameof(Resolutions));
        OnPropertyChanged(nameof(RefreshRates));
        OnPropertyChanged(nameof(SelectedResolution));
        OnPropertyChanged(nameof(SelectedRefreshRate));
    }

    private void QueueResolutionChange(int width, int height, int preferredRate)
    {
        if (_changingResolution || _disposed)
            return;
        _changingResolution = true;
        string? device = _selectedMonitor?.DeviceName;
        _dispatcher.BeginInvoke(() => ChangeResolution(device, width, height, preferredRate), DispatcherPriority.Background);
    }

    private void ChangeResolution(string? device, int width, int height, int preferredRate)
    {
        const string LOG_IDENT = "ChannelViewModel::ChangeResolution";
        try
        {
            DisplayMode? previous = DisplaySystem.GetCurrentMode(device);
            DisplayMode? target = DisplaySystem.FindMode(device, width, height, preferredRate);
            int code = previous == null || target == null ? DisplaySystem.NotSupported : DisplaySystem.ApplyTemporaryMode(device, target);
            if (previous == null || target == null || code != DisplaySystem.Success)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"Could not switch to {width}x{height}: {DisplaySystem.DescribeError(code)}");
                Frontend.ShowMessageBox(string.Format(Strings.Ui_Channel_Resolution_Failed, $"{width} x {height}"), MessageBoxImage.Hand);
                return;
            }
            bool keep = false;
            try
            {
                keep = Frontend.ShowTimedConfirmation(Strings.Ui_Channel_Resolution_Keep, KeepResolutionSeconds);
            }
            finally
            {
                code = keep ? DisplaySystem.ApplyMode(device, target) : DisplaySystem.RestoreMode(device, previous);
                if (code != DisplaySystem.Success)
                    App.Logger.WriteWarning(LOG_IDENT, (keep ? "Could not save the resolution: " : "Could not restore the resolution: ") + DisplaySystem.DescribeError(code));
            }
            App.Logger.WriteLine(LOG_IDENT, keep ? "Kept " + target.DisplayName : "Went back to " + previous.DisplayName);
        }
        finally
        {
            _changingResolution = false;
            RefreshDisplays();
        }
    }
}
