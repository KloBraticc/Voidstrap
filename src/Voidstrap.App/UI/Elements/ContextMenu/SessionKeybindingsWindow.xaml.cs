using System.Windows;
using System.Windows.Input;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionKeybindingsWindow : Window, IDockPanelView
{
    public SessionKeybindingsWindow()
    {
        InitializeComponent();
    }

    public void SetPanelVisible(bool visible)
    {
        if (visible)
            Editor.ReadBindings();
        else
            Editor.CancelRecording();
    }

    internal bool HandleHostedPreviewKeyDown(KeyEventArgs e) => Editor.HandleKey(e);
}
