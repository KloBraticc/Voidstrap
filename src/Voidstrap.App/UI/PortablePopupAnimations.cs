using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI;

internal static class PortablePopupAnimations
{
    private static readonly ConditionalWeakTable<Popup, PopupState> States = new();

    private static FieldInfo? _popupRootField;
    private static FieldInfo? _animationDelayField;
    private static PropertyInfo? _animateFromRightProperty;
    private static PropertyInfo? _animateFromBottomProperty;
    private static PropertyInfo? _sourceRootVisualProperty;
    private static MethodInfo? _setupFadeAnimation;
    private static MethodInfo? _setupTranslateAnimations;
    private static MethodInfo? _stopAnimations;
    private static bool _installed;

    public static void Install()
    {
        const string LOG_IDENT = "PortablePopupAnimations::Install";
        if (_installed || !Voidstrap.Utility.Platform.UsesPortableUi)
            return;
        _installed = true;

        try
        {
            Type popupType = typeof(Popup);
            Type? popupRootType = popupType.Assembly.GetType("System.Windows.Controls.Primitives.PopupRoot");
            if (popupRootType is null)
                return;

            const BindingFlags instanceFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            const BindingFlags staticFlags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

            _popupRootField = popupType.GetField("_popupRoot", instanceFlags);
            _animationDelayField = popupType.GetField("AnimationDelayTime", staticFlags);
            _animateFromRightProperty = popupType.GetProperty("AnimateFromRight", instanceFlags);
            _animateFromBottomProperty = popupType.GetProperty("AnimateFromBottom", instanceFlags);
            _setupFadeAnimation = popupRootType.GetMethod("SetupFadeAnimation", instanceFlags, null, [typeof(Duration), typeof(bool)], null);
            _setupTranslateAnimations = popupRootType.GetMethod(
                "SetupTranslateAnimations",
                instanceFlags,
                null,
                [typeof(PopupAnimation), typeof(Duration), typeof(bool), typeof(bool)],
                null
            );
            _stopAnimations = popupRootType.GetMethod("StopAnimations", instanceFlags, null, Type.EmptyTypes, null);

            if (_popupRootField is null || _setupFadeAnimation is null || _setupTranslateAnimations is null || _stopAnimations is null)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Portable popup animation hooks could not be resolved");
                return;
            }

            EventManager.RegisterClassHandler(popupRootType, FrameworkElement.LoadedEvent, new RoutedEventHandler(OnPopupRootReady));
            EventManager.RegisterClassHandler(popupRootType, FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnPopupRootSizeChanged));
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnContextMenuOpened));
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent, new RoutedEventHandler(OnContextMenuClosed));
            App.Logger?.WriteLine(LOG_IDENT, "Portable WPF popup animations enabled");
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
        }
    }

    internal static void TrackPopupSource(object? source)
    {
        if (source is null || !Voidstrap.Utility.Platform.UsesPortableUi)
            return;

        if (!TryAttachSourceRoot(source) && Application.Current?.Dispatcher is { } dispatcher)
            _ = dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => TryAttachSourceRoot(source)));
    }

    private static bool TryAttachSourceRoot(object source)
    {
        _sourceRootVisualProperty ??= source.GetType().GetProperty("RootVisual", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (_sourceRootVisualProperty?.GetValue(source) is not FrameworkElement popupRoot)
            return false;

        AttachPopupRoot(popupRoot);
        return true;
    }

    private static void OnPopupRootReady(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement popupRoot)
            AttachPopupRoot(popupRoot);
    }

    private static void OnPopupRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement popupRoot)
            AttachPopupRoot(popupRoot);
    }

    private static void OnContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.Parent is not Popup popup || !ShouldManage(popup))
            return;

        PopupState state = EnsureState(popup);
        FrameworkElement? root = state.Root ?? _popupRootField?.GetValue(popup) as FrameworkElement;
        state.Root = root;
        if (!state.OpenedPlayed)
            PlayOpen(popup, root, state);
    }

    private static void OnContextMenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu && menu.Parent is Popup popup && States.TryGetValue(popup, out PopupState? state))
            state.OnClosed(popup, EventArgs.Empty);
    }

    private static void AttachPopupRoot(FrameworkElement popupRoot)
    {
        Popup? popup = popupRoot.Parent as Popup ?? LogicalTreeHelper.GetParent(popupRoot) as Popup;
        if (popup is null || !ShouldManage(popup))
            return;

        PopupState state = EnsureState(popup);
        state.Root = popupRoot;
        if (popup.IsOpen && !state.OpenedPlayed)
            PlayOpen(popup, popupRoot, state);
    }

    private static bool ShouldManage(Popup popup)
    {
        if (!SystemParameters.ClientAreaAnimation)
            return false;

        if (popup.PopupAnimation == PopupAnimation.None || !popup.AllowsTransparency)
            return false;

        if (popup is Voidstrap.UI.Elements.Controls.AnimatedPopup
            || Wpf.Ui.Controls.PopupReveal.GetCloseTarget(popup)
            || (popup.Child is FrameworkElement revealElement && !double.IsNaN(Wpf.Ui.Controls.PopupReveal.GetFromHeight(revealElement)))
            || Wpf.Ui.Controls.ComboBoxDropDown.GetIsEnabled(popup))
        {
            return false;
        }

        return true;
    }

    private static PopupState EnsureState(Popup popup)
    {
        if (States.TryGetValue(popup, out PopupState? state))
            return state;

        state = new PopupState(popup);
        States.Add(popup, state);
        popup.Opened += state.OnOpened;
        popup.Closed += state.OnClosed;
        return state;
    }

    private static void PlayOpen(Popup popup, FrameworkElement? popupRoot, PopupState state)
    {
        if (popupRoot is null || !ShouldManage(popup))
            return;

        state.OpenedPlayed = true;
        state.CancelPendingReveal();
        _stopAnimations?.Invoke(popupRoot, null);

        PopupAnimation animation = popup.PopupAnimation;
        TimeSpan delay = _animationDelayField?.GetValue(null) is TimeSpan value && value > TimeSpan.Zero
            ? value
            : TimeSpan.FromMilliseconds(150);
        Wpf.Ui.Animations.RenderReady.Hold(popupRoot, delay + TimeSpan.FromMilliseconds(250));

        if (animation == PopupAnimation.Fade)
        {
            popupRoot.Opacity = 0.004d;
        }
        else if (animation is PopupAnimation.Slide or PopupAnimation.Scroll)
        {
            if (popupRoot.RenderSize.Width <= 0 || popupRoot.RenderSize.Height <= 0)
                popupRoot.UpdateLayout();
            popupRoot.ClipToBounds = true;
        }
        else
        {
            return;
        }

        state.BeginFirstFrame(popupRoot, () =>
        {
            if (!popup.IsOpen || !ShouldManage(popup))
            {
                if (animation == PopupAnimation.Fade)
                    popupRoot.Opacity = 1d;
                return;
            }

            Duration duration = new(delay);
            Wpf.Ui.Animations.RenderReady.Hold(popupRoot, delay);

            if (animation == PopupAnimation.Fade)
            {
                popupRoot.Opacity = 1d;
                _setupFadeAnimation?.Invoke(popupRoot, [duration, true]);
                return;
            }

            if (popupRoot.RenderSize.Width <= 0 || popupRoot.RenderSize.Height <= 0)
                popupRoot.UpdateLayout();
            popupRoot.ClipToBounds = true;
            bool fromRight = _animateFromRightProperty?.GetValue(popup) is true;
            bool fromBottom = _animateFromBottomProperty?.GetValue(popup) is true;
            _setupTranslateAnimations?.Invoke(popupRoot, [animation, duration, fromRight, fromBottom]);
        });
    }

    private sealed class FirstFrameRunner
    {
        private readonly DispatcherTimer _fallbackTimer;
        private readonly Action _callback;
        private int _framesRemaining = 2;
        private bool _completed;

        internal FirstFrameRunner(Dispatcher dispatcher, Action callback)
        {
            _callback = callback;
            _fallbackTimer = new DispatcherTimer(DispatcherPriority.Render, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250),
            };
            _fallbackTimer.Tick += OnTimeout;
            CompositionTarget.Rendering += OnRendering;
            _fallbackTimer.Start();
        }

        internal void Cancel()
        {
            if (_completed)
                return;

            _completed = true;
            CompositionTarget.Rendering -= OnRendering;
            _fallbackTimer.Tick -= OnTimeout;
            _fallbackTimer.Stop();
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (_completed)
                return;

            if (--_framesRemaining <= 0)
                Complete();
        }

        private void OnTimeout(object? sender, EventArgs e)
        {
            Complete();
        }

        private void Complete()
        {
            if (_completed)
                return;

            Cancel();
            _callback();
        }
    }

    private sealed class PopupState
    {
        private readonly Popup _popup;

        internal FrameworkElement? Root;
        internal bool OpenedPlayed;
        private FirstFrameRunner? _firstFrameRunner;

        internal PopupState(Popup popup)
        {
            _popup = popup;
        }

        internal void BeginFirstFrame(FrameworkElement root, Action callback)
        {
            CancelPendingReveal();
            _firstFrameRunner = new FirstFrameRunner(root.Dispatcher, callback);
        }

        internal void CancelPendingReveal()
        {
            _firstFrameRunner?.Cancel();
            _firstFrameRunner = null;
        }

        internal void OnOpened(object? sender, EventArgs e)
        {
            FrameworkElement? root = Root ?? _popupRootField?.GetValue(_popup) as FrameworkElement;
            Root = root;
            PlayOpen(_popup, root, this);
        }

        internal void OnClosed(object? sender, EventArgs e)
        {
            OpenedPlayed = false;
            CancelPendingReveal();
            FrameworkElement? root = Root ?? _popupRootField?.GetValue(_popup) as FrameworkElement;
            if (root is not null)
            {
                _stopAnimations?.Invoke(root, null);
                root.Opacity = 1d;
            }
        }
    }
}
