using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Voidstrap.Integrations.RiShade;

internal sealed class RiShadeQuickPanel : Window
{
    public RiShadeQuickPanel()
    {
        Title = "RiShade";
        Width = 390;
        Height = 600;
        MinWidth = 340;
        MinHeight = 360;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromRgb(28, 28, 31));
        Foreground = Brushes.White;

        Grid root = new() { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 0 });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        DockPanel header = new() { Margin = new Thickness(0, 0, 0, 4), LastChildFill = true };
        Button closeTop = new() { Content = "×", Width = 32, Height = 30, FontSize = 18, Margin = new Thickness(8, 0, 0, 0) };
        closeTop.Click += (_, _) => CloseAfterInput();
        DockPanel.SetDock(closeTop, Dock.Right);
        header.Children.Add(closeTop);
        TextBlock title = new()
        {
            Text = "RiShade",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        title.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };
        header.Children.Add(title);
        Grid.SetRow(header, 0);
        root.Children.Add(header);
        StackPanel intro = new() { Margin = new Thickness(0, 0, 0, 8) };
        intro.Children.Add(new TextBlock
        {
            Text = Voidstrap.Resources.Strings.Ui_RiShade_Linux_Panel_Subtitle,
            Foreground = new SolidColorBrush(Color.FromRgb(175, 175, 182)),
            Margin = new Thickness(0, 0, 0, 8),
        });
        intro.Children.Add(new TextBlock { Text = Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Title, Margin = new Thickness(0, 0, 0, 4) });
        ComboBox weather = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
        foreach ((string key, string label) in LinuxRiShadeShaders.SkyOptions)
            weather.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        weather.SelectedValuePath = "Tag";
        weather.SelectedValue = App.Settings.Prop.RiShadeSky ?? string.Empty;
        weather.SelectionChanged += (_, _) =>
        {
            if (weather.SelectedValue is not string sky)
                return;
            App.Settings.Prop.RiShadeSky = sky;
            App.Settings.SaveDeferred();
            LinuxRiShadeShaders.WriteLiveSettings();
        };
        intro.Children.Add(weather);
        Grid.SetRow(intro, 1);
        root.Children.Add(intro);

        ScrollViewer scroll = new()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MinHeight = 0,
            ClipToBounds = true,
        };
        StackPanel controls = new();
        foreach ((string label, string setting) in LinuxRiShadeShaders.ShaderSliders)
        {
            Slider? slider = AddSlider(controls, label, setting);
            if (slider != null && setting == nameof(Voidstrap.Models.Persistable.AppSettings.RiShadeReflections))
                AddReflectEverything(controls, slider);
        }
        scroll.Content = controls;
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        Button close = new()
        {
            Content = string.Format(Voidstrap.Resources.Strings.Ui_RiShade_Linux_Panel_CloseHint, "Home / Insert"),
            Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(12, 8, 12, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        close.Click += (_, _) => CloseAfterInput();
        Grid.SetRow(close, 3);
        root.Children.Add(close);
        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                CloseAfterInput();
                e.Handled = true;
            }
        };
    }

    private static Slider? AddSlider(Panel parent, string label, string settingName)
    {
        System.Reflection.PropertyInfo? property = typeof(Voidstrap.Models.Persistable.AppSettings).GetProperty(settingName);
        if (property == null)
            return null;
        int value = (int)(property.GetValue(App.Settings.Prop) ?? 0);
        DockPanel row = new() { Margin = new Thickness(0, 4, 0, 6) };
        TextBlock name = new() { Text = label, Width = 145, VerticalAlignment = VerticalAlignment.Center };
        TextBlock number = new() { Text = value + "%", Width = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Slider slider = new() { Minimum = 0, Maximum = 100, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true };
        slider.ValueChanged += (_, e) =>
        {
            int next = (int)Math.Round(e.NewValue);
            property.SetValue(App.Settings.Prop, next);
            number.Text = next + "%";
            App.Settings.SaveDeferred();
            LinuxRiShadeShaders.WriteLiveSettings();
        };
        DockPanel.SetDock(number, Dock.Right);
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(number);
        row.Children.Add(name);
        row.Children.Add(slider);
        parent.Children.Add(row);
        return slider;
    }

    private static void AddReflectEverything(Panel parent, Slider reflections)
    {
        CheckBox toggle = new()
        {
            Content = new TextBlock { Text = Voidstrap.Resources.Strings.Ui_RiShade_Linux_ReflectEverything, FontSize = 12, TextWrapping = TextWrapping.Wrap },
            Foreground = Brushes.White,
            IsChecked = App.Settings.Prop.RiShadeReflectEverything,
            Margin = new Thickness(0, 0, 0, 6),
        };
        toggle.Click += (_, _) =>
        {
            bool enabled = toggle.IsChecked == true;
            App.Settings.Prop.RiShadeReflectEverything = enabled;
            if (enabled && reflections.Value <= 0)
                reflections.Value = 50;
            App.Settings.SaveDeferred();
            LinuxRiShadeShaders.WriteLiveSettings();
        };
        parent.Children.Add(toggle);
    }

    // The windowing library still reads the window after a key press is handled,
    // so closing it right there crashes Voidstrap.
    private void CloseAfterInput() => Dispatcher.BeginInvoke(new Action(Close));
}
