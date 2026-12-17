using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace AleappReader.App;

/// <summary>A LEXIS text in XAML, in the interface language: <c>{local:T 'Case tree'}</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) => Text = text;
    public string Text { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => Core.Loc.T(Text.StartsWith("{}") ? Text[2..] : Text); // '{}' escapes a text starting with {0}
}

/// <summary>A choice of a filter list (marked with a /*choice*/ comment before its literal), shown in the interface language; the value
/// itself, compared by the code, stays English. Looked up as "choice|…", so data in the same list is never translated.</summary>
public sealed class ChoiceConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is string s ? Core.Loc.Tc("choice", s) : value;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
