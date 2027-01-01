namespace Voidstrap.UI.Elements.Overlay;

internal interface IDockPanelView
{
    bool StaysLoaded => true;

    void Preload() { }

    bool PreloadNext() => false;

    void SetPanelVisible(bool visible) { }

    void Unload() { }
}
