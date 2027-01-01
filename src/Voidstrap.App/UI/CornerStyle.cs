using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Voidstrap.Enums;
using Voidstrap.UI.Elements.Base;

namespace Voidstrap.UI;

internal static class CornerStyle
{
    public const double MinScale = 0.0;

    public const double MaxScale = 2.0;

    private sealed class Entry
    {
        public CornerRadius Original;

        public CornerRadius Written;

        public bool Watched;
    }

    public static readonly DependencyProperty KeepProperty = DependencyProperty.RegisterAttached(
        "Keep",
        typeof(bool),
        typeof(CornerStyle),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits)
    );

    private static readonly DependencyProperty WatchedRadiusProperty = DependencyProperty.RegisterAttached(
        "WatchedRadius",
        typeof(CornerRadius),
        typeof(CornerStyle),
        new PropertyMetadata(default(CornerRadius), OnWatchedRadiusChanged)
    );

    private static readonly ConditionalWeakTable<Border, Entry> Tracked = new();

    private static readonly ConditionalWeakTable<FrameworkElement, Action<FrameworkElement>> Clips = new();

    private static bool _installed;

    private static bool _applyQueued;

    public static WindowCornerStyle WindowStyle => App.Settings?.Prop?.WindowCornerStyle ?? WindowCornerStyle.Rounded;

    public static double ControlScale
    {
        get
        {
            double scale = App.Settings?.Prop?.UiCornerScale ?? 1.0;
            return double.IsFinite(scale) ? Math.Clamp(scale, MinScale, MaxScale) : 1.0;
        }
    }

    public static bool GetKeep(DependencyObject element) => (bool)element.GetValue(KeepProperty);

    public static void SetKeep(DependencyObject element, bool value) => element.SetValue(KeepProperty, value);

    public static Wpf.Ui.Appearance.WindowCornerPreference WindowPreference => WindowStyle switch
    {
        WindowCornerStyle.SlightlyRounded => Wpf.Ui.Appearance.WindowCornerPreference.RoundSmall,
        WindowCornerStyle.Square => Wpf.Ui.Appearance.WindowCornerPreference.DoNotRound,
        _ => Wpf.Ui.Appearance.WindowCornerPreference.Round
    };

    public static double WindowRadius(double full)
    {
        return WindowStyle switch
        {
            WindowCornerStyle.SlightlyRounded => full / 2.0,
            WindowCornerStyle.Square => 0.0,
            _ => full
        };
    }

    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        EventManager.RegisterClassHandler(typeof(Border), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnBorderSizeChanged));
    }

    public static void ApplyWindowCorners()
    {
        Application app = Application.Current;
        if (app == null)
            return;
        foreach (Window window in app.Windows)
        {
            if (window is not WpfUiWindow uiWindow)
                continue;
            try
            {
                if (Voidstrap.Utility.Platform.UsesLinuxHost)
                    RoundedWindowChrome.Refresh(uiWindow);
                else
                    uiWindow.RefreshCornerStyle();
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("CornerStyle::ApplyWindowCorners", "Could not update the corners of " + window.Title + ": " + ex.Message);
            }
        }
    }

    public static void ApplyControlScale()
    {
        if (_applyQueued)
            return;
        Application app = Application.Current;
        if (app == null)
            return;
        _applyQueued = true;
        app.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyQueued));
    }

    public static void TrackClip(FrameworkElement element, Action<FrameworkElement> refresh) => Clips.AddOrUpdate(element, refresh);

    public static void UntrackClip(FrameworkElement element) => Clips.Remove(element);

    public static double ClipRadius(FrameworkElement element, double radius)
    {
        double scale = ControlScale;
        double shortest = Math.Min(element.ActualWidth, element.ActualHeight);
        if (scale == 1.0 || radius <= 0.0 || shortest <= 0.0 || IsPill(radius, shortest) || GetKeep(element))
            return radius;
        return Math.Min(radius * scale, shortest / 2.0);
    }

    private static void ApplyQueued()
    {
        _applyQueued = false;
        Dispatcher current = Dispatcher.CurrentDispatcher;
        ApplyOnCurrentThread();
        IEnumerable<Dispatcher> others = Tracked.Select(pair => pair.Key.Dispatcher)
            .Concat(Clips.Select(pair => pair.Key.Dispatcher))
            .Where(dispatcher => dispatcher != current)
            .Distinct();
        foreach (Dispatcher dispatcher in others)
            dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyOnCurrentThread));
    }

    private static void ApplyOnCurrentThread()
    {
        double scale = ControlScale;
        foreach ((Border border, Entry entry) in Tracked.Where(pair => pair.Key.CheckAccess()).ToArray())
            Apply(border, entry, scale);
        foreach ((FrameworkElement element, Action<FrameworkElement> refresh) in Clips.Where(pair => pair.Key.CheckAccess()).ToArray())
            refresh(element);
    }

    private static void OnBorderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Border border || border is Wpf.Ui.Controls.ClientAreaBorder)
            return;
        double scale = ControlScale;
        if (Tracked.TryGetValue(border, out Entry? tracked))
        {
            if (scale != 1.0)
                Apply(border, tracked, scale);
            return;
        }
        CornerRadius radius = border.CornerRadius;
        double largest = Math.Max(Math.Max(radius.TopLeft, radius.TopRight), Math.Max(radius.BottomLeft, radius.BottomRight));
        double shortest = Math.Min(e.NewSize.Width, e.NewSize.Height);
        if (largest <= 0.0 || shortest <= 0.0 || IsPill(largest, shortest) || GetKeep(border))
            return;
        Entry entry = new Entry { Original = radius, Written = radius };
        Tracked.Add(border, entry);
        if (scale != 1.0)
            Apply(border, entry, scale);
    }

    private static void OnWatchedRadiusChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Border border && Tracked.TryGetValue(border, out Entry? entry) && border.CornerRadius != entry.Written)
            Apply(border, entry, ControlScale);
    }

    private static bool IsPill(double radius, double shortest) => radius >= shortest / 2.0 - 0.5;

    private static CornerRadius Fit(CornerRadius radius, double scale, double width, double height)
    {
        if (scale > 1.0 && width > 0.0 && height > 0.0)
        {
            double horizontal = Math.Max(radius.TopLeft + radius.TopRight, radius.BottomLeft + radius.BottomRight);
            double vertical = Math.Max(radius.TopLeft + radius.BottomLeft, radius.TopRight + radius.BottomRight);
            double limit = Math.Min(horizontal > 0.0 ? width / horizontal : scale, vertical > 0.0 ? height / vertical : scale);
            scale = Math.Min(scale, Math.Max(1.0, limit));
        }
        return new CornerRadius(radius.TopLeft * scale, radius.TopRight * scale, radius.BottomRight * scale, radius.BottomLeft * scale);
    }

    private static void Apply(Border border, Entry entry, double scale)
    {
        CornerRadius current = border.CornerRadius;
        if (current != entry.Written)
            entry.Original = current;
        CornerRadius target = scale == 1.0 ? entry.Original : Fit(entry.Original, scale, border.ActualWidth, border.ActualHeight);
        entry.Written = target;
        if (current != target)
        {
            border.SetCurrentValue(Border.CornerRadiusProperty, target);
            if (Clips.TryGetValue(border, out Action<FrameworkElement>? refresh))
                refresh(border);
        }
        if (scale == 1.0 || entry.Watched)
            return;
        entry.Watched = true;
        BindingOperations.SetBinding(
            border,
            WatchedRadiusProperty,
            new Binding { Path = new PropertyPath(Border.CornerRadiusProperty), RelativeSource = RelativeSource.Self, Mode = BindingMode.OneWay }
        );
    }
}
