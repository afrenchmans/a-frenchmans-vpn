using System.Windows.Data;
using System.Windows.Markup;
using VpnClient.UI.Services;

namespace VpnClient.UI.Markup;

/// <summary>
/// XAML-расширение локализации: {local:Loc Key}. Перевод обновляется при смене языка.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"Item[{Key}]")
        {
            Source = LocalizationService.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
