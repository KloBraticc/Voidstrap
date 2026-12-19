using System.Windows;
using Voidstrap.Extensions;
using Voidstrap.Models.Attributes;

namespace Voidstrap.UI.ViewModels.About;

public class AboutViewModel : NotifyPropertyChangedViewModel
{
    public BuildMetadataAttribute BuildMetadata => App.BuildMetadata;

    public string BuildTimestamp => BuildMetadata.Timestamp.ToFriendlyString();

    public string CommitHash => BuildMetadata.CommitHash;

    public string BuildCommitHashUrl => "https://github.com/KloBraticc/Voidstrap/commit/" + BuildMetadata.CommitHash;

    public Visibility BuildCommitVisibility
    {
        get
        {
            if (!App.IsActionBuild)
            {
                return Visibility.Collapsed;
            }
            return Visibility.Visible;
        }
    }
}
