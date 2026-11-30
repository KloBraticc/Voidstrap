using System;
using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI;

internal static class LinuxAnimationParity
{
    private const int Tier2Value = 0x00020000;

    private static readonly (string Field, string Slot)[] Flags = new[]
    {
        ("_clientAreaAnimation", "ClientAreaAnimation"),
        ("_uiEffects", "UIEffects"),
        ("_menuAnimation", "MenuAnimation"),
        ("_menuFade", "MenuFade"),
        ("_comboBoxAnimation", "ComboBoxAnimation"),
        ("_toolTipAnimation", "ToolTipAnimation"),
        ("_tooltipFade", "ToolTipFade"),
        ("_selectionFade", "SelectionFade"),
        ("_hotTracking", "HotTracking"),
        ("_dropShadow", "DropShadow"),
        ("_listBoxSmoothScrolling", "ListBoxSmoothScrolling"),
        ("_minAnimation", "MinimizeAnimation"),
        ("_cursorShadow", "CursorShadow"),
        ("_stylusHotTracking", "StylusHotTracking")
    };

    private static bool _applied;

    public static void Apply()
    {
        const string LOG_IDENT = "LinuxAnimationParity::Apply";
        if (_applied || !Voidstrap.Utility.Platform.UsesPortableUi)
            return;

        _applied = true;

        try
        {
            Type type = typeof(SystemParameters);
            Type? slotType = type.GetNestedType("CacheSlot", BindingFlags.NonPublic | BindingFlags.Public);
            BitArray? cacheValid = type
                .GetField("_cacheValid", BindingFlags.NonPublic | BindingFlags.Static)?
                .GetValue(null) as BitArray;

            if (slotType == null || cacheValid == null)
            {
                App.Logger?.WriteLine(LOG_IDENT, "System animation parameters could not be located");
                return;
            }

            int applied = 0;
            lock (cacheValid)
            {
                foreach ((string field, string slot) in Flags)
                {
                    FieldInfo? backing = type.GetField(field, BindingFlags.NonPublic | BindingFlags.Static);
                    if (backing == null || backing.FieldType != typeof(bool))
                        continue;

                    if (!Enum.TryParse(slotType, slot, out object? parsed) || parsed == null)
                        continue;

                    int index = Convert.ToInt32(parsed);
                    if (index < 0 || index >= cacheValid.Length)
                        continue;

                    backing.SetValue(null, true);
                    cacheValid[index] = true;
                    applied++;
                }
            }

            int tier = ApplyRenderTier();
            bool drainDisabled = DisableCrossWindowReplayDrain();
            App.Logger?.WriteLine(LOG_IDENT, $"Enabled {applied} system animation parameters with render tier {tier}, cross window drain disabled {drainDisabled}");
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
        }
    }

    public static void RefreshRenderTier()
    {
        if (!Voidstrap.Utility.Platform.UsesPortableUi)
            return;

        ApplyRenderTier();
    }

    private static bool DisableCrossWindowReplayDrain()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("VOIDSTRAP_PRECISE_REPLAY"), "1", StringComparison.Ordinal))
            return false;

        Type? trackerType = Type.GetType("System.Windows.Media.ProGPU.Composition.Mil.WpfVisualInvalidationTracker, ProGPU.Wpf", false);
        FieldInfo? field = trackerType?.GetField("s_voidstrapPreciseReplay", BindingFlags.NonPublic | BindingFlags.Static);
        if (field is null || field.FieldType != typeof(int))
            return false;

        field.SetValue(null, 2);
        return true;
    }

    private static int ApplyRenderTier()
    {
        if (Voidstrap.Utility.RenderAcceleration.RendersInSoftware)
            return RenderCapability.Tier >> 16;

        Type? mediaContextType = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext");
        object? mediaContext = mediaContextType?
            .GetMethod("From", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(Dispatcher)], null)?
            .Invoke(null, [Dispatcher.CurrentDispatcher]);
        FieldInfo? tierField = mediaContextType?.GetField("_tier", BindingFlags.NonPublic | BindingFlags.Instance);
        if (mediaContext is not null && tierField is not null && tierField.GetValue(mediaContext) is int current && current == 0)
            tierField.SetValue(mediaContext, Tier2Value);

        return RenderCapability.Tier >> 16;
    }
}
