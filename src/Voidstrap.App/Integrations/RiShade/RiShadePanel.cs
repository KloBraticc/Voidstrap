using System;
using System.Collections.Generic;
using System.Windows;

namespace Voidstrap.Integrations.RiShade
{
    public static class RiShadePanel
    {
        private static bool _isOpen;
        private static long _lastToggleTick;
        private static Window? _linuxPanel;
        private static IDisposable? _linuxTrackerLease;
        private static bool _returnFocusOnClose;

        public static IntPtr CurrentHwnd => IntPtr.Zero;

        public static bool IsOpen => _linuxPanel?.IsVisible == true || RiShadeManager.IsOverlayOpen;

        public static string? CurrentPresetPath => RiShadeManager.CurrentPresetPath;

        public static string? PreferredPresetPath => RiShadeManager.PreferredPresetPath;

        public static bool HasRuntime => RiShadeManager.HasRuntime;

        public static IReadOnlyList<string> AvailablePresets => RiShadeManager.GetAvailablePresets();

        public static bool SelectPreset(string presetPath) => RiShadeManager.SelectPreset(presetPath);

        public static event Action<bool>? OpenChanged;

        public static void Toggle(bool fromUi = false)
        {
            long now = Environment.TickCount64;
            if (!fromUi && now - _lastToggleTick < 250)
                return;
            _lastToggleTick = now;

            if (!App.Settings.Prop.RiShadeEnabled)
            {
                App.Logger.WriteLine("RiShadePanel", "Overlay toggle ignored because RiShade is turned off");
                return;
            }

            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                if (Voidstrap.Utility.LinuxRuntimeChoice.PlayerRuntime == Voidstrap.Utility.LinuxRuntimeChoice.Sober)
                {
                    App.Logger.WriteLine("RiShadePanel", LinuxRiShadeShaders.SoberUnsupportedMessage);
                    return;
                }
                ToggleLinuxPanel();
                return;
            }

            bool open = RiShadeManager.RequestOverlayToggle();
            App.Logger.WriteLine("RiShadePanel", RiShadeManager.HasRuntime
                ? (open ? "ReShade overlay open requested" : "ReShade overlay close requested")
                : "ReShade overlay requested, it opens as soon as Roblox is in the foreground and the ReShade runtime is ready");
        }

        private static void ToggleLinuxPanel()
        {
            Application? app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted)
                return;
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(ToggleLinuxPanel));
                return;
            }
            if (_linuxPanel != null)
            {
                _linuxPanel.Close();
                return;
            }
            RiShadeQuickPanel panel = new();
            _linuxPanel = panel;
            _returnFocusOnClose = true;
            _linuxTrackerLease = Voidstrap.Integrations.Overlays.RobloxWindowTracker.Acquire();
            panel.Closed += (_, _) =>
            {
                Voidstrap.Integrations.Overlays.RobloxWindowTracker.Changed -= OnLinuxGameWindowChanged;
                _linuxTrackerLease?.Dispose();
                _linuxTrackerLease = null;
                bool returnFocus = _returnFocusOnClose;
                _returnFocusOnClose = false;
                _linuxPanel = null;
                if (returnFocus)
                    Voidstrap.UI.PortableOverlay.ReturnFocus();
                NotifyOpenChanged(false);
            };
            Voidstrap.UI.PortableOverlay.Prepare(panel, compositeIntoGame: true);
            Voidstrap.Integrations.Overlays.RobloxWindowRect game = Voidstrap.Integrations.Overlays.RobloxWindowTracker.Current;
            if (game.Valid)
            {
                panel.Left = game.Left + 24;
                panel.Top = game.Top + Math.Max(0, (game.Height - panel.Height) / 2);
            }
            panel.Show();
            Voidstrap.UI.PortableOverlay.Handle(panel);
            Voidstrap.UI.PortableOverlay.Focus(panel);
            Voidstrap.Integrations.Overlays.RobloxWindowTracker.Changed += OnLinuxGameWindowChanged;
            NotifyOpenChanged(true);
        }

        private static void OnLinuxGameWindowChanged(object? sender, Voidstrap.Integrations.Overlays.RobloxWindowRect rect)
        {
            if (rect.Valid && rect.Foreground)
                return;
            Application? app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted)
                return;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_linuxPanel == null)
                    return;
                _returnFocusOnClose = false;
                _linuxPanel.Close();
            }));
        }

        internal static void Close()
        {
            _linuxPanel?.Close();
            _linuxPanel = null;
            RiShadeManager.RequestOverlayClose();
            NotifyOpenChanged(false);
        }

        internal static void NotifyOpenChanged(bool open)
        {
            if (_isOpen == open)
                return;
            _isOpen = open;
            OpenChanged?.Invoke(open);
        }
    }
}
