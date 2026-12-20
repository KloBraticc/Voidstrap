using Wpf.Ui.Common;

namespace Voidstrap.Models;

public sealed record StatsTile(SymbolRegular Symbol, string Label, string Value, double Percent, string Caption);
