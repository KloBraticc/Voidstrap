namespace Voidstrap.UI.ViewModels.Settings;

public sealed class ClipperOption<T>(T value, Func<string> label) : NotifyPropertyChangedViewModel
{
    public T Value => value;

    public string Label => label();

    public void Refresh() => OnPropertyChanged(nameof(Label));

    public override string ToString() => Label;
}
