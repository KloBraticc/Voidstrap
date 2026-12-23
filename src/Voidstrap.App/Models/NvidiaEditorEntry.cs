using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Voidstrap.Models;

public class NvidiaEditorEntry : INotifyPropertyChanged
{
    private string _name = "";
    private string _settingId = "";
    private string _value = "";
    private string _valueType = "Dword";

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public string SettingId
    {
        get => _settingId;
        set => Set(ref _settingId, value);
    }

    public string Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    public string ValueType
    {
        get => _valueType;
        set => Set(ref _valueType, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public NvidiaEditorEntry Clone() => new()
    {
        Name = Name,
        SettingId = SettingId,
        Value = Value,
        ValueType = ValueType,
    };

    private void Set(ref string field, string value, [CallerMemberName] string? name = null)
    {
        field = value ?? "";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
