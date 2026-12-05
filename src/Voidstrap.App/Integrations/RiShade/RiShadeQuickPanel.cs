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
        Height = 560;
        MinWidth = 340;
        MinHeight = 360;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromRgb(28, 28, 31));
        Foreground = Brushes.White;

        StackPanel root = new() { Margin = new Thickness(22) };
        DockPanel header = new() { Margin = new Thickness(0, 0, 0, 4), LastChildFill = true };
        Button closeTop = new() { Content = "×", Width = 32, Height = 30, FontSize = 18, Margin = new Thickness(8, 0, 0, 0) };
        closeTop.Click += (_, _) => Close();
        DockPanel.SetDock(closeTop, Dock.Right);
        header.Children.Add(closeTop);
        StackPanel title = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Image logo = new() { Width = 28, Height = 28, Margin = new Thickness(0, 0, 10, 0), Stretch = Stretch.Uniform };
        logo.Source = Voidstrap.Utility.SafeImaging.FromUri(
            new Uri("pack://application:,,,/Resources/ReShadeIcon.png", UriKind.Absolute),
            decodeWidth: 56
        );
        title.Children.Add(logo);
        title.Children.Add(new TextBlock
        {
            Text = "RiShade",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        title.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };
        header.Children.Add(title);
        root.Children.Add(header);
        root.Children.Add(new TextBlock
        {
            Text = "Adjust your look while Roblox is running",
            Foreground = new SolidColorBrush(Color.FromRgb(175, 175, 182)),
            Margin = new Thickness(0, 0, 0, 16),
        });

        ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        StackPanel controls = new();
        AddSlider(controls, "Sharpen", "RiShadeSharpen");
        AddSlider(controls, "Vibrance", "RiShadeVibrance");
        AddSlider(controls, "Contrast", "RiShadeContrast");
        AddSlider(controls, "Warmth", "RiShadeWarmth");
        AddSlider(controls, "Vignette", "RiShadeVignette");
        AddSlider(controls, "Bloom", "RiShadeBloom");
        AddSlider(controls, "Motion blur", "RiShadeMotionBlur");
        AddSlider(controls, "Ambient occlusion", "RiShadeAmbientOcclusion");
        AddSlider(controls, "Reflections", "RiShadeReflections");
        AddSlider(controls, "Global illumination", "RiShadeGlobalIllumination");
        AddSlider(controls, "Tone mapping", "RiShadeTonemapping");
        AddSlider(controls, "God rays", "RiShadeGodrays");
        AddSlider(controls, "Contact shadows", "RiShadeContactShadows");
        AddSlider(controls, "Depth of field", "RiShadeDepthOfField");
        AddSlider(controls, "Lens flare", "RiShadeLensFlare");
        AddSlider(controls, "Fog", "RiShadeFog");
        scroll.Content = controls;
        root.Children.Add(scroll);

        Button close = new()
        {
            Content = "Home / Insert to close",
            Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(12, 8, 12, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        close.Click += (_, _) => Close();
        root.Children.Add(close);
        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private void AddSlider(Panel parent, string label, string settingName)
    {
        System.Reflection.PropertyInfo? property = typeof(Voidstrap.Models.Persistable.AppSettings).GetProperty(settingName);
        if (property == null)
            return;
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
    }
}
