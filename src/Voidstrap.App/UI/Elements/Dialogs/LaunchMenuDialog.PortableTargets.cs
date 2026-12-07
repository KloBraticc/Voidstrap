using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Voidstrap.UI.ViewModels.Installer;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class LaunchMenuDialog
{
    private const double PortableTargetMenuWidth = 260;
    private const double PortableTargetMenuMaxHeight = 280;
    private PortableMenuWindow? _portableLaunchTargetMenu;

    private void TogglePortableLaunchTargetMenu()
    {
        if (_portableLaunchTargetMenu is not null)
        {
            ClosePortableLaunchTargetMenu();
            return;
        }

        ClosePortableAccountMenu();

        Border card = new()
        {
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SystemFillColorSolidNeutralBackgroundBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "MenuBorderColorDefaultBrush");

        StackPanel rows = new();
        object? current = _viewModel.CurrentTarget();
        Style rowStyle = (Style)FindResource("PortableLaunchAccountRow");
        foreach (object target in _viewModel.LaunchTargets())
        {
            Button row = new()
            {
                Style = rowStyle,
                Tag = target,
                MinHeight = 36,
                Padding = new Thickness(6, 5, 6, 5),
                Content = CreatePortableTargetRow(target, ReferenceEquals(target, current)),
            };
            AutomationProperties.SetName(row, LaunchMenuViewModel.TargetTitle(target) ?? string.Empty);
            row.Click += PortableLaunchTargetItem_Click;
            rows.Children.Add(row);
        }

        ScrollViewer scroll = new()
        {
            Content = rows,
            MaxHeight = PortableTargetMenuMaxHeight - card.Padding.Top - card.Padding.Bottom,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        };
        card.Child = scroll;

        PortableMenuWindow menu = new(this, LaunchTargetButton, card, PortableTargetMenuWidth, PortableTargetMenuMaxHeight);
        _portableLaunchTargetMenu = menu;
        menu.Closed += PortableLaunchTargetMenu_Closed;
        menu.ShowMenu();
        RotateChevron(180);
    }

    private UIElement CreatePortableTargetRow(object target, bool selected)
    {
        StackPanel row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Border check = new()
        {
            Width = 20,
            Height = 20,
            Margin = new Thickness(0, 0, 8, 0),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        string checkBrush = selected ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush";
        check.SetResourceReference(Border.BorderBrushProperty, checkBrush);
        if (selected)
        {
            check.SetResourceReference(Border.BackgroundProperty, checkBrush);
            TextBlock mark = new()
            {
                Text = "✓",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            mark.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            check.Child = mark;
        }
        row.Children.Add(check);

        ImageSource? icon = LaunchMenuViewModel.TargetTitle(target) == Strings.Menu_Mocktail_Title
            ? FindResource("MocktailRuntimeIcon") as ImageSource ?? LaunchMenuViewModel.TargetIcon(target)
            : LaunchMenuViewModel.TargetIcon(target);
        if (icon != null)
        {
            Image image = new()
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(0, 0, 8, 0),
                Source = icon,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Clip = new RectangleGeometry(new Rect(0, 0, 18, 18), 4, 4),
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            row.Children.Add(image);
        }

        row.Children.Add(new TextBlock
        {
            Text = LaunchMenuViewModel.TargetTitle(target) ?? string.Empty,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return row;
    }

    private void PortableLaunchTargetItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: object target })
            _viewModel.SelectTarget(target);
        ClosePortableLaunchTargetMenu();
    }

    private void ClosePortableLaunchTargetMenu(bool restoreFocus = false)
    {
        if (_portableLaunchTargetMenu is not { } menu)
            return;
        DetachPortableLaunchTargetMenu(menu);
        menu.Dismiss(restoreFocus);
    }

    private void DetachPortableLaunchTargetMenu(PortableMenuWindow menu)
    {
        menu.Closed -= PortableLaunchTargetMenu_Closed;
        menu.Content = null;
        if (ReferenceEquals(_portableLaunchTargetMenu, menu))
            _portableLaunchTargetMenu = null;
        RotateChevron(0);
    }

    private void PortableLaunchTargetMenu_Closed(object? sender, EventArgs e)
    {
        if (sender is not PortableMenuWindow menu)
            return;
        menu.Closed -= PortableLaunchTargetMenu_Closed;
        if (ReferenceEquals(_portableLaunchTargetMenu, menu))
            DetachPortableLaunchTargetMenu(menu);
        else
            menu.Content = null;
    }
}
