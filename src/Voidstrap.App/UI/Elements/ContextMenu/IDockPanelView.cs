namespace Voidstrap.UI.Elements.Overlay;

internal interface IDockPanelView
{
    bool StaysLoaded => true;

    void Preload() { }

    void SetPanelVisible(bool visible) { }

    void Unload() { }
}
