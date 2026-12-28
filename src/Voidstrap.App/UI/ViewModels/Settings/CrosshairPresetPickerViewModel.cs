using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models.Persistable;
using Voidstrap.Resources;
using Voidstrap.UI.Elements.Dialogs;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class CrosshairPresetOption : NotifyPropertyChangedViewModel
{
    private readonly Func<string> _label;

    public CrosshairPresetOption(string key, Func<string> label, bool canSelect)
    {
        Key = key;
        _label = label;
        CanSelect = canSelect;
    }

    public string Key { get; }

    public string Label => _label();

    public bool CanSelect { get; }

    public void Refresh() => OnPropertyChanged(nameof(Label));
}

public sealed class CrosshairPresetPickerViewModel : NotifyPropertyChangedViewModel
{
    private static readonly Regex ControlCharacters = new("[\\x00-\\x1F\\x7F]", RegexOptions.Compiled);

    private IReadOnlyList<CrosshairPresetOption> _presets = [];
    private string _selectedPresetKey = CrosshairPresetStore.CustomKey;
    private bool _refreshing;
    private bool _crosshairEnabled;

    public static CrosshairPresetPickerViewModel Instance { get; } = new();

    private CrosshairPresetPickerViewModel()
    {
        PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        CrosshairPresetStore.Instance.SettingsChanged += OnSettingsChanged;
        CrosshairPresetStore.Instance.PresetsChanged += OnPresetsChanged;
        CrosshairPresetStore.Instance.AdoptLegacyIniIfNeeded();
        RefreshAll();
    }

    public IReadOnlyList<CrosshairPresetOption> Presets
    {
        get => _presets;
        private set
        {
            _presets = value;
            OnPropertyChanged();
        }
    }

    public string SelectedPresetKey
    {
        get => _selectedPresetKey;
        set
        {
            if (_refreshing)
                return;
            if (string.IsNullOrEmpty(value) || value == CrosshairPresetStore.CustomKey)
            {
                RefreshSelection(true);
                return;
            }
            if (string.Equals(value, _selectedPresetKey, StringComparison.Ordinal))
                return;

            _refreshing = true;
            bool applied;
            try
            {
                applied = CrosshairPresetStore.Instance.ApplyKey(value);
            }
            finally
            {
                _refreshing = false;
            }
            if (!applied)
                RefreshSelection(true);
            else
                RefreshSelection();
        }
    }

    public bool CanRemoveSelectedPreset => _selectedPresetKey.StartsWith(CrosshairPresetStore.SavedPrefix, StringComparison.Ordinal);

    public bool IsCrosshairEnabled
    {
        get => _crosshairEnabled;
        set
        {
            if (App.Settings.Prop.Crosshair == value)
                return;
            CrosshairPresetStore.Instance.SetEnabled(value);
        }
    }

    public bool TrySavePreset(string name) => CrosshairPresetStore.Instance.SaveCurrentPreset(name);

    public void SavePresetFromDialog()
    {
        string initial = "";
        while (true)
        {
            TextInputDialog dialog = new(Strings.SettingsProfiles_Name, initial)
            {
                Title = Strings.Ui_Mods_Crosshair,
                MaxLength = 48,
            };
            dialog.ShowOwnedDialog();
            if (!dialog.Confirmed)
                return;
            string name = ControlCharacters.Replace(dialog.Value ?? "", "").Trim();
            if (name.Length > 0 && TrySavePreset(name))
                return;
            Frontend.ShowMessageBox(Strings.CustomTheme_Add_Errors_NameTaken, MessageBoxImage.Warning);
            initial = name;
        }
    }

    public void RemoveSelectedPreset()
    {
        if (!CanRemoveSelectedPreset)
            return;
        CrosshairPresetStore.Instance.RemoveSavedPreset(_selectedPresetKey[CrosshairPresetStore.SavedPrefix.Length..]);
    }

    private void RefreshAll()
    {
        _refreshing = true;
        try
        {
            Presets = BuildPresets();
            _crosshairEnabled = App.Settings.Prop.Crosshair;
            OnPropertyChanged(nameof(IsCrosshairEnabled));
        }
        finally
        {
            _refreshing = false;
        }
        RefreshSelection(true);
    }

    private IReadOnlyList<CrosshairPresetOption> BuildPresets()
    {
        List<CrosshairPresetOption> options = [];
        foreach (CrosshairPresetDefinition builtIn in CrosshairPresetStore.Instance.BuiltInPresets)
            options.Add(new CrosshairPresetOption(builtIn.Key, builtIn.Label, true));
        foreach (CrosshairPreset preset in CrosshairPresetStore.Instance.SavedPresets
            .Where(item => !string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.Name))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string name = preset.Name;
            options.Add(new CrosshairPresetOption(CrosshairPresetStore.SavedPrefix + preset.Id, () => name, true));
        }
        options.Add(new CrosshairPresetOption(CrosshairPresetStore.CustomKey, () => Strings.Common_Custom, false));
        return options;
    }

    private void RefreshSelection(bool forceNotify = false)
    {
        string selected = CrosshairPresetStore.Instance.GetSelectionKey();
        if (!forceNotify && string.Equals(selected, _selectedPresetKey, StringComparison.Ordinal))
            return;
        _selectedPresetKey = selected;
        OnPropertyChanged(nameof(SelectedPresetKey));
        OnPropertyChanged(nameof(CanRemoveSelectedPreset));
    }

    private void OnSettingsChanged()
    {
        if (!Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.BeginInvoke(new Action(OnSettingsChanged));
            return;
        }
        if (_refreshing)
            return;
        _crosshairEnabled = App.Settings.Prop.Crosshair;
        OnPropertyChanged(nameof(IsCrosshairEnabled));
        RefreshSelection();
    }

    private void OnPresetsChanged()
    {
        if (!Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.BeginInvoke(new Action(OnPresetsChanged));
            return;
        }
        RefreshAll();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.BeginInvoke(new Action(RefreshAll));
            return;
        }
        RefreshAll();
    }
}
