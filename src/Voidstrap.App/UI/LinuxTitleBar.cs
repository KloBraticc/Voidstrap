using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Voidstrap.Platform.Linux;
using Wpf.Ui.Controls;

namespace Voidstrap.UI;

internal static class LinuxTitleBar
{
    public static void Apply(Window window)
    {
        if (window == null || !Voidstrap.Utility.Platform.UsesLinuxHost && !OperatingSystem.IsMacOS())
        {
            return;
        }
        try
        {
            TitleBar? titleBar = FindTitleBar(window);
            if (titleBar == null)
            {
                return;
            }
            if (titleBar.IsLoaded)
            {
                ApplyLayout(titleBar);
                return;
            }
            titleBar.Loaded -= OnTitleBarLoaded;
            titleBar.Loaded += OnTitleBarLoaded;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("LinuxTitleBar::Apply", "Could not apply the Windows caption controls: " + ex.Message);
        }
    }

    private static void OnTitleBarLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TitleBar titleBar)
        {
            return;
        }
        titleBar.Loaded -= OnTitleBarLoaded;
        try
        {
            ApplyLayout(titleBar);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("LinuxTitleBar::OnTitleBarLoaded", "Could not apply the Windows caption controls: " + ex.Message);
        }
    }

    private static void ApplyLayout(TitleBar titleBar)
    {
        titleBar.ApplyTemplate();
        OverrideMaximizeAction(titleBar);
        EnableDoubleClickMaximize(titleBar);
        ArrangeButtons(titleBar);
        Window? window = Window.GetWindow(titleBar);
        if (window != null)
        {
            ApplyMaximizedVisual(titleBar, OperatingSystem.IsMacOS() ? MacWindowMode.IsMaximized(window) : LinuxWindowMode.IsMaximized(window));
            window.Activated -= OnWindowActivated;
            window.Activated += OnWindowActivated;
        }
        App.Logger?.WriteLine("LinuxTitleBar::ApplyLayout", "Applied the Windows Wpf.Ui caption controls");
    }

    private static void OnWindowActivated(object? sender, EventArgs e)
    {
        if (sender is not Window window || FindTitleBar(window) is not { } titleBar)
            return;
        try
        {
            ArrangeButtons(titleBar);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("LinuxTitleBar::OnWindowActivated", "Could not follow the KWin button layout: " + ex.Message);
        }
    }

    private static void ArrangeButtons(TitleBar titleBar)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || KWinButtonLayout.ReadCurrent() is not { } layout)
            return;
        if (titleBar.Template?.FindName("PART_CloseButton", titleBar) is not FrameworkElement close
            || titleBar.Template.FindName("ButtonMinimize", titleBar) is not FrameworkElement minimize
            || titleBar.Template.FindName("ButtonHelp", titleBar) is not FrameworkElement help
            || titleBar.Template.FindName("PART_MaximizeButton", titleBar) is not FrameworkElement maximize
            || titleBar.Template.FindName("PART_RestoreButton", titleBar) is not FrameworkElement restore
            || titleBar.Template.FindName("PART_MainGrid", titleBar) is not Grid main
            || titleBar.Template.FindName("TitleGrid", titleBar) is not FrameworkElement title)
            return;

        StackPanel? left = null;
        foreach (UIElement child in main.Children)
        {
            if (child is StackPanel { Tag: LeftButtonsTag } panel)
                left = panel;
        }
        if (left == null)
        {
            if (layout.Left.Count == 0 && layout.Right.SequenceEqual(KWinButtonLayout.Default.Right))
                return;
            left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Tag = LeftButtonsTag };
            main.Children.Add(left);
            left.SizeChanged += (_, args) =>
            {
                title.Margin = new Thickness(titleBar.Padding.Left + args.NewSize.Width, titleBar.Padding.Top, titleBar.Padding.Right, titleBar.Padding.Bottom);
                if (_headers.TryGetValue(titleBar, out FrameworkElement? header))
                    header.Margin = new Thickness(args.NewSize.Width, 0, 0, 0);
                if (Window.GetWindow(titleBar) is Voidstrap.UI.Elements.Settings.MainWindow settings)
                    settings.ReserveCaptionButtons(args.NewSize.Width);
            };
            if (VisualTreeHelper.GetParent(close) is Grid { Parent: Grid { Children: [FrameworkElement header, ..] } } right)
            {
                _headers.AddOrUpdate(titleBar, header);
                _rightButtons.AddOrUpdate(titleBar, right);
            }
        }
        if (!_rightButtons.TryGetValue(titleBar, out Grid? rightButtons))
            return;

        Dictionary<string, FrameworkElement[]> buttons = new()
        {
            [KWinButtonLayout.Help] = [help],
            [KWinButtonLayout.Minimize] = [minimize],
            [KWinButtonLayout.Maximize] = [maximize, restore],
            [KWinButtonLayout.Close] = [close],
        };
        Place(left, layout.Left.SelectMany(name => buttons[name]).ToArray());
        Place(rightButtons, layout.Right.SelectMany(name => buttons[name]).ToArray());
    }

    private const string LeftButtonsTag = "KWinLeftButtons";

    private static readonly ConditionalWeakTable<TitleBar, FrameworkElement> _headers = [];

    private static readonly ConditionalWeakTable<TitleBar, Grid> _rightButtons = [];

    private static void Place(Panel panel, FrameworkElement[] buttons)
    {
        if (panel.Children.Cast<UIElement>().SequenceEqual(buttons))
            return;
        foreach (FrameworkElement button in buttons)
            (VisualTreeHelper.GetParent(button) as Panel)?.Children.Remove(button);
        for (int index = 0; index < buttons.Length; index++)
        {
            Grid.SetColumn(buttons[index], index);
            panel.Children.Add(buttons[index]);
        }
    }

    internal static void RefreshMaximized(Window window, bool maximized)
    {
        TitleBar? titleBar = FindTitleBar(window);
        if (titleBar != null)
            ApplyMaximizedVisual(titleBar, maximized);
    }

    private static void ApplyMaximizedVisual(TitleBar titleBar, bool maximized)
    {
        titleBar.ApplyTemplate();
        if (titleBar.Template?.FindName("PART_MaximizeButton", titleBar) is FrameworkElement maximize)
            maximize.Visibility = titleBar.ShowMaximize && !maximized ? Visibility.Visible : Visibility.Collapsed;
        if (titleBar.Template?.FindName("PART_RestoreButton", titleBar) is FrameworkElement restore)
            restore.Visibility = titleBar.ShowMaximize && maximized ? Visibility.Visible : Visibility.Collapsed;
    }


    private static void EnableDoubleClickMaximize(TitleBar titleBar)
    {
        titleBar.PreviewMouseLeftButtonDown -= OnTitleBarPressed;
        titleBar.PreviewMouseLeftButtonDown += OnTitleBarPressed;
    }

    private static void OnTitleBarPressed(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not TitleBar titleBar || e.ButtonState != System.Windows.Input.MouseButtonState.Pressed)
        {
            return;
        }

        if (IsInteractive(e.OriginalSource as DependencyObject))
        {
            return;
        }

        Window? window = Window.GetWindow(titleBar);
        if (window == null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize(window);
            e.Handled = true;
            return;
        }

        if (OperatingSystem.IsMacOS() && MacWindowMode.BeginDrag(window, titleBar))
        {
            e.Handled = true;
        }
    }

    private static bool IsInteractive(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.Primitives.TextBoxBase
                or ComboBox
                or System.Windows.Controls.Primitives.Thumb
                or System.Windows.Controls.Primitives.ScrollBar
                or System.Windows.Controls.PasswordBox
                or System.Windows.Controls.Slider)
            {
                return true;
            }

            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return false;
    }

    private static void ToggleMaximize(Window window)
    {
        if (OperatingSystem.IsMacOS())
            MacWindowMode.ToggleMaximize(window);
        else
            LinuxWindowMode.ToggleMaximize(window);
    }

    private static void OverrideMaximizeAction(TitleBar titleBar)
    {
        titleBar.MaximizeActionOverride = OnTitleBarMaximizeRequested;
        titleBar.DragRestoreOverride = OnTitleBarDragRestore;
        if (OperatingSystem.IsMacOS())
            titleBar.MinimizeActionOverride = OnTitleBarMinimizeRequested;
    }

    private static void OnTitleBarMinimizeRequested(TitleBar titleBar, Window window)
    {
        if (window != null)
            MacWindowMode.Minimize(window);
    }

    private static bool OnTitleBarDragRestore(TitleBar titleBar, Window window, Point pointer)
    {
        if (window == null)
            return false;
        return OperatingSystem.IsMacOS() ? MacWindowMode.RestoreForDrag(window, pointer) : LinuxWindowMode.RestoreForDrag(window, pointer);
    }

    private static void OnTitleBarMaximizeRequested(TitleBar titleBar, Window window)
    {
        if (window != null)
        {
            ToggleMaximize(window);
        }
    }

    private static TitleBar? FindTitleBar(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TitleBar titleBar)
            {
                return titleBar;
            }
            TitleBar? nested = FindTitleBar(child);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }
}
