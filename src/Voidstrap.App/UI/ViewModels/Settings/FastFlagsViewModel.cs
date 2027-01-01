using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Enums.FlagPresets;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Settings;

public class FastFlagsViewModel : NotifyPropertyChangedViewModel
{
    private Dictionary<string, object>? _preResetFlags;

    public const string Enabled = "True";

    public const string Disabled = "False";

    private static readonly string[] LODLevels = new string[4] { "L0", "L12", "L23", "L34" };

    private const int MinMeshQuality = 1;

    private const int MaxMeshQuality = 3;

    private const int MinFRMQuality = 1;

    private const int MaxFRMQuality = 21;

    private IEnumerable? profileModes;

    private string selectedProfileMods = string.Empty;

    public ICommand OpenFastFlagEditorCommand => new RelayCommand(OpenFastFlagEditor);

    public bool FRMQualityOverrideEnabled
    {
        get { return App.FastFlags.GetPreset("Rendering.FRMQualityOverride") != null; }
        set
        {
            if (value == FRMQualityOverrideEnabled)
            {
                return;
            }
            if (value)
            {
                App.FastFlags.SetPreset("Rendering.FRMQualityOverride", MaxFRMQuality);
            }
            else
            {
                App.FastFlags.SetPreset("Rendering.FRMQualityOverride", null);
            }
            OnPropertyChanged(nameof(FRMQualityOverride));
            OnPropertyChanged(nameof(FRMQualityOverrideEnabled));
        }
    }

    public int FRMQualityOverride
    {
        get
        {
            if (!int.TryParse(App.FastFlags.GetPreset("Rendering.FRMQualityOverride"), out var result))
            {
                return MaxFRMQuality;
            }
            return Math.Clamp(result, MinFRMQuality, MaxFRMQuality);
        }
        set
        {
            if (!FRMQualityOverrideEnabled)
            {
                OnPropertyChanged(nameof(FRMQualityOverride));
                return;
            }
            App.FastFlags.SetPreset("Rendering.FRMQualityOverride", Math.Clamp(value, MinFRMQuality, MaxFRMQuality));
            OnPropertyChanged(nameof(FRMQualityOverride));
        }
    }

    public bool ShadersEnabled
    {
        get { return App.FastFlags.GetPreset("Rendering.Shaders2") == "21"; }
        set { App.FastFlags.SetPreset("Rendering.Shaders2", value ? "21" : "0"); }
    }

    public bool UseFastFlagManager
    {
        get { return App.Settings.Prop.UseFastFlagManager; }
        set { App.Settings.Prop.UseFastFlagManager = value; }
    }

    public IEnumerable<Voidstrap.Enums.ModApplyTarget> FastFlagApplyTargets { get; } = Enum.GetValues<Voidstrap.Enums.ModApplyTarget>();

    public Voidstrap.Enums.ModApplyTarget FastFlagApplyTarget
    {
        get => App.Settings.Prop.FastFlagApplyTarget;
        set
        {
            if (App.Settings.Prop.FastFlagApplyTarget == value)
                return;
            App.Settings.Prop.FastFlagApplyTarget = value;
            OnPropertyChanged(nameof(FastFlagApplyTarget));
        }
    }

    public bool LowPolyMeshes
    {
        get { return App.FastFlags.GetPreset("Rendering.LowPolyMeshes1") == "0"; }
        set
        {
            App.FastFlags.SetPreset("Rendering.LowPolyMeshes1", value ? "0" : null);
            App.FastFlags.SetPreset("Rendering.LowPolyMeshes2", value ? "0" : null);
            App.FastFlags.SetPreset("Rendering.LowPolyMeshes3", value ? "0" : null);
            App.FastFlags.SetPreset("Rendering.LowPolyMeshes4", value ? "0" : null);
        }
    }

    public int MeshQuality
    {
        get
        {
            if (!int.TryParse(App.FastFlags.GetPreset("Geometry.MeshLOD.L0"), out var result))
            {
                return MaxMeshQuality;
            }
            return Math.Clamp(result, MinMeshQuality, MaxMeshQuality);
        }
        set
        {
            int num = Math.Clamp(value, MinMeshQuality, MaxMeshQuality);
            if (!MeshQualityEnabled)
            {
                OnPropertyChanged(nameof(MeshQuality));
                return;
            }
            for (int i = 0; i < LODLevels.Length; i++)
            {
                int num2 = Math.Clamp(num - i, 0, 3);
                string text = LODLevels[i];
                App.FastFlags.SetPreset("Geometry.MeshLOD." + text, num2);
            }
            OnPropertyChanged(nameof(MeshQuality));
            OnPropertyChanged(nameof(MeshQualityEnabled));
        }
    }

    public bool MeshQualityEnabled
    {
        get { return App.FastFlags.GetPreset("Geometry.MeshLOD.L0") != null; }
        set
        {
            if (value == MeshQualityEnabled)
            {
                return;
            }
            if (value && Frontend.ShowMessageBox(Strings.Ui_FastFlags_MeshDetail_Caution, MessageBoxImage.Warning, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                OnPropertyChanged(nameof(MeshQualityEnabled));
                return;
            }
            if (value)
            {
                for (int i = 0; i < LODLevels.Length; i++)
                {
                    int level = Math.Clamp(MaxMeshQuality - i, 0, 3);
                    App.FastFlags.SetPreset("Geometry.MeshLOD." + LODLevels[i], level);
                }
            }
            else
            {
                string[] lODLevels = LODLevels;
                foreach (string text in lODLevels)
                {
                    App.FastFlags.SetPreset("Geometry.MeshLOD." + text, null);
                }
            }
            OnPropertyChanged(nameof(MeshQualityEnabled));
            OnPropertyChanged(nameof(MeshQuality));
        }
    }

    public IReadOnlyDictionary<MSAAMode, string?> MSAALevels => FastFlagManager.MSAAModes;

    public MSAAMode SelectedMSAALevel
    {
        get
        {
            return MSAALevels
                .FirstOrDefault<KeyValuePair<MSAAMode, string?>>(
                    (KeyValuePair<MSAAMode, string?> x) => x.Value == App.FastFlags.GetPreset("Rendering.MSAA1")
                )
                .Key;
        }
        set
        {
            App.FastFlags.SetPreset("Rendering.MSAA1", MSAALevels[value]);
        }
    }

    public IReadOnlyDictionary<TextureQuality, string?> TextureQualities => FastFlagManager.TextureQualityLevels;

    public TextureQuality SelectedTextureQuality
    {
        get
        {
            return TextureQualities
                .FirstOrDefault<KeyValuePair<TextureQuality, string?>>(
                    (KeyValuePair<TextureQuality, string?> x) => x.Value == App.FastFlags.GetPreset("Rendering.TextureQuality.Level")
                )
                .Key;
        }
        set
        {
            if (value == TextureQuality.Default)
            {
                App.FastFlags.SetPreset("Rendering.TextureQuality.Level", null);
                App.FastFlags.SetPreset("Rendering.TextureQuality.OverrideEnabled", null);
                return;
            }
            App.FastFlags.SetPreset("Rendering.TextureQuality.OverrideEnabled", "True");
            App.FastFlags.SetPreset("Rendering.TextureQuality.Level", TextureQualities[value]);
        }
    }

    public IReadOnlyDictionary<RenderingMode, string> RenderingModes => FastFlagManager.RenderingModes;

    public RenderingMode SelectedRenderingMode
    {
        get { return App.FastFlags.GetPresetEnum(RenderingModes, "Rendering.Mode", "True"); }
        set
        {
            App.FastFlags.SetPresetEnum("Rendering.Mode", value.ToString(), "True");
        }
    }

    public bool FixDisplayScaling
    {
        get { return App.FastFlags.GetPreset("Rendering.DisableScaling") == "True"; }
        set { App.FastFlags.SetPreset("Rendering.DisableScaling", value ? "True" : null); }
    }

    public int MinGrassDistance
    {
        get
        {
            if (!int.TryParse(App.FastFlags.GetPreset("Rendering.Nograss1"), out var result))
            {
                return 100;
            }
            return result;
        }
        set
        {
            App.FastFlags.SetPreset("Rendering.Nograss1", value.ToString());
            OnPropertyChanged(nameof(MinGrassDistance));
        }
    }

    public int MaxGrassDistance
    {
        get
        {
            if (!int.TryParse(App.FastFlags.GetPreset("Rendering.Nograss2"), out var result))
            {
                return 290;
            }
            return result;
        }
        set
        {
            App.FastFlags.SetPreset("Rendering.Nograss2", value.ToString());
            OnPropertyChanged(nameof(MaxGrassDistance));
        }
    }

    public IReadOnlyDictionary<int, string?> GrassMovementOptions { get; } =
        new Dictionary<int, string?>
        {
            { 0, "No Movement" },
            { 1, "Minimal Movement" },
            { 2, "Medium Movement" },
            { 3, "High Movement" },
            { 4, "Ultra Movement" },
            { 5, "Default Movement" },
        };

    public int SelectedGrassMovementFactor
    {
        get
        {
            if (int.TryParse(App.FastFlags.GetPreset("Grass.Movement"), out var result) && GrassMovementOptions.ContainsKey(result))
            {
                return result;
            }
            return 5;
        }
        set
        {
            if (value == 5)
            {
                App.FastFlags.SetPreset("Grass.Movement", null);
            }
            else
            {
                App.FastFlags.SetPreset("Grass.Movement", value.ToString());
            }
            OnPropertyChanged(nameof(SelectedGrassMovementFactor));
        }
    }

    public IReadOnlyDictionary<QualityLevel, string?> QualityLevels => FastFlagManager.QualityLevels;

    public QualityLevel SelectedQualityLevel
    {
        get
        {
            return FastFlagManager
                .QualityLevels.FirstOrDefault<KeyValuePair<QualityLevel, string?>>(
                    (KeyValuePair<QualityLevel, string?> x) => x.Value == App.FastFlags.GetPreset("Rendering.FrmQuality")
                )
                .Key;
        }
        set
        {
            if (value == QualityLevel.Disabled)
            {
                App.FastFlags.SetPreset("Rendering.FrmQuality", null);
            }
            else
            {
                App.FastFlags.SetPreset("Rendering.FrmQuality", FastFlagManager.QualityLevels[value]);
            }
        }
    }

    public bool EnableGraySky
    {
        get { return App.FastFlags.GetPreset("Graphic.GraySky") == "True"; }
        set { App.FastFlags.SetPreset("Graphic.GraySky", value ? "True" : null); }
    }

    public bool ResetConfiguration
    {
        get { return _preResetFlags != null; }
        set
        {
            if (value)
            {
                _preResetFlags = new Dictionary<string, object>(App.FastFlags.Prop);
                App.FastFlags.Prop.Clear();
            }
            else
            {
                App.FastFlags.Prop = _preResetFlags ?? App.FastFlags.Prop;
                _preResetFlags = null;
            }
            this.RequestPageReloadEvent?.Invoke(this, EventArgs.Empty);
        }
    }

    public IReadOnlyDictionary<string, string?>? CpuThreads => GetCpuThreads();

    public IReadOnlyDictionary<string, string?>? CpuCoreMinThreadCount => GetCpuCoreMinThreadCount();

    public IEnumerable? ProfileModes
    {
        get { return profileModes; }
        set { SetProperty(ref profileModes, value, nameof(ProfileModes)); }
    }

    public string SelectedProfileMods
    {
        get { return selectedProfileMods; }
        set { SetProperty(ref selectedProfileMods, value, nameof(SelectedProfileMods)); }
    }

    public bool IsWindows => Voidstrap.Utility.Platform.IsWindows;

    public bool NvidiaTabSupported => Voidstrap.Utility.Platform.IsWindows || Voidstrap.Utility.Platform.IsLinux;

    public bool HasNvidiaGpu => Voidstrap.Utility.GpuInventory.HasNvidia;

    public string NvidiaTabUnavailableReason =>
        Voidstrap.Utility.GpuInventory.HasNvidia
            ? string.Empty
            : "These options need an NVIDIA graphics card. Detected: " + Voidstrap.Utility.GpuInventory.Summary + ".";

    public event EventHandler? RequestPageReloadEvent;

    public event EventHandler? OpenFlagEditorEvent;

    private void OpenFastFlagEditor()
    {
        this.OpenFlagEditorEvent?.Invoke(this, EventArgs.Empty);
    }

    public bool GetFlagAsBool(string flagKey, string falseValue = "False")
    {
        return App.FastFlags.GetPreset(flagKey) != falseValue;
    }

    public void SetFlagFromBool(string flagKey, bool value, string falseValue = "False")
    {
        App.FastFlags.SetPreset(flagKey, value ? null : falseValue);
    }

    public static IReadOnlyDictionary<string, string?> GetCpuThreads()
    {
        Dictionary<string, string?> dictionary = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["Automatic"] = null };
        try
        {
            int logicalProcessorCount = SystemInfo.GetLogicalProcessorCount();
            if (logicalProcessorCount > 0)
            {
                for (int i = 1; i <= logicalProcessorCount; i++)
                {
                    string text = i.ToString();
                    dictionary[text] = text;
                }
            }
            else
            {
                App.Logger.WriteWarning("FastFlagsViewModel::GetCpuThreads", "Logical processor count returned 0.");
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("FastFlagsViewModel::GetCpuThreads", "Failed to get CPU thread count: " + ex.Message);
        }
        return dictionary;
    }

    public static IReadOnlyDictionary<string, string?> GetCpuCoreMinThreadCount()
    {
        Dictionary<string, string?> dictionary = new Dictionary<string, string?>();
        dictionary.Add("Automatic", null);
        try
        {
            int logicalProcessorCount = SystemInfo.GetLogicalProcessorCount();
            for (int i = 1; i <= logicalProcessorCount; i++)
            {
                dictionary.Add(i.ToString(), i.ToString());
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("FastFlagsViewModel::GetCpuCoreMinThreadCount", "Failed to get CPU thread count: " + ex.Message);
        }
        return dictionary;
    }
}
