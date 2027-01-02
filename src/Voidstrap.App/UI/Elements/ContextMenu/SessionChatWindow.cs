using System.Windows;
using System.Windows.Controls;
using Voidstrap.UI.Elements.Chat;

namespace Voidstrap.UI.Elements.Overlay;

internal sealed class SessionChatWindow : Window, IDockPanelView
{
    private readonly ChatView _chat = new();

    public SessionChatWindow()
    {
        Title = Strings.Ui_Misc2_Chat;
        Width = 880;
        Height = 620;
        MinWidth = 560;
        MinHeight = 360;
        Content = new Grid { Children = { _chat } };
        Closed += OnClosed;
    }

    public void Preload() => _chat.Preload();

    public void SetPanelVisible(bool visible) => _chat.SetActive(visible);

    private void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        _chat.SetActive(false);
        _chat.Release();
    }
}
