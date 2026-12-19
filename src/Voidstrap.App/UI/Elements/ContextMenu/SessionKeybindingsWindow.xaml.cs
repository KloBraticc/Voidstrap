using System.Windows;
using System.Windows.Input;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionKeybindingsWindow : Window
{
    public SessionKeybindingsWindow()
    {
        InitializeComponent();
    }

    internal bool HandleHostedPreviewKeyDown(KeyEventArgs e) => Editor.HandleKey(e);
}
