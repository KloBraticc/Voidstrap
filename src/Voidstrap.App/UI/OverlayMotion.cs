using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Voidstrap.UI;

internal sealed class OverlayMotion(Action<double> apply, Action? settled = null)
{
    private const double FirstFrameMilliseconds = 10;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);
    private static readonly List<OverlayMotion> Running = new();
    private static DispatcherTimer? _timer;
    private long _started;
    private double _from;
    private double _length;

    internal double Value { get; private set; }
    internal double Target { get; private set; }
    internal bool IsRunning { get; private set; }

    internal static bool Reduced =>
        Wpf.Ui.Animations.RenderReady.ReducedMotion
        || Voidstrap.Utility.Platform.IsWindows && !SystemParameters.ClientAreaAnimation;

    internal void To(double target, double milliseconds)
    {
        if (Target == target && (IsRunning || Value == target))
            return;
        Restart(Value, target, milliseconds);
    }

    internal void Restart(double from, double target, double milliseconds)
    {
        Target = target;
        if (Reduced || milliseconds <= 0)
        {
            Snap(target);
            settled?.Invoke();
            return;
        }
        _from = from;
        _length = milliseconds;
        _started = Stopwatch.GetTimestamp();
        if (!IsRunning)
        {
            IsRunning = true;
            Running.Add(this);
        }
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = FrameInterval };
            _timer.Tick += OnFrame;
        }
        _timer.Start();
        Advance();
    }

    internal void Snap(double value)
    {
        Stop();
        Target = value;
        Value = value;
        apply(value);
    }

    internal void Stop()
    {
        if (!IsRunning)
            return;
        IsRunning = false;
        Running.Remove(this);
        if (Running.Count == 0)
            _timer?.Stop();
    }

    private void Advance()
    {
        double remaining = 1 - (Stopwatch.GetElapsedTime(_started).TotalMilliseconds + FirstFrameMilliseconds) / _length;
        if (remaining <= 0)
        {
            Snap(Target);
            settled?.Invoke();
            return;
        }
        Value = Target + (_from - Target) * remaining * remaining;
        apply(Value);
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        foreach (OverlayMotion motion in Running.ToArray())
            if (motion.IsRunning)
                motion.Advance();
    }
}
