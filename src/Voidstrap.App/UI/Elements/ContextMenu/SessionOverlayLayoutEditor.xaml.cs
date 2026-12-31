using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Voidstrap.Core;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models.Persistable;
using Voidstrap.Resources;
using Voidstrap.UI.Elements.ContextMenu;
using Voidstrap.UI.Elements.Dialogs;
using Voidstrap.UI.Elements.Editor;
using Voidstrap.UI.Elements.Settings.Search;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionOverlayLayoutEditor : Window
{
    internal static SessionOverlayLayoutEditor? ActiveInstance { get; private set; }

    private readonly ImageSource? _gameIcon;

    private readonly Border _stageReadoutWrapper;
    private readonly Border _stageReadoutBorder;
    private readonly StackPanel _stageReadoutPanel;
    private readonly TextBlock _stageReadoutLocationText;
    private readonly TextBlock _stageReadoutSeparatorText;
    private readonly TextBlock _stageReadoutTimeText;

    private readonly Border _stageNotificationWrapper;
    private readonly Border _stageNotificationHost;
    private readonly Grid _stageNotificationShadow;
    private readonly Border _stageNotificationCard;
    private readonly Image _stageNotificationIcon;
    private readonly StackPanel _stageNotificationHeader;
    private readonly TextBlock _stageNotificationHeaderText;
    private readonly TextBlock _stageNotificationTitle;
    private readonly TextBlock _stageNotificationText;

    private readonly Border _stageDockWrapper;
    private readonly Grid _stageDockRoot;
    private readonly Image _stageDockProfileImage;
    private readonly TextBlock _stageDockProfileName;
    private readonly TextBlock _stageDockProfileHandle;
    private readonly Image _stageDockGameImage;
    private readonly TextBlock _stageDockGameTitle;
    private readonly TextBlock _stageDockSessionClock;
    private readonly TextBlock _stageDockServerClock;

    private readonly Border _stageCrosshairWrapper;
    private readonly Image _stageCrosshairImage;

    private readonly Border _stageKeystrokesWrapper;
    private readonly Border _stageKeystrokesHost;

    private readonly Border _stageMusicWrapper;
    private readonly Border _stageMusicIsland;
    private readonly TextBlock _stageMusicText;
    private readonly List<DockActionEditorItem> _dockActionItems = new();

    private OverlayStudioLayer _selectedLayer = OverlayStudioLayer.Readout;
    private bool _panelVisible;
    private OverlayStudioLayer? _stageDraggingLayer;
    private Point _stageDragStartPointer;
    private Point _stageDragStartOrigin;
    private bool _stageDragMoved;
    private long _lastLiveSyncTicks;
    private SessionLiveOverlayCanvasWindow? _screenDragWindow;
    private bool _ready;
    private bool _loading;
    private bool _closed;
    private bool _musicSettingsPresentationQueued;
    private string? _musicPreviewSignature;
    private string? _musicScreenPreviewSignature;
    private bool _dockActionRowsLoaded;
    private bool _refreshingPresetPicker;
    private bool _notificationStageRefreshQueued;
    private bool _applyingCrosshair;
    private IReadOnlyList<string> _keystrokeStyleNames = [];
    private bool _refreshingKeystrokeStyle;
    private bool _applyingKeystrokeStyle;

    private static readonly (string Id, Func<string> Label)[] BuiltInPresetDefinitions =
    [
        ("default", () => Strings.Ui_OverlayStudio_PresetDefault),
        ("tophud", () => Strings.Ui_OverlayStudio_PresetTopBar),
        ("competitive", () => Strings.Ui_OverlayStudio_PresetCompetitive),
        ("streamer", () => Strings.Ui_OverlayStudio_PresetStreamer),
        ("topdock", () => Strings.Ui_OverlayStudio_PresetTopDock),
    ];

    private sealed class DockActionEditorItem : INotifyPropertyChanged
    {
        private bool _isVisible;

        public string Key { get; }
        public string Name { get; }
        public string DefaultGlyph { get; }
        public SymbolRegular Icon { get; }
        public bool HasCustomSymbol { get; }
        public bool HasCustomImage { get; }
        public ImageSource? PreviewImage { get; }
        public bool HasImagePreview => PreviewImage != null;
        public string IconLabel =>
            HasCustomImage ? Strings.Ui_EditorSettings_Image
            : HasCustomSymbol ? Icon.ToString()
            : Strings.Common_Default;
        public string VisibilityLabel => IsVisible ? Strings.Ui_OverlayStudio_DockActionShown : Strings.Ui_OverlayStudio_DockActionHidden;
        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value)
                    return;
                _isVisible = value;
                OnPropertyChanged(nameof(IsVisible));
                OnPropertyChanged(nameof(VisibilityLabel));
            }
        }
        public bool CanHide { get; }
        public bool CanMoveUp { get; }
        public bool CanMoveDown { get; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public DockActionEditorItem(
            SessionDockActionDefinition definition,
            bool isVisible,
            SymbolRegular icon,
            bool hasCustomSymbol,
            bool hasCustomImage,
            ImageSource? previewImage,
            bool canMoveUp,
            bool canMoveDown
        )
        {
            Key = definition.Key;
            Name = definition.Label();
            DefaultGlyph = definition.DefaultGlyph;
            Icon = icon;
            HasCustomSymbol = hasCustomSymbol;
            HasCustomImage = hasCustomImage;
            PreviewImage = previewImage;
            IsVisible = isVisible;
            CanHide = definition.CanHide;
            CanMoveUp = canMoveUp;
            CanMoveDown = canMoveDown;
        }

        private void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private readonly System.Windows.Threading.DispatcherTimer _presetPickerTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    internal bool IsScreenDragActive => _screenDragWindow is { IsVisible: true };

    private static readonly (string Key, Func<string> Label, string Glyph)[] ManagedPanels =
    [
        ("server", () => Strings.ContextMenu_ServerInformation_Title, "\uE946"),
        ("browser", () => Strings.Ui_Session_Servers, "\uE753"),
        ("games", () => Strings.Ui_Session_Games, "\uE7FC"),
        ("chat", () => Strings.Ui_Session_ChatWithFriends, "\uE8BD"),
        ("history", () => Strings.ContextMenu_GameHistory_Title, "\uE81C"),
        ("music", () => Strings.Ui_Session_Music, "\uE8D6"),
        ("reviews", () => Strings.Ui_Session_CommunityRating, "\uE734"),
        ("notifications", () => Strings.Ui_Nav_Settings, "\uE713"),
        ("layout", () => Strings.Ui_OverlayStudio_Title, "\uE759"),
    ];

    public SessionOverlayLayoutEditor(ImageSource? gameIcon = null, Action? sendTestNotification = null)
    {
        _gameIcon = gameIcon;
        Resources[SidebarIconPickerDialog.IconFontResourceKey] = SidebarIconPickerDialog.FullIconFont;
        InitializeComponent();
        KeystrokesStylePicker.Loaded += ConfigureKeystrokesStylePicker;
        NotificationSettings.Initialize(sendTestNotification);
        NotificationSettings.AppearanceChanged += NotificationSettings_AppearanceChanged;
        MusicSettings.Initialize();
        MusicSettings.SettingsChanged += MusicSettings_SettingsChanged;
        Voidstrap.UI.CornerStyle.SetKeep(StageCanvas, true);
        DockActionGrid.Resources[SidebarIconPickerDialog.IconFontResourceKey] = SidebarIconPickerDialog.FullIconFont;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            DockActionGrid.Visibility = Visibility.Collapsed;
            LinuxDockActionList.Visibility = Visibility.Visible;
        }
        Voidstrap.UI.Elements.Editor.VisualStudioTheme.Apply(this);
        StageBackgroundBrush.ImageSource = gameIcon;
        Voidstrap.Utility.DynamicRenderSystem.SetPortableBrushImage(StageImageHost, gameIcon);

        _stageReadoutBorder = SessionLiveOverlayCanvasWindow.BuildExactReadoutElement(
            out _stageReadoutPanel,
            out _stageReadoutLocationText,
            out _stageReadoutSeparatorText,
            out _stageReadoutTimeText
        );
        _stageReadoutWrapper = WrapStageElement(OverlayStudioLayer.Readout, _stageReadoutBorder);

        _stageNotificationHost = SessionLiveOverlayCanvasWindow.BuildExactNotificationElement(
            _gameIcon,
            out _stageNotificationShadow,
            out _stageNotificationCard,
            out _stageNotificationIcon,
            out _stageNotificationHeader,
            out _stageNotificationHeaderText,
            out _stageNotificationTitle,
            out _stageNotificationText
        );
        _stageNotificationWrapper = WrapStageElement(OverlayStudioLayer.Notifications, _stageNotificationHost);

        _stageDockRoot = SessionLiveOverlayCanvasWindow.BuildExactDockElement(
            _gameIcon,
            out _stageDockProfileImage,
            out _stageDockProfileName,
            out _stageDockProfileHandle,
            out _stageDockGameImage,
            out _stageDockGameTitle,
            out _stageDockSessionClock,
            out _stageDockServerClock
        );
        _stageDockWrapper = WrapStageElement(OverlayStudioLayer.Dock, _stageDockRoot);

        _stageCrosshairImage = SessionLiveOverlayCanvasWindow.BuildExactCrosshairElement(48);
        _stageCrosshairWrapper = WrapStageElement(OverlayStudioLayer.Crosshair, _stageCrosshairImage);

        _stageKeystrokesHost = SessionLiveOverlayCanvasWindow.BuildExactKeystrokesElement();
        _stageKeystrokesWrapper = WrapStageElement(OverlayStudioLayer.Keystrokes, _stageKeystrokesHost);

        StageCanvas.Children.Add(_stageReadoutWrapper);
        StageCanvas.Children.Add(_stageNotificationWrapper);
        StageCanvas.Children.Add(_stageDockWrapper);
        StageCanvas.Children.Add(_stageCrosshairWrapper);
        StageCanvas.Children.Add(_stageKeystrokesWrapper);

        _stageMusicText = new TextBlock { FontSize = 9, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _stageMusicText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        StackPanel musicRow = new() { Orientation = Orientation.Horizontal };
        Border musicCover = new() { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 5, 0) };
        musicCover.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        musicRow.Children.Add(musicCover);
        musicRow.Children.Add(_stageMusicText);
        SolidColorBrush musicGreen = new(Color.FromRgb(0x32, 0xD7, 0x4B));
        musicGreen.Freeze();
        for (int i = 0; i < 4; i++)
            musicRow.Children.Add(new System.Windows.Shapes.Rectangle { Width = 1.5, Height = 4 + (i % 2) * 3, Margin = new Thickness(i == 0 ? 6 : 1, 0, 0, 0), Fill = musicGreen, VerticalAlignment = VerticalAlignment.Center });
        _stageMusicIsland = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(4, 3, 8, 3), BorderThickness = new Thickness(1), Child = musicRow };
        _stageMusicIsland.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        _stageMusicIsland.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        _stageMusicWrapper = WrapStageElement(OverlayStudioLayer.Music, _stageMusicIsland);
        StageCanvas.Children.Add(_stageMusicWrapper);

        _ready = true;
        LoadAllControls();
        CrosshairPresetStore.Instance.SettingsChanged += OnCrosshairStoreChanged;
        KeystrokeThemeManager.ActiveThemeChanged += OnKeystrokeThemeChanged;
        KeystrokeThemeManager.ThemesChanged += OnKeystrokeThemeChanged;
        RefreshPresetPickerState();
        ActiveInstance = this;
        SelectLayer(OverlayStudioLayer.Readout);
        Loaded += OnEditorLoaded;
        Closed += OnEditorClosed;
        PreviewKeyDown += OnEditorPreviewKeyDown;
        _presetPickerTimer.Tick += OnPresetPickerTick;
    }

    private void ConfigureKeystrokesStylePicker(object sender, RoutedEventArgs e)
    {
        if (sender is not ComboBox picker)
            return;
        picker.Loaded -= ConfigureKeystrokesStylePicker;
        picker.ApplyTemplate();
        if (picker.Template.FindName("Popup", picker) is not System.Windows.Controls.Primitives.Popup popup)
            return;
        Wpf.Ui.Controls.ComboBoxDropDown.SetIsEnabled(popup, false);
        popup.CustomPopupPlacementCallback = null;
        popup.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
    }

    private Border WrapStageElement(OverlayStudioLayer layer, UIElement child)
    {
        Border wrapper = new()
        {
            Tag = layer,
            Cursor = Cursors.SizeAll,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1.2),
            Child = child,
        };
        wrapper.MouseLeftButtonDown += StageItem_MouseDown;
        wrapper.MouseMove += StageItem_MouseMove;
        wrapper.MouseLeftButtonUp += StageItem_MouseUp;
        return wrapper;
    }

    internal void SetPanelVisible(bool visible)
    {
        if (!visible)
            CloseScreenDragWindow();
        else if (!_panelVisible)
        {
            RefreshKeystrokesMacInputRow();
            NotificationSettings.RefreshFromSettings();
        }
        _panelVisible = visible;
    }

    private void RefreshKeystrokesMacInputRow()
    {
        KeystrokesMacInputRow.Visibility = KeystrokeInputService.MacNeedsInputAccess ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void GrantKeystrokesAccess_Click(object sender, RoutedEventArgs e)
    {
        await KeystrokeInputService.GrantMacInputAccessAsync();
        RefreshKeystrokesMacInputRow();
    }

    private void OnEditorLoaded(object sender, RoutedEventArgs e)
    {
        if (_closed)
            return;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (!_closed)
                {
                    LayoutStagePreview();
                    RebuildPanelsList();
                }
            })
        );
    }

    private void OnEditorClosed(object? sender, EventArgs e)
    {
        if (_closed)
            return;
        _closed = true;
        Loaded -= OnEditorLoaded;
        Closed -= OnEditorClosed;
        PreviewKeyDown -= OnEditorPreviewKeyDown;
        _presetPickerTimer.Stop();
        _presetPickerTimer.Tick -= OnPresetPickerTick;
        NotificationSettings.AppearanceChanged -= NotificationSettings_AppearanceChanged;
        MusicSettings.SettingsChanged -= MusicSettings_SettingsChanged;
        CrosshairPresetStore.Instance.SettingsChanged -= OnCrosshairStoreChanged;
        KeystrokeThemeManager.ActiveThemeChanged -= OnKeystrokeThemeChanged;
        KeystrokeThemeManager.ThemesChanged -= OnKeystrokeThemeChanged;
        MusicSettings.CompletePendingChanges();
        SessionDock.ActiveInstance?.CloseTool(SessionOverlayPresetSaveWindow.ToolKey);
        SessionDock.ActiveInstance?.CloseTool(SessionOverlayPresetSaveWindow.CrosshairToolKey);
        CloseScreenDragWindow();
        SaveEditorSettingsDeferred();
        GC.SuppressFinalize(this);
        if (ReferenceEquals(ActiveInstance, this))
            ActiveInstance = null;
    }

    internal static void ShowNotificationsForActive()
    {
        if (ActiveInstance is { _closed: false } editor)
            editor.SelectLayer(OverlayStudioLayer.Notifications);
    }

    internal static void ShowSettingForActive(SettingsCatalogEntry setting)
    {
        if (ActiveInstance is { _closed: false } editor && Enum.TryParse(setting.Source, out OverlayStudioLayer layer))
            _ = PortableOverlay.RunAsync(editor, () => editor.ShowSettingAsync(layer, setting));
    }

    private async Task ShowSettingAsync(OverlayStudioLayer layer, SettingsCatalogEntry setting)
    {
        const string LOG_IDENT = "SessionOverlayLayoutEditor::ShowSettingAsync";
        try
        {
            SelectLayer(layer);
            if (FindName(setting.Source + "Inspector") is FrameworkElement inspector)
                await SettingFinder.ShowAsync(inspector, setting, CancellationToken.None);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The setting could not be shown: " + ex.Message);
        }
    }

    private void CloseScreenDragWindow()
    {
        if (_screenDragWindow == null)
            return;
        SessionLiveOverlayCanvasWindow window = _screenDragWindow;
        _screenDragWindow = null;
        try
        {
            window.Close();
        }
        catch { }
    }

    private void ScreenDragButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed)
            return;
        if (_screenDragWindow is { IsVisible: true })
        {
            CloseScreenDragWindow();
            return;
        }
        CloseScreenDragWindow();
        _screenDragWindow = new SessionLiveOverlayCanvasWindow(
            _selectedLayer,
            _gameIcon,
            layer =>
            {
                if (_closed)
                    return;
                if (layer != _selectedLayer && layer != OverlayStudioLayer.Panels)
                    SelectLayer(layer);
                LoadAllControls();
                LayoutStagePreview();
            },
            () =>
            {
                if (_closed)
                    return;
                ResetAllCore();
            }
        );
        _screenDragWindow.Closed += OnScreenDragClosed;
        SetHiddenForScreenDrag(true);
        _screenDragWindow.Show();
    }

    private void OnScreenDragClosed(object? sender, EventArgs e)
    {
        if (sender is SessionLiveOverlayCanvasWindow window)
            window.Closed -= OnScreenDragClosed;
        if (ReferenceEquals(sender, _screenDragWindow))
            _screenDragWindow = null;
        SetHiddenForScreenDrag(false);
        if (!_closed)
        {
            if (_selectedLayer == OverlayStudioLayer.Crosshair)
                NotifyCrosshairEdited();
            LoadAllControls();
            LayoutStagePreview();
        }
    }

    private void SetHiddenForScreenDrag(bool hidden)
    {
        if (Window.GetWindow(StageCanvas) is SessionPanelWindow panel)
        {
            panel.SetScreenDragHidden(hidden);
            return;
        }
        Opacity = hidden ? 0 : 1;
        IsHitTestVisible = !hidden;
    }

    private void LoadAllControls()
    {
        if (!_ready || _closed)
            return;
        _loading = true;
        try
        {
            AppSettings prop = App.Settings.Prop;
            OverlayLayoutSettings layout = prop.OverlayLayout ??= new OverlayLayoutSettings();
            NotificationAppearance notif = NotificationStyle.Current;

            ReadoutLocationToggle.IsChecked = prop.ShowServerDetailsUI;
            ReadoutClockToggle.IsChecked = prop.CurrentTimeDisplay;
            Readout24HourToggle.IsChecked = prop.Clock24Hour;
            ReadoutPillToggle.IsChecked = layout.ReadoutHorizontalLayout;
            ReadoutHorizontalSlider.Value = Math.Round(layout.SafeReadoutHorizontal);
            ReadoutVerticalSlider.Value = Math.Round(layout.SafeReadoutVertical);
            ReadoutSpacingSlider.Value = Math.Round(layout.SafeReadoutEdgeSpacing);
            ReadoutScaleSlider.Value = Math.Round(layout.SafeReadoutScale * 100);
            ReadoutOpacitySlider.Value = Math.Round(layout.SafeReadoutOpacity * 100);
            ReadoutCornerSlider.Value = Math.Round(layout.SafeReadoutCornerRadius);

            CrosshairColorHexBox.Text = prop.CrosshairColorHex ?? "#00FF00";
            CrosshairOutlineColorHexBox.Text = prop.CrosshairOutlineColorHex ?? "#000000";
            UpdateCrosshairSwatch(CrosshairColorSwatch, prop.CrosshairColorHex ?? "#00FF00");
            UpdateCrosshairSwatch(CrosshairOutlineSwatch, prop.CrosshairOutlineColorHex ?? "#000000");

            DockBottomEdgeRadio.IsChecked = !layout.DockSideways && !layout.DockTopEdge;
            DockTopEdgeRadio.IsChecked = !layout.DockSideways && layout.DockTopEdge;
            DockLeftEdgeRadio.IsChecked = layout.DockSide == OverlayDockSide.Left;
            DockRightEdgeRadio.IsChecked = layout.DockSide == OverlayDockSide.Right;
            DockHorizontalSlider.Value = Math.Round(layout.SafeDockHorizontal);
            DockSpacingSlider.Value = Math.Round(layout.SafeDockEdgeSpacing);
            DockScaleSlider.Value = Math.Round(layout.SafeDockScale * 100);
            double defaultDimmer = Voidstrap.Utility.Platform.IsWindows ? 0.45 : 0.22;
            DockDimmerSlider.Value = Math.Round(layout.ResolveDockBackdropOpacity(defaultDimmer) * 100);

            CrosshairEnableToggle.IsChecked = prop.Crosshair;
            int shape = Math.Clamp(prop.CrosshairShapeIndex, 0, CrosshairPresetData.ImageShapeIndex);
            CrosshairShapeCross.IsChecked = shape == 0;
            CrosshairShapeDot.IsChecked = shape == 1;
            CrosshairShapeCircle.IsChecked = shape == 2;
            CrosshairSizeSlider.Value = Math.Clamp(prop.CrosshairSize, CrosshairPresetData.MinSize, CrosshairPresetData.MaxSize);
            CrosshairThicknessSlider.Value = Math.Clamp(
                prop.CrosshairLineThickness,
                CrosshairPresetData.MinLineThickness,
                CrosshairPresetData.MaxLineThickness
            );
            CrosshairOutlineSlider.Value = Math.Clamp(prop.CrosshairOutlineThickness, 0, CrosshairRenderer.MaxOutlineThickness);
            CrosshairGapSlider.Value = Math.Clamp(prop.CrosshairGap, 0, CrosshairPresetData.MaxGap);
            CrosshairOpacitySlider.Value = Math.Round(Math.Clamp(prop.CrosshairOpacity, 0.1, 1.0) * 100);
            CrosshairOffsetXSlider.Value = layout.SafeCrosshairOffsetX;
            CrosshairOffsetYSlider.Value = layout.SafeCrosshairOffsetY;

            KeystrokesEnableToggle.IsChecked = prop.KeystrokesOverlayEnabled;
            RefreshKeystrokesMacInputRow();

            MusicSettings.RefreshFromSettings();
            KeystrokesScaleSlider.Value = Math.Round(layout.SafeKeystrokesScale * 100);
            KeystrokesOpacitySlider.Value = Math.Round(layout.SafeKeystrokesOpacity * 100);
            KeystrokesEdgeSlider.Value = Math.Round(layout.SafeKeystrokesEdgeSpacing);
            KeystrokesHorizontalSlider.Value = Math.Round(layout.SafeKeystrokesHorizontal);
            KeystrokesVerticalSlider.Value = Math.Round(layout.SafeKeystrokesVertical);
            RefreshKeystrokeStylePicker();

            UpdateValueLabels();
            NotificationSettings.RefreshFromSettings();
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateValueLabels()
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        ReadoutHorizontalText.Text = ((int)Math.Round(ReadoutHorizontalSlider.Value)).ToString(inv) + "%";
        ReadoutVerticalText.Text = ((int)Math.Round(ReadoutVerticalSlider.Value)).ToString(inv) + "%";
        ReadoutSpacingText.Text = ((int)Math.Round(ReadoutSpacingSlider.Value)).ToString(inv) + " px";
        ReadoutScaleText.Text = ((int)Math.Round(ReadoutScaleSlider.Value)).ToString(inv) + "%";
        ReadoutOpacityText.Text = ((int)Math.Round(ReadoutOpacitySlider.Value)).ToString(inv) + "%";
        ReadoutCornerText.Text = ((int)Math.Round(ReadoutCornerSlider.Value)).ToString(inv) + " px";

        DockPositionLabel.Text = App.Settings.Prop.OverlayLayout?.DockSideways == true ? Strings.Ui_SessionNotify_Vertical : Strings.Ui_SessionNotify_Horizontal;
        DockHorizontalText.Text = ((int)Math.Round(DockHorizontalSlider.Value)).ToString(inv) + "%";
        DockSpacingText.Text = ((int)Math.Round(DockSpacingSlider.Value)).ToString(inv) + " px";
        DockScaleText.Text = ((int)Math.Round(DockScaleSlider.Value)).ToString(inv) + "%";
        DockDimmerText.Text = ((int)Math.Round(DockDimmerSlider.Value)).ToString(inv) + "%";

        CrosshairSizeText.Text = ((int)Math.Round(CrosshairSizeSlider.Value)).ToString(inv) + " px";
        CrosshairThicknessText.Text = ((int)Math.Round(CrosshairThicknessSlider.Value)).ToString(inv) + " px";
        CrosshairOutlineText.Text = ((int)Math.Round(CrosshairOutlineSlider.Value)).ToString(inv) + " px";
        CrosshairGapText.Text = ((int)Math.Round(CrosshairGapSlider.Value)).ToString(inv) + " px";
        CrosshairOpacityText.Text = ((int)Math.Round(CrosshairOpacitySlider.Value)).ToString(inv) + "%";
        int cx = (int)Math.Round(CrosshairOffsetXSlider.Value);
        int cy = (int)Math.Round(CrosshairOffsetYSlider.Value);
        CrosshairOffsetXText.Text = cx.ToString("+#;-#;0", inv) + " px";
        CrosshairOffsetYText.Text = cy.ToString("+#;-#;0", inv) + " px";

        KeystrokesScaleText.Text = ((int)Math.Round(KeystrokesScaleSlider.Value)).ToString(inv) + "%";
        KeystrokesOpacityText.Text = ((int)Math.Round(KeystrokesOpacitySlider.Value)).ToString(inv) + "%";
        KeystrokesEdgeText.Text = ((int)Math.Round(KeystrokesEdgeSlider.Value)).ToString(inv) + " px";
        KeystrokesHorizontalText.Text = ((int)Math.Round(KeystrokesHorizontalSlider.Value)).ToString(inv) + "%";
        KeystrokesVerticalText.Text = ((int)Math.Round(KeystrokesVerticalSlider.Value)).ToString(inv) + "%";
    }

    private void SelectLayer(OverlayStudioLayer layer)
    {
        if (!_ready)
            return;
        _selectedLayer = layer;
        bool wasLoading = _loading;
        _loading = true;
        try
        {
            TabReadout.IsChecked = layer == OverlayStudioLayer.Readout;
            TabNotifications.IsChecked = layer == OverlayStudioLayer.Notifications;
            TabDock.IsChecked = layer == OverlayStudioLayer.Dock;
            TabCrosshair.IsChecked = layer == OverlayStudioLayer.Crosshair;
            TabKeystrokes.IsChecked = layer == OverlayStudioLayer.Keystrokes;
            TabPanels.IsChecked = layer == OverlayStudioLayer.Panels;
            TabMusic.IsChecked = layer == OverlayStudioLayer.Music;
        }
        finally
        {
            _loading = wasLoading;
        }

        ReadoutInspector.Visibility = layer == OverlayStudioLayer.Readout ? Visibility.Visible : Visibility.Collapsed;
        NotificationsInspector.Visibility = layer == OverlayStudioLayer.Notifications ? Visibility.Visible : Visibility.Collapsed;
        DockInspector.Visibility = layer == OverlayStudioLayer.Dock ? Visibility.Visible : Visibility.Collapsed;
        CrosshairInspector.Visibility = layer == OverlayStudioLayer.Crosshair ? Visibility.Visible : Visibility.Collapsed;
        KeystrokesInspector.Visibility = layer == OverlayStudioLayer.Keystrokes ? Visibility.Visible : Visibility.Collapsed;
        PanelsInspector.Visibility = layer == OverlayStudioLayer.Panels ? Visibility.Visible : Visibility.Collapsed;
        MusicInspector.Visibility = layer == OverlayStudioLayer.Music ? Visibility.Visible : Visibility.Collapsed;

        if (layer == OverlayStudioLayer.Dock && !_dockActionRowsLoaded)
            LoadDockActionRows();

        if (layer == OverlayStudioLayer.Panels)
            RebuildPanelsList();

        if (layer == OverlayStudioLayer.Notifications)
            NotificationSettings.RefreshFromSettings();

        UpdateStageSelectionVisuals();
        _screenDragWindow?.RefreshFromEditor(layer);
    }

    private void LayerTab_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse(tag, out OverlayStudioLayer layer))
            return;
        SelectLayer(layer);
    }

    private void StageCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutStagePreview();

    private void LayoutStagePreview()
    {
        if (!_ready || _closed)
            return;

        double stageW = StageCanvas.ActualWidth > 10 ? StageCanvas.ActualWidth : 440;
        double stageH = StageCanvas.ActualHeight > 10 ? StageCanvas.ActualHeight : 220;

        StageGuideVThird1.X1 = stageW / 3.0;
        StageGuideVThird1.X2 = stageW / 3.0;
        StageGuideVThird1.Y1 = 0;
        StageGuideVThird1.Y2 = stageH;

        StageGuideVThird2.X1 = stageW * 2.0 / 3.0;
        StageGuideVThird2.X2 = stageW * 2.0 / 3.0;
        StageGuideVThird2.Y1 = 0;
        StageGuideVThird2.Y2 = stageH;

        StageGuideHThird1.X1 = 0;
        StageGuideHThird1.X2 = stageW;
        StageGuideHThird1.Y1 = stageH / 3.0;
        StageGuideHThird1.Y2 = stageH / 3.0;

        StageGuideHThird2.X1 = 0;
        StageGuideHThird2.X2 = stageW;
        StageGuideHThird2.Y1 = stageH * 2.0 / 3.0;
        StageGuideHThird2.Y2 = stageH * 2.0 / 3.0;

        StageGuideVCenter.X1 = stageW * 0.5;
        StageGuideVCenter.X2 = stageW * 0.5;
        StageGuideVCenter.Y1 = 0;
        StageGuideVCenter.Y2 = stageH;

        StageGuideHCenter.X1 = 0;
        StageGuideHCenter.X2 = stageW;
        StageGuideHCenter.Y1 = stageH * 0.5;
        StageGuideHCenter.Y2 = stageH * 0.5;

        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        NotificationAppearance notif = NotificationStyle.Current;
        double stageScale = Math.Clamp(stageW / 1600.0, 0.25, 0.42);

        SessionLiveOverlayCanvasWindow.ApplyExactReadoutConfiguration(
            _stageReadoutBorder,
            _stageReadoutPanel,
            _stageReadoutLocationText,
            _stageReadoutSeparatorText,
            _stageReadoutTimeText,
            stageScale
        );
        _stageReadoutWrapper.Visibility = SessionLiveOverlayCanvasWindow.ReadoutEnabled ? Visibility.Visible : Visibility.Collapsed;
        _stageReadoutWrapper.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double rGap = Math.Max(4, layout.SafeReadoutEdgeSpacing * stageScale);
        double rMinX = rGap;
        double rMaxX = Math.Max(rMinX, stageW - _stageReadoutWrapper.DesiredSize.Width - rGap);
        double rMinY = rGap;
        double rMaxY = Math.Max(rMinY, stageH - _stageReadoutWrapper.DesiredSize.Height - rGap);
        Canvas.SetLeft(_stageReadoutWrapper, rMinX + (rMaxX - rMinX) * (layout.SafeReadoutHorizontal / 100.0));
        Canvas.SetTop(_stageReadoutWrapper, rMinY + (rMaxY - rMinY) * (layout.SafeReadoutVertical / 100.0));

        LayoutStageNotificationPreview(stageW, stageH, stageScale, notif);

        ApplyStageDock(stageScale);
        Size dockSize = _stageDockWrapper.DesiredSize;
        double dockFit = Math.Min(1, Math.Min((stageW - 12) / Math.Max(1, dockSize.Width), (stageH - 12) / Math.Max(1, dockSize.Height)));
        if (dockFit < 1)
            ApplyStageDock(stageScale * dockFit);
        double dGap = Math.Max(4, layout.SafeDockEdgeSpacing * stageScale);
        double dMinX = 6;
        if (layout.DockSideways)
        {
            double dMaxY = Math.Max(dMinX, stageH - _stageDockWrapper.DesiredSize.Height - 6);
            Canvas.SetTop(_stageDockWrapper, dMinX + (dMaxY - dMinX) * (layout.SafeDockHorizontal / 100.0));
            Canvas.SetLeft(_stageDockWrapper, layout.DockSide == OverlayDockSide.Left ? dGap : Math.Max(dGap, stageW - _stageDockWrapper.DesiredSize.Width - dGap));
        }
        else
        {
            double dMaxX = Math.Max(dMinX, stageW - _stageDockWrapper.DesiredSize.Width - 6);
            Canvas.SetLeft(_stageDockWrapper, dMinX + (dMaxX - dMinX) * (layout.SafeDockHorizontal / 100.0));
            Canvas.SetTop(_stageDockWrapper, layout.DockTopEdge ? dGap : Math.Max(dGap, stageH - _stageDockWrapper.DesiredSize.Height - dGap));
        }

        SessionLiveOverlayCanvasWindow.ApplyExactCrosshairConfiguration(
            this,
            _stageCrosshairImage,
            Math.Max(28, Math.Round(128 * stageScale))
        );
        _stageCrosshairWrapper.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double cScale = stageW / 1280.0;
        double cLeft = (stageW - _stageCrosshairWrapper.DesiredSize.Width) * 0.5 + layout.SafeCrosshairOffsetX * cScale;
        double cTop = (stageH - _stageCrosshairWrapper.DesiredSize.Height) * 0.5 + layout.SafeCrosshairOffsetY * cScale;
        Canvas.SetLeft(_stageCrosshairWrapper, Math.Clamp(cLeft, 0, Math.Max(0, stageW - _stageCrosshairWrapper.DesiredSize.Width)));
        Canvas.SetTop(_stageCrosshairWrapper, Math.Clamp(cTop, 0, Math.Max(0, stageH - _stageCrosshairWrapper.DesiredSize.Height)));

        SessionLiveOverlayCanvasWindow.ApplyExactKeystrokesConfiguration(_stageKeystrokesHost, stageScale);
        _stageKeystrokesWrapper.Visibility = App.Settings.Prop.KeystrokesOverlayEnabled ? Visibility.Visible : Visibility.Collapsed;
        _stageKeystrokesWrapper.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double kGap = layout.SafeKeystrokesEdgeSpacing * stageScale;
        double kMinX = kGap;
        double kMaxX = Math.Max(kMinX, stageW - _stageKeystrokesWrapper.DesiredSize.Width - kGap);
        double kMinY = kGap;
        double kMaxY = Math.Max(kMinY, stageH - _stageKeystrokesWrapper.DesiredSize.Height - kGap);
        Canvas.SetLeft(_stageKeystrokesWrapper, kMinX + (kMaxX - kMinX) * (layout.SafeKeystrokesHorizontal / 100.0));
        Canvas.SetTop(_stageKeystrokesWrapper, kMinY + (kMaxY - kMinY) * (layout.SafeKeystrokesVertical / 100.0));

        _stageMusicText.Text = Strings.Ui_MusicIsland_Title;
        MusicIslandSettings music = App.Settings.Prop.MusicIsland;
        _stageMusicIsland.Opacity = App.Settings.Prop.MusicIslandOverlay ? 1 : 0.45;
        _stageMusicIsland.Width = Math.Max(48, music.Width * stageScale);
        _stageMusicWrapper.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Point musicPoint = MusicStagePoint(music, stageW, stageH, _stageMusicWrapper.DesiredSize, stageScale);
        Canvas.SetLeft(_stageMusicWrapper, musicPoint.X);
        Canvas.SetTop(_stageMusicWrapper, musicPoint.Y);

        UpdateStageSelectionVisuals();
        _musicPreviewSignature = MusicPreviewSignature();
    }

    private void LayoutStageNotificationPreview(
        double stageW,
        double stageH,
        double stageScale,
        NotificationAppearance notif
    )
    {
        SessionLiveOverlayCanvasWindow.ApplyExactNotificationConfiguration(
            this,
            _stageNotificationHost,
            _stageNotificationShadow,
            _stageNotificationCard,
            _stageNotificationHeader,
            _stageNotificationHeaderText,
            _stageNotificationTitle,
            _stageNotificationText,
            stageScale
        );
        _stageNotificationWrapper.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double nGap = Math.Max(2, notif.SafeEdgeSpacing * stageScale);
        double nMinX = nGap;
        double nMaxX = Math.Max(nMinX, stageW - _stageNotificationWrapper.DesiredSize.Width - nGap);
        double nMinY = nGap;
        double nMaxY = Math.Max(nMinY, stageH - _stageNotificationWrapper.DesiredSize.Height - nGap);
        Canvas.SetLeft(_stageNotificationWrapper, nMinX + (nMaxX - nMinX) * (notif.SafeHorizontal / 100.0));
        Canvas.SetTop(_stageNotificationWrapper, nMinY + (nMaxY - nMinY) * (notif.SafeVertical / 100.0));
    }

    private void UpdateStageNotificationPreview()
    {
        if (!_ready || _closed)
            return;
        double stageW = StageCanvas.ActualWidth > 10 ? StageCanvas.ActualWidth : 440;
        double stageH = StageCanvas.ActualHeight > 10 ? StageCanvas.ActualHeight : 220;
        double stageScale = Math.Clamp(stageW / 1600.0, 0.25, 0.42);
        LayoutStageNotificationPreview(stageW, stageH, stageScale, NotificationStyle.Current);
        UpdateStageCoordBadge();
    }

    private void NotificationSettings_AppearanceChanged(object? sender, EventArgs e)
    {
        if (_closed || _notificationStageRefreshQueued)
            return;
        _notificationStageRefreshQueued = true;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Render,
            new Action(() =>
            {
                _notificationStageRefreshQueued = false;
                if (!_closed)
                {
                    UpdateStageNotificationPreview();
                    UpdatePresetPickerAfterNotificationChange();
                }
            })
        );
    }

    private void UpdatePresetPickerAfterNotificationChange()
    {
        if (!_ready || _closed)
            return;
        AppSettings prop = App.Settings.Prop;
        SessionOverlayPresetData current = SessionOverlayPresetData.Capture(prop);
        bool matchesActive = prop.SessionOverlayPresetSnapshot?.Matches(current) == true;
        bool matchesSaved = prop.SessionOverlayPresets?.Any(preset => preset.Settings?.Matches(current) == true) == true;
        bool showsUnsaved = PresetPicker.SelectedItem is ComboBoxItem { Tag: "unsaved" };
        if (matchesActive || matchesSaved || !showsUnsaved)
            RefreshPresetPickerState();
    }

    private void ApplyStageDock(double scale)
    {
        SessionLiveOverlayCanvasWindow.ApplyExactDockConfiguration(
            _stageDockRoot,
            _stageDockProfileImage,
            _stageDockProfileName,
            _stageDockProfileHandle,
            _stageDockGameImage,
            _stageDockGameTitle,
            _stageDockSessionClock,
            _stageDockServerClock,
            _gameIcon,
            scale
        );
        _stageDockWrapper.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    private void UpdateStageSelectionVisuals()
    {
        HighlightStageBox(_stageReadoutWrapper, _selectedLayer == OverlayStudioLayer.Readout);
        HighlightStageBox(_stageNotificationWrapper, _selectedLayer == OverlayStudioLayer.Notifications);
        HighlightStageBox(_stageDockWrapper, _selectedLayer == OverlayStudioLayer.Dock);
        HighlightStageBox(_stageCrosshairWrapper, _selectedLayer == OverlayStudioLayer.Crosshair);
        HighlightStageBox(_stageKeystrokesWrapper, _selectedLayer == OverlayStudioLayer.Keystrokes);
        HighlightStageBox(_stageMusicWrapper, _selectedLayer == OverlayStudioLayer.Music);

        UpdateStageCoordBadge();
    }

    private void UpdateStageCoordBadge()
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new OverlayLayoutSettings();
        NotificationAppearance notif = NotificationStyle.Current;
        StageCoordBadge.Text = _selectedLayer switch
        {
            OverlayStudioLayer.Readout => string.Create(
                CultureInfo.InvariantCulture,
                $"{Strings.Ui_OverlayStudio_LayerReadout}: X {Math.Round(layout.SafeReadoutHorizontal)}% · Y {Math.Round(layout.SafeReadoutVertical)}%"
            ),
            OverlayStudioLayer.Notifications => string.Create(
                CultureInfo.InvariantCulture,
                $"{Strings.Ui_OverlayStudio_LayerNotifications}: X {Math.Round(notif.SafeHorizontal)}% · Y {Math.Round(notif.SafeVertical)}%"
            ),
            OverlayStudioLayer.Dock => string.Create(
                CultureInfo.InvariantCulture,
                $"{Strings.Ui_OverlayStudio_LayerDock}: {SessionLiveOverlayCanvasWindow.DockEdgeLabel(layout)} · {(layout.DockSideways ? "Y" : "X")} {Math.Round(layout.SafeDockHorizontal)}%"
            ),
            OverlayStudioLayer.Crosshair => string.Create(
                CultureInfo.InvariantCulture,
                $"{Strings.Ui_OverlayStudio_LayerCrosshair}: {layout.SafeCrosshairOffsetX:+#;-#;0}, {layout.SafeCrosshairOffsetY:+#;-#;0} px"
            ),
            OverlayStudioLayer.Keystrokes => string.Create(
                CultureInfo.InvariantCulture,
                $"{Strings.Ui_OverlayStudio_LayerKeystrokes}: X {Math.Round(layout.SafeKeystrokesHorizontal)}% · Y {Math.Round(layout.SafeKeystrokesVertical)}%"
            ),
            OverlayStudioLayer.Music => Strings.Ui_OverlayStudio_LayerMusic + ": " + MusicIslandLabel(App.Settings.Prop.MusicIsland),
            _ => Strings.Ui_OverlayStudio_LayerPanels,
        };
    }

    private static void HighlightStageBox(Border box, bool selected)
    {
        box.BorderThickness = new Thickness(selected ? 1.5 : 1.0);
        if (selected)
            box.SetResourceReference(Border.BorderBrushProperty, "TextFillColorSecondaryBrush");
        else
            box.BorderBrush = Brushes.Transparent;
        Panel.SetZIndex(box, selected ? 20 : 10);
    }

    private void StageItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: OverlayStudioLayer layer } box)
            return;
        SelectLayer(layer);
        _stageDraggingLayer = layer;
        _stageDragStartPointer = e.GetPosition(StageCanvas);
        _stageDragMoved = false;
        double left = Canvas.GetLeft(box);
        double top = Canvas.GetTop(box);
        _stageDragStartOrigin = new Point(double.IsNaN(left) ? 0 : left, double.IsNaN(top) ? 0 : top);
        box.CaptureMouse();
        e.Handled = true;
    }

    private void StageItem_MouseMove(object sender, MouseEventArgs e)
    {
        if (_stageDraggingLayer is not OverlayStudioLayer layer || sender is not Border box || !box.IsMouseCaptured)
            return;

        double stageW = Math.Max(100, StageCanvas.ActualWidth);
        double stageH = Math.Max(80, StageCanvas.ActualHeight);
        double stageScale = Math.Clamp(stageW / 1600.0, 0.25, 0.42);
        Point pointer = e.GetPosition(StageCanvas);
        if (!_stageDragMoved)
        {
            if (Math.Abs(pointer.X - _stageDragStartPointer.X) < 3 && Math.Abs(pointer.Y - _stageDragStartPointer.Y) < 3)
                return;
            _stageDragMoved = true;
        }
        double nextLeft = _stageDragStartOrigin.X + (pointer.X - _stageDragStartPointer.X);
        double nextTop = _stageDragStartOrigin.Y + (pointer.Y - _stageDragStartPointer.Y);

        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double elemW = box.DesiredSize.Width;
        double elemH = box.DesiredSize.Height;

        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        NotificationAppearance notif = NotificationStyle.Current;

        if (layer == OverlayStudioLayer.Readout)
        {
            double gap = Math.Max(4, layout.SafeReadoutEdgeSpacing * stageScale);
            double minX = gap;
            double maxX = Math.Max(minX + 1, stageW - elemW - gap);
            double minY = gap;
            double maxY = Math.Max(minY + 1, stageH - elemH - gap);
            layout.ReadoutHorizontal = Math.Round(SnapStagePercent(Math.Clamp((nextLeft - minX) / (maxX - minX) * 100.0, 0, 100)));
            layout.ReadoutVertical = Math.Round(SnapStagePercent(Math.Clamp((nextTop - minY) / (maxY - minY) * 100.0, 0, 100)));
        }
        else if (layer == OverlayStudioLayer.Notifications)
        {
            double gap = Math.Max(2, notif.SafeEdgeSpacing * stageScale);
            double minX = gap;
            double maxX = Math.Max(minX + 1, stageW - elemW - gap);
            double minY = gap;
            double maxY = Math.Max(minY + 1, stageH - elemH - gap);
            notif.PositionMigrated = true;
            notif.Horizontal = Math.Round(SnapStagePercent(Math.Clamp((nextLeft - minX) / (maxX - minX) * 100.0, 0, 100)));
            notif.Vertical = Math.Round(SnapStagePercent(Math.Clamp((nextTop - minY) / (maxY - minY) * 100.0, 0, 100)));
            App.Settings.Prop.NotificationAppearance = notif.Copy();
        }
        else if (layer == OverlayStudioLayer.Dock)
        {
            if (SessionLiveOverlayCanvasWindow.DragDock(layout, pointer, nextLeft, nextTop, elemW, elemH, stageW, stageH, 6, true))
            {
                LayoutStagePreview();
                _stageDragStartPointer = pointer;
                double movedLeft = Canvas.GetLeft(box);
                double movedTop = Canvas.GetTop(box);
                _stageDragStartOrigin = new Point(double.IsNaN(movedLeft) ? 0 : movedLeft, double.IsNaN(movedTop) ? 0 : movedTop);
                SessionDock.ActiveInstance?.RefreshLayoutLive();
                UpdateValueLabels();
                e.Handled = true;
                return;
            }
        }
        else if (layer == OverlayStudioLayer.Crosshair)
        {
            double cScale = Math.Max(0.1, stageW / 1280.0);
            double centerLeft = (stageW - elemW) * 0.5;
            double centerTop = (stageH - elemH) * 0.5;
            int offsetX = (int)Math.Round((nextLeft - centerLeft) / cScale);
            int offsetY = (int)Math.Round((nextTop - centerTop) / cScale);
            if (Math.Abs(offsetX) <= 6)
                offsetX = 0;
            if (Math.Abs(offsetY) <= 6)
                offsetY = 0;
            layout.CrosshairOffsetX = Math.Clamp(offsetX, -200, 200);
            layout.CrosshairOffsetY = Math.Clamp(offsetY, -200, 200);
        }
        else if (layer == OverlayStudioLayer.Keystrokes)
        {
            double gap = layout.SafeKeystrokesEdgeSpacing * stageScale;
            double minX = gap;
            double maxX = Math.Max(minX + 1, stageW - elemW - gap);
            double minY = gap;
            double maxY = Math.Max(minY + 1, stageH - elemH - gap);
            layout.KeystrokesHorizontal = Math.Round(SnapStagePercent(Math.Clamp((nextLeft - minX) / (maxX - minX) * 100.0, 0, 100)));
            layout.KeystrokesVertical = Math.Round(SnapStagePercent(Math.Clamp((nextTop - minY) / (maxY - minY) * 100.0, 0, 100)));
        }
        else if (layer == OverlayStudioLayer.Music)
        {
            MusicIslandSettings music = App.Settings.Prop.MusicIsland;
            double gap = MusicStageGap(music, stageScale);
            double minX = gap;
            double maxX = Math.Max(minX + 1, stageW - elemW - gap);
            music.Horizontal = (int)Math.Round(SnapStagePercent(Math.Clamp((nextLeft - minX) / (maxX - minX) * 100.0, 0, 100)));
            if (music.Style == MusicIslandStyle.Capsule)
            {
                double minY = gap;
                double maxY = Math.Max(minY + 1, stageH - elemH - gap);
                music.Vertical = (int)Math.Round(SnapStagePercent(Math.Clamp((nextTop - minY) / (maxY - minY) * 100.0, 0, 100)));
            }
        }

        if (layer == OverlayStudioLayer.Music || layer == OverlayStudioLayer.Dock)
        {
            Canvas.SetLeft(box, Math.Clamp(nextLeft, 0, Math.Max(0, stageW - elemW)));
            if (layer != OverlayStudioLayer.Music || App.Settings.Prop.MusicIsland.Style == MusicIslandStyle.Capsule)
                Canvas.SetTop(box, Math.Clamp(nextTop, 0, Math.Max(0, stageH - elemH)));
            UpdateStageSelectionVisuals();
        }
        else if (layer == OverlayStudioLayer.Notifications)
        {
            UpdateStageNotificationPreview();
        }
        else
        {
            LayoutStagePreview();
        }

        long now = Environment.TickCount64;
        if (now - _lastLiveSyncTicks >= 50)
        {
            _lastLiveSyncTicks = now;
            if (layer != OverlayStudioLayer.Music)
                RefreshLiveOverlay(layer);
            _screenDragWindow?.RefreshFromEditor(_selectedLayer);
        }
        e.Handled = true;
    }

    private void StageItem_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border box && box.IsMouseCaptured)
        {
            box.ReleaseMouseCapture();
        }
        bool moved = _stageDraggingLayer != null && _stageDragMoved;
        _stageDraggingLayer = null;
        _stageDragMoved = false;
        if (moved)
            CommitLayerChange();
        e.Handled = true;
    }

    private void CommitLayerChange()
    {
        if (_selectedLayer == OverlayStudioLayer.Crosshair)
            NotifyCrosshairEdited();
        RefreshAllLiveOverlays();
        SaveEditorSettingsDeferred();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void OnCrosshairStoreChanged()
    {
        if (_closed)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnCrosshairStoreChanged));
            return;
        }
        if (_applyingCrosshair)
            return;
        LoadAllControls();
        LayoutStagePreview();
        RefreshPresetPickerState();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void NotifyCrosshairEdited()
    {
        bool previous = _applyingCrosshair;
        _applyingCrosshair = true;
        try
        {
            CrosshairPresetStore.Instance.NotifyExternalChange();
        }
        finally
        {
            _applyingCrosshair = previous;
        }
    }

    private static double MusicStageGap(MusicIslandSettings music, double stageScale) =>
        music.Style == MusicIslandStyle.Capsule ? Math.Max(4, music.EdgeSpacing * stageScale) : 6;

    internal static Point MusicStagePoint(MusicIslandSettings music, double stageW, double stageH, Size size, double stageScale)
    {
        double gap = MusicStageGap(music, stageScale);
        double minX = Math.Min(gap, Math.Max(0, (stageW - size.Width) * 0.5));
        double maxX = Math.Max(minX, stageW - size.Width - minX);
        double left = minX + (maxX - minX) * Math.Clamp(music.Horizontal, 0, 100) / 100.0;
        if (music.Style == MusicIslandStyle.Notch)
            return new Point(left, Math.Min(6, Math.Max(0, stageH - size.Height)));
        double minY = Math.Min(gap, Math.Max(0, (stageH - size.Height) * 0.5));
        double maxY = Math.Max(minY, stageH - size.Height - minY);
        double top = minY + (maxY - minY) * Math.Clamp(music.Vertical, 0, 100) / 100.0;
        return new Point(left, top);
    }

    internal static void ResetMusicPosition(MusicIslandSettings music)
    {
        music.Horizontal = 50;
        music.Vertical = 0;
        music.EdgeSpacing = 8;
    }

    internal static string MusicIslandLabel(MusicIslandSettings music)
    {
        if (music.Style == MusicIslandStyle.Notch)
            return string.Create(CultureInfo.InvariantCulture, $"{Strings.Ui_MusicIsland_StyleNotch}: X {music.Horizontal}%");
        return string.Create(CultureInfo.InvariantCulture, $"{Strings.Ui_MusicIsland_StyleCapsule}: X {music.Horizontal}% · Y {music.Vertical}%");
    }

    private void MusicSettings_SettingsChanged(object? sender, EventArgs e)
    {
        if (_closed || _musicSettingsPresentationQueued)
            return;
        _musicSettingsPresentationQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(RefreshMusicSettingsPresentation));
    }

    private void RefreshMusicSettingsPresentation()
    {
        _musicSettingsPresentationQueued = false;
        if (_closed)
            return;
        string signature = MusicPreviewSignature();
        if (string.Equals(signature, _musicPreviewSignature, StringComparison.Ordinal))
            return;
        _musicPreviewSignature = signature;
        RefreshPresetPickerState();
        LayoutStagePreview();
        string screenSignature = MusicScreenPreviewSignature();
        if (!string.Equals(screenSignature, _musicScreenPreviewSignature, StringComparison.Ordinal))
        {
            _musicScreenPreviewSignature = screenSignature;
            _screenDragWindow?.RefreshFromEditor(OverlayStudioLayer.Music);
        }
    }

    private static string MusicPreviewSignature()
    {
        AppSettings prop = App.Settings.Prop;
        MusicIslandSettings music = prop.MusicIsland;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{prop.MusicIslandOverlay}|{music.Border}|{music.Scale}|{music.Width}|{music.Opacity}|{(int)music.Style}|{music.Horizontal}|{music.Vertical}|{music.EdgeSpacing}|{music.ShowArtwork}|{music.ShowArtist}|{music.ShowMeter}|{(int)music.TimeDisplay}|{music.ShowProgress}|{music.ShowVolume}|{music.ShowMusicButton}|{(int)music.ButtonSide}"
        );
    }

    private static string MusicScreenPreviewSignature()
    {
        AppSettings prop = App.Settings.Prop;
        MusicIslandSettings music = prop.MusicIsland;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{prop.MusicIslandOverlay}|{(int)music.Style}|{music.Horizontal}|{music.Vertical}|{music.EdgeSpacing}"
        );
    }

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_ready || _closed || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down))
            return;
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem or Slider)
            return;
        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5 : 1;
        double dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
        double dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        switch (_selectedLayer)
        {
            case OverlayStudioLayer.Readout:
                layout.ReadoutHorizontal = Math.Clamp(layout.SafeReadoutHorizontal + dx, 0, 100);
                layout.ReadoutVertical = Math.Clamp(layout.SafeReadoutVertical + dy, 0, 100);
                break;
            case OverlayStudioLayer.Notifications:
                NotificationAppearance notif = NotificationStyle.Current;
                notif.PositionMigrated = true;
                notif.Horizontal = Math.Clamp(notif.SafeHorizontal + dx, 0, 100);
                notif.Vertical = Math.Clamp(notif.SafeVertical + dy, 0, 100);
                App.Settings.Prop.NotificationAppearance = notif.Copy();
                break;
            case OverlayStudioLayer.Dock:
                if (layout.DockSideways)
                {
                    layout.DockHorizontal = Math.Clamp(layout.SafeDockHorizontal + dy, 0, 100);
                    if (dx != 0)
                        layout.DockSide = dx < 0 ? OverlayDockSide.Left : OverlayDockSide.Right;
                    break;
                }
                layout.DockHorizontal = Math.Clamp(layout.SafeDockHorizontal + dx, 0, 100);
                if (dy != 0)
                    layout.DockTopEdge = dy < 0;
                break;
            case OverlayStudioLayer.Crosshair:
                layout.CrosshairOffsetX = (int)Math.Clamp(layout.SafeCrosshairOffsetX + dx * 2, -200, 200);
                layout.CrosshairOffsetY = (int)Math.Clamp(layout.SafeCrosshairOffsetY + dy * 2, -200, 200);
                break;
            case OverlayStudioLayer.Keystrokes:
                layout.KeystrokesHorizontal = Math.Clamp(layout.SafeKeystrokesHorizontal + dx, 0, 100);
                layout.KeystrokesVertical = Math.Clamp(layout.SafeKeystrokesVertical + dy, 0, 100);
                break;
            case OverlayStudioLayer.Music:
                MusicIslandSettings music = App.Settings.Prop.MusicIsland;
                music.Horizontal = (int)Math.Clamp(music.Horizontal + dx, 0, 100);
                if (music.Style == MusicIslandStyle.Capsule)
                    music.Vertical = (int)Math.Clamp(music.Vertical + dy, 0, 100);
                Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.Reconcile();
                break;
            default:
                return;
        }
        CommitLayerChange();
        e.Handled = true;
    }

    private static double SnapStagePercent(double value)
    {
        ReadOnlySpan<double> targets = [0, 50, 100];
        foreach (double target in targets)
        {
            if (Math.Abs(value - target) <= 4.0)
                return target;
        }
        return value;
    }

    private void QuickAnchor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string raw })
            return;
        string[] parts = raw.Split(',');
        if (
            parts.Length != 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double anchorX)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double anchorY)
        )
            return;

        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        NotificationAppearance notif = NotificationStyle.Current;

        if (_selectedLayer == OverlayStudioLayer.Readout)
        {
            layout.ReadoutHorizontal = anchorX;
            layout.ReadoutVertical = anchorY;
            OverlayWindow.Reconcile();
        }
        else if (_selectedLayer == OverlayStudioLayer.Notifications)
        {
            notif.PositionMigrated = true;
            notif.Horizontal = anchorX;
            notif.Vertical = anchorY;
            App.Settings.Prop.NotificationAppearance = notif.Copy();
            NotificationWindow.RefreshPresenting();
        }
        else if (_selectedLayer == OverlayStudioLayer.Dock)
        {
            SessionLiveOverlayCanvasWindow.AnchorDock(layout, anchorX, anchorY);
            SessionDock.ActiveInstance?.RefreshLayoutLive();
        }
        else if (_selectedLayer == OverlayStudioLayer.Crosshair)
        {
            layout.CrosshairOffsetX =
                anchorX < 50 ? -60
                : anchorX > 50 ? 60
                : 0;
            layout.CrosshairOffsetY =
                anchorY < 50 ? -60
                : anchorY > 50 ? 60
                : 0;
            NotifyCrosshairEdited();
        }
        else if (_selectedLayer == OverlayStudioLayer.Keystrokes)
        {
            layout.KeystrokesHorizontal = anchorX;
            layout.KeystrokesVertical = anchorY;
            KeystrokeOverlayWindow.Reconcile();
        }
        else if (_selectedLayer == OverlayStudioLayer.Music)
        {
            MusicIslandSettings music = App.Settings.Prop.MusicIsland;
            music.Horizontal = (int)Math.Clamp(Math.Round(anchorX), 0, 100);
            if (music.Style == MusicIslandStyle.Capsule)
                music.Vertical = (int)Math.Clamp(Math.Round(anchorY), 0, 100);
            Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.Reconcile();
        }

        SaveEditorSettingsDeferred();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void ReadoutControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        AppSettings prop = App.Settings.Prop;
        OverlayLayoutSettings layout = prop.OverlayLayout ??= new OverlayLayoutSettings();
        prop.ShowServerDetailsUI = ReadoutLocationToggle.IsChecked == true;
        prop.CurrentTimeDisplay = ReadoutClockToggle.IsChecked == true;
        prop.Clock24Hour = Readout24HourToggle.IsChecked == true;
        layout.ReadoutHorizontalLayout = ReadoutPillToggle.IsChecked == true;
        OverlayWindow.Reconcile();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void ReadoutSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _loading)
            return;
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.ReadoutHorizontal = Math.Round(ReadoutHorizontalSlider.Value);
        layout.ReadoutVertical = Math.Round(ReadoutVerticalSlider.Value);
        layout.ReadoutEdgeSpacing = Math.Round(ReadoutSpacingSlider.Value);
        layout.ReadoutScale = Math.Round(ReadoutScaleSlider.Value) / 100.0;
        layout.ReadoutOpacity = Math.Round(ReadoutOpacitySlider.Value) / 100.0;
        layout.ReadoutCornerRadius = Math.Round(ReadoutCornerSlider.Value);
        UpdateValueLabels();
        OverlayWindow.Reconcile();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void DockEdge_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.DockTopEdge = DockTopEdgeRadio.IsChecked == true;
        layout.DockSide =
            DockLeftEdgeRadio.IsChecked == true ? OverlayDockSide.Left
            : DockRightEdgeRadio.IsChecked == true ? OverlayDockSide.Right
            : OverlayDockSide.None;
        UpdateValueLabels();
        SessionDock.ActiveInstance?.RefreshLayoutLive();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void DockSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _loading)
            return;
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.DockHorizontal = Math.Round(DockHorizontalSlider.Value);
        layout.DockEdgeSpacing = Math.Round(DockSpacingSlider.Value);
        layout.DockScale = Math.Round(DockScaleSlider.Value) / 100.0;
        layout.DockBackdropOpacity = Math.Round(DockDimmerSlider.Value) / 100.0;
        UpdateValueLabels();
        SessionDock.ActiveInstance?.RefreshLayoutLive();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void LoadDockActionRows()
    {
        const string LOG_IDENT = "SessionOverlayLayoutEditor::LoadDockActionRows";
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.DockActionOrder ??= [];
        layout.DockHiddenActions ??= [];
        layout.DockActionIcons ??= [];
        layout.DockActionIconImages ??= [];

        List<string> order = SessionDock.GetDockActionOrder(layout).Where(key => key != "clips").ToList();
        HashSet<string> hidden = new HashSet<string>(layout.DockHiddenActions, StringComparer.Ordinal);
        _dockActionItems.Clear();
        for (int i = 0; i < order.Count; i++)
        {
            SessionDockActionDefinition definition = SessionDock.DockActionDefinitions.First(item => item.Key == order[i]);
            SymbolRegular icon = GetDefaultDockActionIcon(definition);
            bool hasCustomSymbol =
                layout.DockActionIcons.TryGetValue(definition.Key, out string? iconName)
                && Enum.TryParse(iconName, out icon)
                && SidebarIconPickerDialog.CanRender(icon)
                && !layout.DockActionIconImages.ContainsKey(definition.Key);
            if (!hasCustomSymbol)
                icon = GetDefaultDockActionIcon(definition);

            ImageSource? preview = null;
            bool hasCustomImage = layout.DockActionIconImages.TryGetValue(definition.Key, out string? imagePath);
            if (hasCustomImage)
            {
                preview = SafeImaging.FromFile(imagePath, 48);
                if (preview == null)
                    App.Logger?.WriteLine(LOG_IDENT, "Could not load the dock icon image " + imagePath);
            }

            _dockActionItems.Add(
                new DockActionEditorItem(
                    definition,
                    !definition.CanHide || !hidden.Contains(definition.Key),
                    icon,
                    hasCustomSymbol,
                    hasCustomImage,
                    preview,
                    i > 0,
                    i < order.Count - 1
                )
            );
        }
        DockActionGrid.ItemsSource = _dockActionItems.ToList();
        LinuxDockActionList.ItemsSource = _dockActionItems.ToList();
        _dockActionRowsLoaded = true;
    }

    private void DockActionGrid_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not FrameworkElement { Parent: UIElement parent })
            return;

        e.Handled = true;
        parent.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        });
    }

    private static SymbolRegular GetDefaultDockActionIcon(SessionDockActionDefinition definition)
    {
        return Enum.TryParse(definition.DefaultSymbol, out SymbolRegular icon) && SidebarIconPickerDialog.CanRender(icon)
            ? icon
            : SymbolRegular.Apps24;
    }

    private void DockActionVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Ui.Controls.Button button || button.Tag is not DockActionEditorItem item || !item.CanHide)
            return;

        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        List<string> hidden = layout.DockHiddenActions ??= [];
        hidden.RemoveAll(key => string.Equals(key, item.Key, StringComparison.Ordinal));
        item.IsVisible = !item.IsVisible;
        if (!item.IsVisible)
            hidden.Add(item.Key);
        SaveEditorSettingsDeferred();
        SessionDock.ActiveInstance?.RefreshDockActionVisibilityLive(item.Key);
    }

    private void MoveDockActionUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DockActionEditorItem item })
            MoveDockAction(item, -1);
    }

    private void MoveDockActionDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DockActionEditorItem item })
            MoveDockAction(item, 1);
    }

    private void MoveDockAction(DockActionEditorItem item, int direction)
    {
        int index = _dockActionItems.IndexOf(item);
        int target = index + direction;
        if (index < 0 || target < 0 || target >= _dockActionItems.Count)
            return;

        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        List<string> order = SessionDock.GetDockActionOrder(layout).ToList();
        int sourceIndex = order.IndexOf(item.Key);
        int targetIndex = order.IndexOf(_dockActionItems[target].Key);
        (order[sourceIndex], order[targetIndex]) = (order[targetIndex], order[sourceIndex]);
        layout.DockActionOrder = order;
        SaveDockActionChanges();
    }

    private void DockActionIcon_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DockActionEditorItem item } element)
            return;

        string title = Strings.Ui_OverlayStudio_DockActionIconPickerTitle;
        if (SessionDock.ActiveInstance is { } dock)
        {
            dock.ShowTool(
                "dock-icon-picker-" + item.Key,
                title,
                () =>
                {
                    SidebarIconPickerDialog picker = new SidebarIconPickerDialog(item.Icon, title, hosted: true);
                    picker.ChoiceCommitted += (_, _) => ApplyDockActionIconChoice(item, picker, picker.HostWindow);
                    return picker;
                }
            );
            return;
        }

        Window? owner = Window.GetWindow(element);
        if (owner == this || owner is { IsVisible: false })
            owner = null;

        using SidebarIconPickerDialog dialog = new SidebarIconPickerDialog(item.Icon, title);
        if (owner != null)
            dialog.Owner = owner;
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        if (dialog.ShowDialog() != true)
            return;

        ApplyDockActionIconChoice(item, dialog, owner);
    }

    private void ApplyDockActionIconChoice(DockActionEditorItem item, SidebarIconPickerDialog dialog, Window? owner)
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.DockActionIcons ??= [];
        layout.DockActionIconImages ??= [];
        switch (dialog.Choice)
        {
            case SidebarIconPickerDialog.PickerChoice.Symbol:
                layout.DockActionIcons[item.Key] = dialog.SelectedIcon.ToString();
                if (layout.DockActionIconImages.Remove(item.Key))
                    DeleteDockActionImages(item.Key);
                break;
            case SidebarIconPickerDialog.PickerChoice.Image:
                if (!ChooseDockActionImage(item.Key, owner))
                    return;
                break;
            case SidebarIconPickerDialog.PickerChoice.Default:
                layout.DockActionIcons.Remove(item.Key);
                if (layout.DockActionIconImages.Remove(item.Key))
                    DeleteDockActionImages(item.Key);
                break;
            default:
                return;
        }
        SaveDockActionChanges();
    }

    private bool ChooseDockActionImage(string key, Window? owner)
    {
        const string LOG_IDENT = "SessionOverlayLayoutEditor::ChooseDockActionImage";
        OpenFileDialog picker = new OpenFileDialog
        {
            Title = Strings.Menu_Appearance_Icon_Title,
            Filter = Strings.Menu_IconFiles + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.webp",
            CheckFileExists = true,
            Multiselect = false,
        };
        bool? result = owner != null ? picker.ShowDialog(owner) : picker.ShowDialog();
        if (result != true)
            return false;

        string extension = Path.GetExtension(picker.FileName).ToLowerInvariant();
        if (
            extension is not ".png"
                and not ".jpg"
                and not ".jpeg"
                and not ".bmp"
                and not ".gif"
                and not ".ico"
                and not ".webp"
            || SafeImaging.FromFile(picker.FileName, 48) == null
        )
        {
            ShowDockActionImageError();
            return false;
        }

        try
        {
            Directory.CreateDirectory(DockActionIconDirectory);
            string target = Path.Combine(DockActionIconDirectory, $"{key}.{Guid.NewGuid():N}{extension}");
            File.Copy(picker.FileName, target);

            OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
            (layout.DockActionIcons ??= []).Remove(key);
            (layout.DockActionIconImages ??= [])[key] = target;
            DeleteDockActionImages(key);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Could not save the dock icon image: " + ex.Message);
            ShowDockActionImageError();
            return false;
        }
    }

    private static void ShowDockActionImageError()
    {
        Frontend.ShowMessageBox(Strings.Dialog_IconLoadFailed, MessageBoxImage.Error);
    }

    private static string DockActionIconDirectory => Path.Combine(Paths.Data, "SessionDockIcons");

    private static void DeleteDockActionImages(string? key)
    {
        const string LOG_IDENT = "SessionOverlayLayoutEditor::DeleteDockActionImages";
        try
        {
            if (!Directory.Exists(DockActionIconDirectory))
                return;
            AppSettings settings = App.Settings.Prop;
            StringComparer comparer = Voidstrap.Utility.Platform.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            HashSet<string> referenced = new(comparer);
            if (settings.OverlayLayout?.DockActionIconImages is { } currentImages)
                referenced.UnionWith(currentImages.Values);
            foreach (SessionOverlayPreset preset in settings.SessionOverlayPresets ?? [])
            {
                if (preset?.Settings?.OverlayLayout?.DockActionIconImages is { } savedImages)
                    referenced.UnionWith(savedImages.Values);
            }

            string pattern = key == null ? "*" : key + ".*";
            foreach (string file in Directory.EnumerateFiles(DockActionIconDirectory, pattern))
            {
                if (!referenced.Contains(file))
                    File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Could not remove an old dock icon image: " + ex.Message);
        }
    }

    private void ResetDockActions_Click(object sender, RoutedEventArgs e)
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.ResetDockActions();
        DeleteDockActionImages(null);
        SaveDockActionChanges();
    }

    private void SaveDockActionChanges()
    {
        SaveEditorSettingsDeferred();
        LoadDockActionRows();
        SessionDock.ActiveInstance?.RefreshDockActionLayoutLive();
    }

    private void RefreshDockActionRowsIfLoaded()
    {
        if (_dockActionRowsLoaded)
            LoadDockActionRows();
    }

    private void SaveCrosshairPreset_Click(object sender, RoutedEventArgs e)
    {
        SessionDock.ActiveInstance?.ShowTool(
            SessionOverlayPresetSaveWindow.CrosshairToolKey,
            Strings.Common_Save,
            () => new SessionOverlayPresetSaveWindow(CrosshairPresetPickerViewModel.Instance.TrySavePreset, SessionOverlayPresetSaveWindow.CrosshairToolKey)
        );
    }

    private void RemoveCrosshairPreset_Click(object sender, RoutedEventArgs e)
    {
        CrosshairPresetPickerViewModel.Instance.RemoveSelectedPreset();
    }

    private void CrosshairControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        _applyingCrosshair = true;
        try
        {
            CrosshairPresetStore.Instance.SetEnabled(CrosshairEnableToggle.IsChecked == true);
        }
        finally
        {
            _applyingCrosshair = false;
        }
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void CrosshairShape_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        App.Settings.Prop.CrosshairShapeIndex =
            CrosshairShapeDot.IsChecked == true ? 1
            : CrosshairShapeCircle.IsChecked == true ? 2
            : 0;
        NotifyCrosshairEdited();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void PickCrosshairFillColor_Click(object sender, RoutedEventArgs e)
    {
        Color initial = Colors.Lime;
        try
        {
            initial = (Color)ColorConverter.ConvertFromString(App.Settings.Prop.CrosshairColorHex);
        }
        catch { }
        var dlg = new Voidstrap.UI.Elements.Controls.RinColorPickerDialog(initial, title: Strings.Ui_Mods_Colors);
        Window? owner = sender is DependencyObject dep ? Window.GetWindow(dep) : null;
        if (owner is { IsVisible: true } && new System.Windows.Interop.WindowInteropHelper(owner).Handle != IntPtr.Zero)
        {
            try
            {
                dlg.Owner = owner;
            }
            catch
            {
                dlg.Topmost = true;
            }
        }
        else
        {
            dlg.Topmost = true;
        }
        if (dlg.ShowOwnedDialog() == true)
        {
            string hex = $"#{dlg.SelectedColor.R:X2}{dlg.SelectedColor.G:X2}{dlg.SelectedColor.B:X2}";
            ApplyCrosshairColor(hex, true);
        }
    }

    private void PickCrosshairOutlineColor_Click(object sender, RoutedEventArgs e)
    {
        Color initial = Colors.Black;
        try
        {
            initial = (Color)ColorConverter.ConvertFromString(App.Settings.Prop.CrosshairOutlineColorHex);
        }
        catch { }
        var dlg = new Voidstrap.UI.Elements.Controls.RinColorPickerDialog(initial, title: Strings.Ui_Mods_Colors);
        Window? owner = sender is DependencyObject dep ? Window.GetWindow(dep) : null;
        if (owner is { IsVisible: true } && new System.Windows.Interop.WindowInteropHelper(owner).Handle != IntPtr.Zero)
        {
            try
            {
                dlg.Owner = owner;
            }
            catch
            {
                dlg.Topmost = true;
            }
        }
        else
        {
            dlg.Topmost = true;
        }
        if (dlg.ShowOwnedDialog() == true)
        {
            string hex = $"#{dlg.SelectedColor.R:X2}{dlg.SelectedColor.G:X2}{dlg.SelectedColor.B:X2}";
            ApplyCrosshairColor(hex, false);
        }
    }

    private void CrosshairColorHexBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        ApplyCrosshairColor(CrosshairColorHexBox.Text, true);
    }

    private void CrosshairColorHexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyCrosshairColor(CrosshairColorHexBox.Text, true);
            e.Handled = true;
        }
    }

    private void CrosshairOutlineColorHexBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        ApplyCrosshairColor(CrosshairOutlineColorHexBox.Text, false);
    }

    private void CrosshairOutlineColorHexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyCrosshairColor(CrosshairOutlineColorHexBox.Text, false);
            e.Handled = true;
        }
    }

    private void ApplyCrosshairColor(string hex, bool isFill)
    {
        string norm = NormalizeHex(hex, isFill ? "#00FF00" : "#000000");
        if (isFill)
        {
            App.Settings.Prop.CrosshairColorHex = norm;
            CrosshairColorHexBox.Text = norm;
            UpdateCrosshairSwatch(CrosshairColorSwatch, norm);
        }
        else
        {
            App.Settings.Prop.CrosshairOutlineColorHex = norm;
            CrosshairOutlineColorHexBox.Text = norm;
            UpdateCrosshairSwatch(CrosshairOutlineSwatch, norm);
        }
        NotifyCrosshairEdited();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private static string NormalizeHex(string? raw, string fallback)
    {
        return CrosshairPresetData.NormalizeColorHex(raw, fallback);
    }

    private static void UpdateCrosshairSwatch(Border swatch, string hex)
    {
        try
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            swatch.Background = new SolidColorBrush(c);
        }
        catch { }
    }

    private void CrosshairSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _loading)
            return;
        AppSettings prop = App.Settings.Prop;
        OverlayLayoutSettings layout = prop.OverlayLayout ??= new OverlayLayoutSettings();
        prop.CrosshairSize = (int)Math.Round(CrosshairSizeSlider.Value);
        prop.CrosshairLineThickness = (int)Math.Round(CrosshairThicknessSlider.Value);
        prop.CrosshairOutlineThickness = (int)Math.Round(CrosshairOutlineSlider.Value);
        prop.CrosshairGap = (int)Math.Round(CrosshairGapSlider.Value);
        prop.CrosshairOpacity = Math.Round(CrosshairOpacitySlider.Value) / 100.0;
        layout.CrosshairOffsetX = (int)Math.Round(CrosshairOffsetXSlider.Value);
        layout.CrosshairOffsetY = (int)Math.Round(CrosshairOffsetYSlider.Value);
        UpdateValueLabels();
        NotifyCrosshairEdited();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void RecenterCrosshair_Click(object sender, RoutedEventArgs e)
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.ResetCrosshairOffset();
        NotifyCrosshairEdited();
        SaveEditorSettingsDeferred();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void RefreshKeystrokeStylePicker()
    {
        IReadOnlyList<string> names = KeystrokeThemeManager.GetAllThemeNames();
        if (!_keystrokeStyleNames.SequenceEqual(names))
        {
            _keystrokeStyleNames = names;
            _refreshingKeystrokeStyle = true;
            try
            {
                KeystrokesStylePicker.ItemsSource = names;
            }
            finally
            {
                _refreshingKeystrokeStyle = false;
            }
        }
        string selected =
            names.FirstOrDefault(name => name.Equals(App.Settings.Prop.KeystrokesThemeName, StringComparison.OrdinalIgnoreCase))
            ?? KeystrokeThemeManager.DefaultThemeName;
        if (string.Equals(KeystrokesStylePicker.SelectedItem as string, selected, StringComparison.Ordinal))
            return;
        _refreshingKeystrokeStyle = true;
        try
        {
            KeystrokesStylePicker.SelectedItem = selected;
        }
        finally
        {
            _refreshingKeystrokeStyle = false;
        }
    }

    private void KeystrokesStyle_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading || _refreshingKeystrokeStyle || _applyingKeystrokeStyle)
            return;
        if (KeystrokesStylePicker.SelectedItem is not string style || style.Length == 0)
            return;
        if (style.Equals(App.Settings.Prop.KeystrokesThemeName, StringComparison.OrdinalIgnoreCase))
            return;
        _applyingKeystrokeStyle = true;
        try
        {
            KeystrokeThemeManager.ActivateTheme(style);
        }
        finally
        {
            _applyingKeystrokeStyle = false;
        }
        KeystrokeOverlayWindow.Reconcile();
        SaveEditorSettingsDeferred();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void OnKeystrokeThemeChanged()
    {
        if (_closed)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnKeystrokeThemeChanged));
            return;
        }
        if (_loading || _applyingKeystrokeStyle)
            return;
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void EditKeystrokesStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_closed)
            return;
        string selected =
            KeystrokeThemeManager.GetAllThemeNames().FirstOrDefault(name => name.Equals(App.Settings.Prop.KeystrokesThemeName, StringComparison.OrdinalIgnoreCase))
            ?? KeystrokeThemeManager.DefaultThemeName;
        KeystrokeThemeEditorWindow editor = new(selected);
        Window? owner = Window.GetWindow(StageCanvas) ?? Window.GetWindow(this);
        if (owner is { IsVisible: true } && new System.Windows.Interop.WindowInteropHelper(owner).Handle != IntPtr.Zero)
        {
            try
            {
                editor.Owner = owner;
            }
            catch
            {
                editor.Topmost = true;
            }
        }
        else
        {
            editor.Topmost = true;
        }
        editor.ShowOwnedDialog();
        if (_closed)
            return;
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void KeystrokesControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        AppSettings prop = App.Settings.Prop;
        prop.KeystrokesOverlayEnabled = KeystrokesEnableToggle.IsChecked == true;
        KeystrokeOverlayWindow.Reconcile();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void KeystrokesSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _loading)
            return;
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.KeystrokesScale = Math.Round(KeystrokesScaleSlider.Value) / 100.0;
        layout.KeystrokesOpacity = Math.Round(KeystrokesOpacitySlider.Value) / 100.0;
        layout.KeystrokesEdgeSpacing = Math.Round(KeystrokesEdgeSlider.Value);
        if (ReferenceEquals(sender, KeystrokesHorizontalSlider))
            layout.KeystrokesHorizontal = Math.Round(KeystrokesHorizontalSlider.Value);
        if (ReferenceEquals(sender, KeystrokesVerticalSlider))
            layout.KeystrokesVertical = Math.Round(KeystrokesVerticalSlider.Value);
        UpdateValueLabels();
        KeystrokeOverlayWindow.Reconcile();
        SaveEditorSettingsDeferred();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _refreshingPresetPicker || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string preset } })
            return;

        if (preset == "unsaved")
            RefreshPresetPickerState();
        else if (preset.StartsWith("saved:", StringComparison.Ordinal))
            ApplySavedPreset(preset["saved:".Length..]);
        else
            ApplyPreset(preset);
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        SessionDock.ActiveInstance?.ShowTool(
            SessionOverlayPresetSaveWindow.ToolKey,
            Strings.Common_Save,
            () => new SessionOverlayPresetSaveWindow(SaveCurrentPreset)
        );
    }

    private void RemovePreset_Click(object sender, RoutedEventArgs e)
    {
        if (PresetPicker.SelectedItem is not ComboBoxItem { Tag: string tag } || tag is "default" or "unsaved")
            return;

        AppSettings prop = App.Settings.Prop;
        prop.SessionOverlayPresets ??= [];
        prop.RemovedSessionOverlayPresetIds ??= [];
        if (tag.StartsWith("saved:", StringComparison.Ordinal))
        {
            string id = tag["saved:".Length..];
            SessionOverlayPreset? preset = prop.SessionOverlayPresets.FirstOrDefault(item => item.Id == id);
            if (preset == null)
                return;
            prop.SessionOverlayPresets.Remove(preset);
        }
        else if (BuiltInPresetDefinitions.Any(preset => preset.Id == tag) && !prop.RemovedSessionOverlayPresetIds.Contains(tag, StringComparer.Ordinal))
        {
            prop.RemovedSessionOverlayPresetIds.Add(tag);
        }
        else
        {
            return;
        }

        ApplyPreset("default");
    }

    private bool SaveCurrentPreset(string name)
    {
        AppSettings prop = App.Settings.Prop;
        prop.SessionOverlayPresets ??= [];
        SessionOverlayPreset? existing = prop.SessionOverlayPresets.FirstOrDefault(preset =>
            string.Equals(preset.Name, name, StringComparison.CurrentCultureIgnoreCase)
        );
        if (existing != null && !string.Equals(prop.SessionOverlayPresetId, "saved:" + existing.Id, StringComparison.Ordinal))
            return false;

        SessionOverlayPresetData snapshot = SessionOverlayPresetData.Capture(prop);
        if (existing == null)
        {
            existing = new SessionOverlayPreset { Name = name };
            prop.SessionOverlayPresets.Add(existing);
        }
        existing.Name = name;
        existing.Settings = snapshot.Copy();
        prop.SessionOverlayPresetId = "saved:" + existing.Id;
        prop.SessionOverlayPresetSnapshot = snapshot.Copy();
        SaveEditorSettingsDeferred();
        RefreshPresetPickerState();
        return true;
    }

    private void ApplySavedPreset(string id)
    {
        AppSettings prop = App.Settings.Prop;
        prop.SessionOverlayPresets ??= [];
        SessionOverlayPreset? preset = prop.SessionOverlayPresets.FirstOrDefault(item => item.Id == id);
        if (preset == null)
        {
            RefreshPresetPickerState();
            return;
        }

        preset.Settings ??= new SessionOverlayPresetData();
        preset.Settings.ApplyTo(prop);
        NotifyCrosshairEdited();
        RefreshDockActionRowsIfLoaded();
        prop.SessionOverlayPresetId = "saved:" + preset.Id;
        prop.SessionOverlayPresetSnapshot = SessionOverlayPresetData.Capture(prop);
        RefreshAllLiveOverlays();
        SaveEditorSettingsDeferred();
        RefreshPresetPickerState();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void RefreshPresetPickerState()
    {
        if (!_ready || _closed)
            return;

        AppSettings prop = App.Settings.Prop;
        prop.SessionOverlayPresets ??= [];
        prop.RemovedSessionOverlayPresetIds ??= [];
        _refreshingPresetPicker = true;
        try
        {
            while (PresetPicker.Items.Count > 0)
                PresetPicker.Items.RemoveAt(PresetPicker.Items.Count - 1);

            foreach ((string id, Func<string> label) in BuiltInPresetDefinitions)
            {
                bool removed = id != "default" && prop.RemovedSessionOverlayPresetIds.Contains(id, StringComparer.Ordinal);
                if (!removed)
                    PresetPicker.Items.Add(new ComboBoxItem { Content = label(), Tag = id });
            }

            foreach (SessionOverlayPreset preset in prop.SessionOverlayPresets.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(preset.Id) || string.IsNullOrWhiteSpace(preset.Name))
                    continue;
                PresetPicker.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = "saved:" + preset.Id });
            }

            SessionOverlayPresetData current = SessionOverlayPresetData.Capture(prop);
            ComboBoxItem? selected = null;
            string? activeId = prop.SessionOverlayPresetId;

            if (prop.SessionOverlayPresetSnapshot?.Matches(current) == true)
                selected = FindPresetItem(activeId);

            if (selected == null)
            {
                SessionOverlayPreset? matchingSaved = prop.SessionOverlayPresets.FirstOrDefault(item => item.Settings?.Matches(current) == true);
                if (matchingSaved != null)
                    selected = FindPresetItem("saved:" + matchingSaved.Id);
            }

            if (selected == null)
            {
                selected = new ComboBoxItem { Content = Strings.Ui_OverlayStudio_UnsavedPreset, Tag = "unsaved" };
                PresetPicker.Items.Add(selected);
            }
            PresetPicker.SelectedItem = selected;
            RemovePresetButton.IsEnabled = selected.Tag is string selectedTag && selectedTag is not "default" and not "unsaved";
        }
        finally
        {
            _refreshingPresetPicker = false;
        }
    }

    private ComboBoxItem? FindPresetItem(string? id)
    {
        foreach (object item in PresetPicker.Items)
        {
            if (item is ComboBoxItem comboItem && string.Equals(comboItem.Tag as string, id, StringComparison.Ordinal))
                return comboItem;
        }
        return null;
    }

    private void SaveEditorSettingsDeferred()
    {
        App.Settings.SaveDeferred();
        if (_closed)
            return;
        _presetPickerTimer.Stop();
        _presetPickerTimer.Start();
    }

    private void OnPresetPickerTick(object? sender, EventArgs e)
    {
        _presetPickerTimer.Stop();
        if (PresetPicker.IsDropDownOpen)
            _presetPickerTimer.Start();
        else
            RefreshPresetPickerState();
    }

    private void ApplyPreset(string preset)
    {
        AppSettings prop = App.Settings.Prop;
        OverlayLayoutSettings layout = prop.OverlayLayout ??= new OverlayLayoutSettings();
        NotificationAppearance notif = NotificationStyle.Current;
        notif.PositionMigrated = true;

        switch (preset)
        {
            case "tophud":
                prop.ShowServerDetailsUI = true;
                prop.CurrentTimeDisplay = true;
                layout.ReadoutHorizontal = 0;
                layout.ReadoutVertical = 0;
                layout.ReadoutEdgeSpacing = 12;
                layout.ReadoutScale = 0.90;
                layout.ReadoutOpacity = 0.90;
                layout.ReadoutHorizontalLayout = true;
                notif.Layout = NotificationLayout.Corner;
                notif.Horizontal = 100;
                notif.Vertical = 0;
                layout.DockTopEdge = false;
                layout.DockSide = OverlayDockSide.None;
                layout.DockHorizontal = 50;
                layout.DockScale = 0.95;
                break;

            case "competitive":
                prop.ShowServerDetailsUI = true;
                prop.CurrentTimeDisplay = true;
                layout.ReadoutHorizontal = 0;
                layout.ReadoutVertical = 100;
                layout.ReadoutEdgeSpacing = 10;
                layout.ReadoutScale = 0.85;
                layout.ReadoutOpacity = 0.80;
                layout.ReadoutHorizontalLayout = true;
                notif.Layout = NotificationLayout.Corner;
                notif.Horizontal = 0;
                notif.Vertical = 0;
                notif.Size = 85;
                layout.DockTopEdge = true;
                layout.DockSide = OverlayDockSide.None;
                layout.DockHorizontal = 50;
                layout.DockScale = 0.90;
                layout.DockBackdropOpacity = 0.20;
                prop.Crosshair = true;
                layout.ResetCrosshairOffset();
                break;

            case "streamer":
                prop.ShowServerDetailsUI = false;
                prop.CurrentTimeDisplay = true;
                layout.ReadoutHorizontal = 50;
                layout.ReadoutVertical = 0;
                layout.ReadoutEdgeSpacing = 8;
                layout.ReadoutScale = 0.85;
                layout.ReadoutOpacity = 0.85;
                layout.ReadoutHorizontalLayout = true;
                notif.Layout = NotificationLayout.Corner;
                notif.Horizontal = 0;
                notif.Vertical = 100;
                layout.DockTopEdge = false;
                layout.DockSide = OverlayDockSide.None;
                layout.DockHorizontal = 100;
                layout.DockScale = 0.95;
                break;

            case "topdock":
                layout.DockTopEdge = true;
                layout.DockSide = OverlayDockSide.None;
                layout.DockHorizontal = 50;
                layout.DockEdgeSpacing = 10;
                layout.DockScale = 1.0;
                layout.ReadoutHorizontal = 100;
                layout.ReadoutVertical = 100;
                layout.ReadoutEdgeSpacing = 12;
                notif.Layout = NotificationLayout.Corner;
                notif.Horizontal = 0;
                notif.Vertical = 100;
                break;

            default:
                layout.ResetAll();
                notif.Layout = NotificationLayout.Corner;
                notif.Horizontal = 100;
                notif.Vertical = 100;
                notif.EdgeSpacing = NotificationAppearance.FloatingGap;
                notif.Size = 100;
                notif.TextSize = 100;
                break;
        }

        App.Settings.Prop.NotificationAppearance = notif.Copy();
        layout.DockHiddenActions = [];
        NotifyCrosshairEdited();
        RefreshDockActionRowsIfLoaded();

        prop.SessionOverlayPresetId = preset;
        prop.SessionOverlayPresetSnapshot = SessionOverlayPresetData.Capture(prop);

        RefreshAllLiveOverlays();
        SaveEditorSettingsDeferred();
        RefreshPresetPickerState();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void ResetLayer_Click(object sender, RoutedEventArgs e)
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        if (_selectedLayer == OverlayStudioLayer.Readout)
        {
            layout.ResetReadout();
            OverlayWindow.Reconcile();
        }
        else if (_selectedLayer == OverlayStudioLayer.Notifications)
        {
            NotificationAppearance fresh = new();
            App.Settings.Prop.NotificationAppearance = fresh;
        }
        else if (_selectedLayer == OverlayStudioLayer.Dock)
        {
            layout.ResetDock();
            DeleteDockActionImages(null);
            RefreshDockActionRowsIfLoaded();
            SessionDock.ActiveInstance?.RefreshLayoutLive();
            SessionDock.ActiveInstance?.RefreshDockActionLayoutLive();
        }
        else if (_selectedLayer == OverlayStudioLayer.Crosshair)
        {
            layout.ResetCrosshairOffset();
            NotifyCrosshairEdited();
        }
        else if (_selectedLayer == OverlayStudioLayer.Keystrokes)
        {
            layout.ResetKeystrokes();
            KeystrokeOverlayWindow.Reconcile();
        }
        else if (_selectedLayer == OverlayStudioLayer.Music)
        {
            ResetMusicPosition(App.Settings.Prop.MusicIsland);
            Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.Reconcile();
        }
        else if (_selectedLayer == OverlayStudioLayer.Panels)
        {
            SessionDock.ActiveInstance?.ResetAllPanelLayoutsLive();
            RebuildPanelsList();
        }

        SaveEditorSettingsDeferred();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e) => ResetAllCore();

    private void ResetAllCore()
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ??= new OverlayLayoutSettings();
        layout.ResetAll();
        NotifyCrosshairEdited();
        DeleteDockActionImages(null);
        RefreshDockActionRowsIfLoaded();
        App.Settings.Prop.NotificationAppearance = new NotificationAppearance();
        ResetMusicPosition(App.Settings.Prop.MusicIsland);
        RefreshAllLiveOverlays();
        SaveEditorSettingsDeferred();
        LoadAllControls();
        LayoutStagePreview();
        _screenDragWindow?.RefreshFromEditor(_selectedLayer);
    }

    private static void RefreshAllLiveOverlays()
    {
        OverlayWindow.Reconcile();
        NotificationWindow.RefreshPresenting();
        Voidstrap.UI.Elements.Crosshair.CrosshairWindow.Reconcile();
        KeystrokeOverlayWindow.Reconcile();
        SessionDock.ActiveInstance?.RefreshLayoutLive();
        SessionDock.ActiveInstance?.RefreshDockActionLayoutLive();
        Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.Reconcile();
    }

    private static void RefreshLiveOverlay(OverlayStudioLayer layer)
    {
        switch (layer)
        {
            case OverlayStudioLayer.Readout:
                OverlayWindow.Reconcile();
                break;
            case OverlayStudioLayer.Notifications:
                NotificationWindow.RefreshPresenting();
                break;
            case OverlayStudioLayer.Dock:
                SessionDock.ActiveInstance?.RefreshLayoutLive();
                break;
            case OverlayStudioLayer.Crosshair:
                Voidstrap.UI.Elements.Crosshair.CrosshairWindow.Reconcile();
                break;
            case OverlayStudioLayer.Keystrokes:
                KeystrokeOverlayWindow.Reconcile();
                break;
            case OverlayStudioLayer.Music:
                Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.Reconcile();
                break;
        }
    }

    private void ResetAllPanels_Click(object sender, RoutedEventArgs e)
    {
        SessionDock.ActiveInstance?.ResetAllPanelLayoutsLive();
        RebuildPanelsList();
    }

    private void RebuildPanelsList()
    {
        if (PanelRowsHost == null)
            return;
        PanelRowsHost.Children.Clear();
        Dictionary<string, SessionPanelLayout>? saved = App.State.Prop.SessionPanels;

        for (int i = 0; i < ManagedPanels.Length; i++)
        {
            (string key, Func<string> labelFn, string glyph) = ManagedPanels[i];
            bool last = i == ManagedPanels.Length - 1;
            SessionPanelLayout? entry = saved != null && saved.TryGetValue(key, out SessionPanelLayout? found) ? found : null;
            int pctX = (int)Math.Round(Math.Clamp(entry?.X ?? 0.15, 0, 1) * 100);
            int pctY = (int)Math.Round(Math.Clamp(entry?.Y ?? 0.12, 0, 1) * 100);
            bool pinned = entry?.Pinned == true;

            Border row = new() { Style = (Style)FindResource(last ? "LastRow" : "Row") };

            Grid grid = new();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel left = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(
                new TextBlock
                {
                    Text = glyph,
                    Style = (Style)FindResource("Glyph"),
                    Margin = new Thickness(0, 0, 10, 0),
                    Foreground = (Brush)FindResource("TextFillColorSecondaryBrush"),
                }
            );

            StackPanel titles = new() { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = labelFn(), Style = (Style)FindResource("Label") });
            titles.Children.Add(
                new TextBlock
                {
                    Text = string.Create(CultureInfo.InvariantCulture, $"X: {pctX}% · Y: {pctY}%"),
                    Style = (Style)FindResource("Hint"),
                }
            );
            left.Children.Add(titles);
            grid.Children.Add(left);

            StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(actions, 1);

            Wpf.Ui.Controls.Button pinBtn = new()
            {
                Content = pinned ? Strings.Ui_OverlayStudio_PinPanel : Strings.Ui_OverlayStudio_UnpinnedPanel,
                Appearance = Wpf.Ui.Common.ControlAppearance.Secondary,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 0),
                Focusable = false,
            };
            string capturedKey = key;
            bool nextPinned = !pinned;
            pinBtn.Click += (_, _) =>
            {
                SessionDock.ActiveInstance?.SetPanelPinnedLive(capturedKey, nextPinned);
                RebuildPanelsList();
            };
            actions.Children.Add(pinBtn);

            Wpf.Ui.Controls.Button centerBtn = new()
            {
                Content = Strings.Ui_OverlayStudio_CenterPanel,
                Appearance = Wpf.Ui.Common.ControlAppearance.Secondary,
                Padding = new Thickness(10, 5, 10, 5),
                Focusable = false,
            };
            centerBtn.Click += (_, _) =>
            {
                SessionDock.ActiveInstance?.CenterPanelLive(capturedKey);
                RebuildPanelsList();
            };
            actions.Children.Add(centerBtn);

            grid.Children.Add(actions);
            row.Child = grid;
            PanelRowsHost.Children.Add(row);
        }
    }
}
