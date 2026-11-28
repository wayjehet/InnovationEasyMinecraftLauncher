using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using IEML.Core.Services;
namespace IEML.App;

/// <summary>XAML 用法：Text="{l:T AccountPage.002}"，需要 xmlns:l="clr-namespace:IEML.App"。</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public string Key { get; set; } = "";
    public TExtension() { }
    public TExtension(string key) { Key = key; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var b = new Binding(nameof(Loc.Language))
        {
            Source = Loc.Instance,
            Mode = BindingMode.OneWay,
            Converter = KeyConverter.Instance,
            ConverterParameter = Key,
        };
        return b.ProvideValue(serviceProvider);
    }

    sealed class KeyConverter : IValueConverter
    {
        public static readonly KeyConverter Instance = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            Loc.Instance.Get((string)parameter);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }
}
