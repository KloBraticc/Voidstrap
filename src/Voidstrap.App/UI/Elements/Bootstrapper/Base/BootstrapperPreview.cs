namespace Voidstrap.UI.Elements.Bootstrapper.Base;

internal static class BootstrapperPreview
{
    public static bool IsActive { get; private set; }

    public static bool HidesSettings => App.Settings.Prop.BackgroundWindow && !IsActive;

    public static void Show(Func<IBootstrapperDialog> create)
    {
        if (IsActive)
            return;
        IsActive = true;
        try
        {
            create().ShowBootstrapper();
        }
        finally
        {
            IsActive = false;
        }
    }
}
