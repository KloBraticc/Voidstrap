using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Voidstrap.Integrations.TextureSwaps;
using Voidstrap.Utility;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Controls;

// Everything on this card comes from the texture swap: the texts, the styles, the options and the preview
public partial class TextureSwapCard : UserControl
{
    private const int PictureMilliseconds = 80;

    // Dragging a slider only makes a new preview when it rests for a moment
    private const int SettleMilliseconds = 200;

    private readonly TextureSwap _swap;

    private readonly DispatcherTimer _player = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(PictureMilliseconds) };

    private CancellationTokenSource? _previewWork;

    private SwapPreview? _preview;

    private int _picture;

    internal TextureSwapCard(TextureSwap swap)
    {
        InitializeComponent();
        _swap = swap;
        // The search jumps to the card by this name
        Name = swap.Title;
        Card.Icon = swap.Icon;
        TitleText.SetBinding(TextBlock.TextProperty, LocalizedStrings.CreateBinding(swap.Title));
        DescriptionText.SetBinding(TextBlock.TextProperty, LocalizedStrings.CreateBinding(swap.Description));
        StyleBox.SetBinding(AutomationProperties.NameProperty, LocalizedStrings.CreateBinding(swap.Title));
        foreach (string style in swap.Styles)
        {
            ComboBoxItem item = new();
            item.SetBinding(ContentProperty, LocalizedStrings.CreateBinding(style));
            StyleBox.Items.Add(item);
        }
        PreviewPanel.Visibility = swap.HasPreview ? Visibility.Visible : Visibility.Collapsed;
        _player.Tick += OnNextPicture;
        StyleBox.SelectedIndex = swap.Style(App.Settings.Prop);
        ShowOptions();
    }

    private bool ShowsPreview => PreviewPanel.IsVisible && _swap.IsOn(App.Settings.Prop);

    private void OnStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        AppSettings settings = App.Settings.Prop;
        if (StyleBox.SelectedIndex < 0 || StyleBox.SelectedIndex == _swap.Style(settings))
            return;
        _swap.SetStyle(settings, StyleBox.SelectedIndex);
        ShowOptions();
        OnSettingChanged();
    }

    private void OnSettingChanged()
    {
        App.Settings.SaveDeferred();
        UpdatePreview(SettleMilliseconds);
    }

    // Only the options that matter for the picked style get a row
    private void ShowOptions()
    {
        AppSettings settings = App.Settings.Prop;
        Rows.Children.Clear();
        if (_swap.IsOn(settings))
            foreach (SwapOption option in _swap.Options.Where(option => option.IsShown(settings)))
                Rows.Children.Add(CreateRow(option));
        Card.IsExpanded = _swap.IsOn(settings);
    }

    private OptionControl CreateRow(SwapOption option)
    {
        OptionControl row = new();
        row.SetBinding(OptionControl.HeaderProperty, LocalizedStrings.CreateBinding(option.Title));
        row.SetBinding(OptionControl.DescriptionProperty, LocalizedStrings.CreateBinding(option.Description));
        row.InnerContent = option switch
        {
            SwapSlider slider => CreateSlider(slider),
            SwapPictures pictures => CreatePictureButtons(pictures),
            _ => throw new NotSupportedException(option.GetType().Name + " has no control yet"),
        };
        return row;
    }

    private StackPanel CreateSlider(SwapSlider option)
    {
        double value = option.Read(App.Settings.Prop);
        TextBlock number = new() { Width = 44, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Text = option.Write(value) };
        Slider slider = new()
        {
            Width = 200,
            Maximum = option.Maximum,
            Minimum = option.Minimum,
            TickFrequency = option.Step,
            SmallChange = option.Step,
            LargeChange = option.Step,
            IsSnapToTickEnabled = true,
            Value = value,
        };
        slider.SetBinding(AutomationProperties.NameProperty, LocalizedStrings.CreateBinding(option.Title));
        slider.ValueChanged += (_, change) =>
        {
            double picked = Math.Round(change.NewValue, 2);
            option.Set(App.Settings.Prop, picked);
            number.Text = option.Write(picked);
            OnSettingChanged();
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, number } };
    }

    private StackPanel CreatePictureButtons(SwapPictures option)
    {
        Wpf.Ui.Controls.Button choose = new() { Icon = SymbolRegular.DocumentAdd16 };
        choose.SetBinding(ContentProperty, LocalizedStrings.CreateBinding(nameof(Strings.Ui_Mods_Choose)));
        choose.Click += (_, _) =>
        {
            OpenFileDialog dialog = new() { Title = LocalizedStrings.Instance[option.Title], Filter = SwapPictures.Filter, Multiselect = true };
            if (dialog.ShowDialog() == true)
                ChangePictures(choose, () => option.Import(dialog.FileNames));
        };
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Children = { choose } };
        if (option.HasPictures)
        {
            Wpf.Ui.Controls.Button remove = new() { Margin = new Thickness(8, 0, 0, 0), Icon = SymbolRegular.Delete16, Appearance = ControlAppearance.Danger };
            remove.SetBinding(ContentProperty, LocalizedStrings.CreateBinding(nameof(Strings.Ui_Mods_Remove)));
            remove.Click += (_, _) => ChangePictures(remove, option.Clear);
            buttons.Children.Add(remove);
        }
        return buttons;
    }

    private async void ChangePictures(Wpf.Ui.Controls.Button button, Action change)
    {
        button.IsEnabled = false;
        try
        {
            await Task.Run(change);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("TextureSwapCard::ChangePictures", ex);
            Frontend.ShowMessageBox("Could not use those images: " + ex.Message, MessageBoxImage.Error);
        }
        ShowOptions();
        OnSettingChanged();
    }

    private void OnPreviewVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdatePreview(0);

    // Only the newest call gets to show its pictures, and nothing is kept while the preview can't be seen
    private async void UpdatePreview(int delay)
    {
        _previewWork?.Cancel();
        _previewWork = null;
        if (!ShowsPreview)
        {
            ShowPreview(null);
            return;
        }
        CancellationTokenSource work = _previewWork = new CancellationTokenSource();
        SwapPreview? last = _preview;
        AppSettings settings = App.Settings.Prop;
        try
        {
            await Task.Delay(delay, work.Token);
            SwapPreview? preview = await Task.Run(() => SwapPreview.MakeAsync(_swap, settings, last, work.Token), work.Token);
            if (_previewWork == work)
                ShowPreview(preview);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("TextureSwapCard::UpdatePreview", ex);
            if (_previewWork == work)
                ShowPreview(null);
        }
        finally
        {
            if (_previewWork == work)
                _previewWork = null;
            work.Dispose();
        }
    }

    private void ShowPreview(SwapPreview? preview)
    {
        _preview = preview;
        bool missing = ShowsPreview && preview is not { Before.Count: > 0, After.Count: > 0 };
        PreviewPictures.Visibility = missing ? Visibility.Collapsed : Visibility.Visible;
        PreviewMissing.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        DrawPicture(BeforeImage, preview?.Before ?? []);
        DrawPicture(AfterImage, preview?.After ?? []);
        _player.IsEnabled = preview is { Before.Count: > 1 } or { After.Count: > 1 };
    }

    private void OnNextPicture(object? sender, EventArgs e)
    {
        // The animation rests while another window is used
        if (_preview == null || Window.GetWindow(this) is not { IsActive: true })
            return;
        _picture++;
        DrawPicture(BeforeImage, _preview.Before);
        DrawPicture(AfterImage, _preview.After);
    }

    private void DrawPicture(Image image, IReadOnlyList<Raster> pictures)
    {
        Raster? picture = pictures.Count > 0 ? pictures[_picture % pictures.Count] : null;
        if (ReferenceEquals(image.Tag, picture))
            return;
        image.Tag = picture;
        if (picture == null)
        {
            image.Source = null;
            return;
        }
        if (image.Source is not WriteableBitmap bitmap)
            image.Source = bitmap = new WriteableBitmap(picture.Width, picture.Height, 96, 96, PixelFormats.Bgra32, null);
        bitmap.WritePixels(new Int32Rect(0, 0, picture.Width, picture.Height), picture.Pixels, picture.Width * 4, 0);
    }
}
