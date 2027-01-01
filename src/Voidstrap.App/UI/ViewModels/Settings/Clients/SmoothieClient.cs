namespace Voidstrap.UI.ViewModels.Settings.Clients;

public sealed class SmoothieClient : ManagedClient
{
    internal SmoothieClient(DownloadsViewModel owner)
        : base(owner, LaunchMode.Player, "pack://application:,,,/Resources/SmoothieIcon.png", App.ManagerSmoothiePosterUri) { }

    public override string Title => Strings.Ui_Smoothie_Title;

    public override string Subtitle => Strings.Ui_Smoothie_Description;

    public override string TagText => Strings.Ui_Smoothie_Unofficial;

    public override ClientState State => ClientState.ComingSoon;

    public override bool CanLaunch => false;

    public override bool CanManage => false;

    public override void Refresh() => NotifyAll();
}
