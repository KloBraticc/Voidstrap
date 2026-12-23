using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using Voidstrap.UI.ViewModels;
using Wpf.Ui.Common;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Controls;

[ContentProperty("InnerContent")]
public class OptionControl : UserControl
{
    private const double DescriptionChromeWidth = 62d;

    private const double MinimumDescriptionWidth = 80d;

    private static readonly bool ConstrainDescriptionWidth = Voidstrap.Utility.Platform.UsesPortableUi;

    private string? _ownedAutomationHelpText;

    private bool _descriptionWidthQueued;

    private StackPanel? _headerRow;

    private TextBlock? _headerText;

    private Wpf.Ui.Controls.Button? _helpButton;

    private ContentPresenter? _headerExtra;

    private MarkdownTextBlock? _descriptionText;

    private ContentPresenter? _innerPresenter;

    public static readonly DependencyProperty HeaderExtraProperty = DependencyProperty.Register(
        nameof(HeaderExtra),
        typeof(object),
        typeof(OptionControl),
        new FrameworkPropertyMetadata(null, OnHeaderExtraChanged)
    );

    public object? HeaderExtra
    {
        get => GetValue(HeaderExtraProperty);
        set => SetValue(HeaderExtraProperty, value);
    }

    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        "Header",
        typeof(string),
        typeof(OptionControl),
        (PropertyMetadata)
            (object)
                new FrameworkPropertyMetadata(
                    string.Empty,
                    FrameworkPropertyMetadataOptions.AffectsMeasure,
                    (PropertyChangedCallback)
                        delegate (DependencyObject d, DependencyPropertyChangedEventArgs e)
                        {
                            ((OptionControl)(object)d).ApplyHeader(e.NewValue as string);
                        }
                )
    );

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        "Description",
        typeof(string),
        typeof(OptionControl),
        (PropertyMetadata)
            (object)
                new FrameworkPropertyMetadata(
                    string.Empty,
                    FrameworkPropertyMetadataOptions.AffectsMeasure,
                    (PropertyChangedCallback)
                        delegate (DependencyObject d, DependencyPropertyChangedEventArgs e)
                        {
                            ((OptionControl)(object)d).ApplyDescription(e.NewValue as string);
                        }
                )
    );

    public static readonly DependencyProperty HelpLinkProperty = DependencyProperty.Register(
        "HelpLink",
        typeof(string),
        typeof(OptionControl),
        (PropertyMetadata)
            (object)
                new FrameworkPropertyMetadata(
                    (object)string.Empty,
                    (PropertyChangedCallback)
                        delegate (DependencyObject d, DependencyPropertyChangedEventArgs e)
                        {
                            ((OptionControl)(object)d).ApplyHelpLink(e.NewValue as string);
                        }
                )
    );

    public static readonly DependencyProperty InnerContentProperty = DependencyProperty.Register(
        "InnerContent",
        typeof(object),
        typeof(OptionControl),
        (PropertyMetadata)
            (object)
                new FrameworkPropertyMetadata(
                    null,
                    FrameworkPropertyMetadataOptions.AffectsMeasure
                        | FrameworkPropertyMetadataOptions.AffectsArrange
                        | FrameworkPropertyMetadataOptions.AffectsRender,
                    (PropertyChangedCallback)
                        delegate (DependencyObject d, DependencyPropertyChangedEventArgs e)
                        {
                            ((OptionControl)(object)d).ApplyInnerContent(e.NewValue);
                        }
                )
    );

    public string Header
    {
        get { return (string)((DependencyObject)this).GetValue(HeaderProperty); }
        set { ((DependencyObject)this).SetValue(HeaderProperty, (object)value); }
    }

    public string Description
    {
        get { return (string)((DependencyObject)this).GetValue(DescriptionProperty); }
        set { ((DependencyObject)this).SetValue(DescriptionProperty, (object)value); }
    }

    public string HelpLink
    {
        get { return (string)((DependencyObject)this).GetValue(HelpLinkProperty); }
        set { ((DependencyObject)this).SetValue(HelpLinkProperty, (object)value); }
    }

    public object InnerContent
    {
        get { return ((DependencyObject)this).GetValue(InnerContentProperty); }
        set { ((DependencyObject)this).SetValue(InnerContentProperty, value); }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (Content == null)
        {
            BuildContent();
        }
    }

    private void BuildContent()
    {
        _headerText = new TextBlock { FontSize = 14 };
        _headerRow = new StackPanel { Orientation = Orientation.Horizontal };
        _headerRow.Children.Add(_headerText);

        _descriptionText = new MarkdownTextBlock
        {
            Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        _descriptionText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");

        StackPanel header = new();
        header.Children.Add(_headerRow);
        header.Children.Add(_descriptionText);

        _innerPresenter = new ContentPresenter { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        ApplyHeader(Header);
        ApplyDescription(Description);
        ApplyHelpLink(HelpLink);
        ApplyHeaderExtra(HeaderExtra);
        ApplyInnerContent(InnerContent);

        CardControl card = new()
        {
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(1),
            Focusable = false,
            Header = header,
            Content = _innerPresenter
        };
        card.SetResourceReference(BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        RinControlMotion.SetEnabled(card, true);
        Content = card;

        if (ConstrainDescriptionWidth)
        {
            _innerPresenter.SizeChanged += OnInnerContentSizeChangedForDescription;
            base.SizeChanged += OnSizeChangedForDescription;
            QueueDescriptionWidth();
        }
    }

    private static Wpf.Ui.Controls.Button CreateHelpButton()
    {
        Wpf.Ui.Controls.Button button = new()
        {
            Margin = new Thickness(4, 0, 0, 0),
            MinWidth = 20,
            MinHeight = 20,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Appearance = ControlAppearance.Transparent,
            Icon = SymbolRegular.QuestionCircle48,
            Cursor = Cursors.Hand,
            Command = GlobalViewModel.OpenWebpageCommand
        };
        button.SetResourceReference(Wpf.Ui.Controls.Button.IconForegroundProperty, "AccentColorSecondaryBrush");
        button.SetResourceReference(FontSizeProperty, "DefaultIconFontSize");
        Binding label = new($"[{nameof(Strings.Menu_MoreInfo)}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay };
        button.SetBinding(ToolTipProperty, label);
        button.SetBinding(AutomationProperties.NameProperty, label);
        return button;
    }

    private static void OnHeaderExtraChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((OptionControl)d).ApplyHeaderExtra(e.NewValue);
    }

    private void OnSizeChangedForDescription(object sender, SizeChangedEventArgs e)
    {
        QueueDescriptionWidth();
    }

    private void OnInnerContentSizeChangedForDescription(object sender, SizeChangedEventArgs e)
    {
        QueueDescriptionWidth();
    }

    private void QueueDescriptionWidth()
    {
        if (_descriptionWidthQueued || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _descriptionWidthQueued = true;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            (Action)
                delegate
                {
                    _descriptionWidthQueued = false;
                    UpdateDescriptionWidth();
                }
        );
    }

    private void UpdateDescriptionWidth()
    {
        if (!ConstrainDescriptionWidth || _descriptionText is null)
        {
            return;
        }

        if (ActualWidth <= 0d)
        {
            return;
        }

        double reserved = 0d;
        if (_innerPresenter != null)
        {
            reserved = _innerPresenter.ActualWidth + _innerPresenter.Margin.Left + _innerPresenter.Margin.Right;
        }

        double available = ActualWidth - reserved - DescriptionChromeWidth;
        double target = available >= MinimumDescriptionWidth ? available : MinimumDescriptionWidth;
        if (Math.Abs(_descriptionText.MaxWidth - target) > 0.5)
        {
            _descriptionText.MaxWidth = target;
        }

        Voidstrap.UI.LinuxTextGuard.Refresh(_descriptionText);
    }

    private void ApplyHeader(string? value)
    {
        if (_headerText != null)
        {
            _headerText.Text = value ?? string.Empty;
        }
        ApplyAutomationMetadata();
    }

    private void ApplyDescription(string? value)
    {
        if (_descriptionText != null)
        {
            _descriptionText.MarkdownText = value ?? string.Empty;
            _descriptionText.Visibility = (string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible);
        }
        ApplyAutomationMetadata();
    }

    private void ApplyHelpLink(string? value)
    {
        bool hasLink = !string.IsNullOrWhiteSpace(value);
        if (_headerRow == null || (_helpButton == null && !hasLink))
        {
            return;
        }

        if (_helpButton == null)
        {
            _helpButton = CreateHelpButton();
            _headerRow.Children.Insert(1, _helpButton);
        }
        _helpButton.CommandParameter = value;
        _helpButton.Visibility = hasLink ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyHeaderExtra(object? value)
    {
        if (_headerRow == null || (_headerExtra == null && value == null))
        {
            return;
        }

        if (_headerExtra == null)
        {
            _headerExtra = new ContentPresenter { Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _headerRow.Children.Add(_headerExtra);
        }
        _headerExtra.Content = value;
    }

    private void ApplyInnerContent(object? value)
    {
        if (_innerPresenter != null)
        {
            _innerPresenter.Content = value;
        }
        UpdateDescriptionWidth();
        ApplyAutomationMetadata();
    }

    private void ApplyAutomationMetadata()
    {
        if (InnerContent is not Wpf.Ui.Controls.ToggleSwitch toggleSwitch)
        {
            return;
        }

        bool hasContent = toggleSwitch.Content switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true,
        };

        if (hasContent)
        {
            return;
        }

        if (
            string.IsNullOrWhiteSpace(AutomationProperties.GetName(toggleSwitch))
            && AutomationProperties.GetLabeledBy(toggleSwitch) is null
            && _headerText is not null
        )
        {
            AutomationProperties.SetLabeledBy(toggleSwitch, _headerText);
        }

        string currentHelpText = AutomationProperties.GetHelpText(toggleSwitch);
        if (string.IsNullOrWhiteSpace(currentHelpText) || currentHelpText == _ownedAutomationHelpText)
        {
            string helpText = Description ?? string.Empty;
            AutomationProperties.SetHelpText(toggleSwitch, helpText);
            _ownedAutomationHelpText = helpText;
        }
    }
}
