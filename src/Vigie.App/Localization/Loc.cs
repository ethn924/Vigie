using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace Vigie.App.Localization;

/// <summary>
/// Interface strings. French is the neutral language (Resources/Strings.resx); other languages are satellite files
/// (Strings.en.resx). The language is chosen at start-up from the settings.
/// </summary>
public static class Loc
{
    private static readonly ResourceManager Resources = new("Vigie.App.Resources.Strings", typeof(Loc).Assembly);

    public static CultureInfo Culture { get; set; } = CultureInfo.GetCultureInfo("fr-FR");

    public static IReadOnlyList<(string Code, string Name)> Languages { get; } = [("fr-FR", "Français"), ("en-US", "English")];

    public static string T(string key) => Resources.GetString(key, Culture) ?? key;

    public static string F(string key, params object[] args) => string.Format(Culture, T(key), args);

    public static string Enum(Enum value) => Resources.GetString($"{value.GetType().Name}_{value}", Culture) ?? value.ToString();
}

/// <summary>XAML: Text="{l:Loc Nav_Dashboard}".</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
