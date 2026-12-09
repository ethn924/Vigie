using System.Globalization;

namespace Vigie.Core.Operations;

/// <summary>One registry value a preference is made of, and the values it may take.</summary>
/// <param name="Required">Windows always holds this value: it is never deleted.</param>
public sealed record PreferenceTarget(RegistryRoot Root, string Key, string Name, RegValueKind Kind, Func<RegValue, bool> Accepts, bool Required = false);

/// <summary>
/// A Windows setting Vigie may copy from one PC to another. The whitelist is fixed: per-user values only (no
/// administrator rights), each with the exact values it may take. Absent from the registry means "Windows default".
/// </summary>
public sealed record WindowsPreference(string Id, string Group, string Label, DesktopArea Area, IReadOnlyList<PreferenceTarget> Targets, Func<IReadOnlyList<RegValue?>, string> Describe)
{
    public const string DefaultLabel = "Réglage par défaut de Windows";

    /// <summary>Whether a state (one value per target, null = absent) may be written.</summary>
    public bool Accepts(IReadOnlyList<RegValue?> state) =>
        state.Count == Targets.Count && Targets.Zip(state).All(x => x.Second is null ? !x.First.Required : x.Second.Kind == x.First.Kind && x.First.Accepts(x.Second));

    public IReadOnlyList<RegValue?> Read(IRegistryStore registry) => [.. Targets.Select(t => registry.Get(t.Root, t.Key, t.Name))];

    public static bool Same(IReadOnlyList<RegValue?> a, IReadOnlyList<RegValue?> b) =>
        a.Count == b.Count && a.Zip(b).All(x => RegValue.Serialize(x.First) == RegValue.Serialize(x.Second));
}

public static class WindowsPreferences
{
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Search = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string Content = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string Mouse = @"Control Panel\Mouse";
    private const string Keyboard = @"Control Panel\Keyboard";

    public static IReadOnlyList<WindowsPreference> All { get; } =
    [
        Choice("theme.apps", "Apparence", "Mode des applications", DesktopArea.Theme, Personalize, "AppsUseLightTheme", (0, "Sombre"), (1, "Clair")),
        Choice("theme.system", "Apparence", "Mode de Windows (barre des tâches, Démarrer)", DesktopArea.Theme, Personalize, "SystemUsesLightTheme", (0, "Sombre"), (1, "Clair")),
        Choice("theme.transparency", "Apparence", "Effets de transparence", DesktopArea.Theme, Personalize, "EnableTransparency", (0, "Désactivés"), (1, "Activés")),
        Choice("theme.accentOnTaskbar", "Apparence", "Couleur d'accentuation sur Démarrer et la barre des tâches", DesktopArea.Theme, Personalize, "ColorPrevalence", (0, "Non"), (1, "Oui")),

        Choice("taskbar.alignment", "Barre des tâches", "Alignement des icônes", DesktopArea.Explorer, Advanced, "TaskbarAl", (0, "À gauche"), (1, "Au centre")),
        Choice("taskbar.search", "Barre des tâches", "Recherche", DesktopArea.Explorer, Search, "SearchboxTaskbarMode", (0, "Masquée"), (1, "Icône seule"), (2, "Zone de recherche"), (3, "Icône et libellé")),
        Choice("taskbar.taskView", "Barre des tâches", "Bouton Vue des tâches", DesktopArea.Explorer, Advanced, "ShowTaskViewButton", (0, "Masqué"), (1, "Affiché")),
        Choice("taskbar.endTask", "Barre des tâches", "« Fin de tâche » au clic droit", DesktopArea.Explorer, Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", (0, "Non"), (1, "Oui")),

        Choice("explorer.extensions", "Explorateur de fichiers", "Extensions des fichiers (.exe, .pdf…)", DesktopArea.Explorer, Advanced, "HideFileExt", (0, "Affichées"), (1, "Masquées")),
        Choice("explorer.hidden", "Explorateur de fichiers", "Fichiers et dossiers cachés", DesktopArea.Explorer, Advanced, "Hidden", (1, "Affichés"), (2, "Masqués")),
        Choice("explorer.launchTo", "Explorateur de fichiers", "Ouvrir l'Explorateur sur", DesktopArea.Explorer, Advanced, "LaunchTo", (1, "Ce PC"), (2, "Accueil")),
        Choice("explorer.compact", "Explorateur de fichiers", "Mode compact", DesktopArea.Explorer, Advanced, "UseCompactMode", (0, "Non"), (1, "Oui")),
        Choice("start.recent", "Explorateur de fichiers", "Éléments récents dans Démarrer et l'Explorateur", DesktopArea.Explorer, Advanced, "Start_TrackDocs", (0, "Masqués"), (1, "Affichés")),

        new(
            "mouse.precision",
            "Souris et clavier",
            "Améliorer la précision du pointeur (accélération)",
            DesktopArea.Mouse,
            [
                Text(Mouse, "MouseSpeed", 0, 2),
                Text(Mouse, "MouseThreshold1", 0, 50),
                Text(Mouse, "MouseThreshold2", 0, 50),
            ],
            s => s[0]?.Text is { } v ? (v == "0" ? "Désactivée" : "Activée") : DefaultLabel_),
        new("mouse.sensitivity", "Souris et clavier", "Vitesse du pointeur", DesktopArea.Mouse, [Text(Mouse, "MouseSensitivity", 1, 20)], s => s[0]?.Text is { } v ? $"{v} sur 20" : DefaultLabel_),
        new("keyboard.delay", "Souris et clavier", "Délai avant répétition d'une touche", DesktopArea.Keyboard, [Text(Keyboard, "KeyboardDelay", 0, 3)], s => s[0]?.Text is { } v ? $"{v} (0 = court, 3 = long)" : DefaultLabel_),
        new("keyboard.speed", "Souris et clavier", "Vitesse de répétition d'une touche", DesktopArea.Keyboard, [Text(Keyboard, "KeyboardSpeed", 0, 31)], s => s[0]?.Text is { } v ? $"{v} sur 31" : DefaultLabel_),
        new(
            "accessibility.stickyKeys",
            "Souris et clavier",
            "Touches rémanentes : raccourci Maj ×5",
            DesktopArea.StickyKeys,
            [Text(@"Control Panel\Accessibility\StickyKeys", "Flags", 0, 4095)],
            s => s[0]?.Text is { } v && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var f) ? ((f & 4) == 0 ? "Raccourci désactivé" : "Raccourci actif") : DefaultLabel_),

        Choice("privacy.advertisingId", "Confidentialité", "Identifiant de publicité", DesktopArea.None, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", (0, "Désactivé"), (1, "Activé")),
        Choice("privacy.tailored", "Confidentialité", "Expériences personnalisées à partir des données de diagnostic", DesktopArea.None, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", (0, "Désactivées"), (1, "Activées")),
        Choice("privacy.tips", "Confidentialité", "Astuces et suggestions de Windows", DesktopArea.None, Content, "SubscribedContent-338389Enabled", (0, "Désactivées"), (1, "Activées")),
        Choice("privacy.startSuggestions", "Confidentialité", "Suggestions d'applications dans Démarrer", DesktopArea.None, Content, "SubscribedContent-338388Enabled", (0, "Désactivées"), (1, "Activées")),
    ];

    private static string DefaultLabel_ => WindowsPreference.DefaultLabel;

    public static WindowsPreference? Find(string? id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>A DWORD that takes one of a few documented values.</summary>
    private static WindowsPreference Choice(string id, string group, string label, DesktopArea area, string key, string name, params (int Value, string Label)[] choices) =>
        new(
            id,
            group,
            label,
            area,
            [new PreferenceTarget(RegistryRoot.CurrentUser, key, name, RegValueKind.DWord, v => v.Number is { } n && choices.Any(c => c.Value == n))],
            s => s[0] is null ? DefaultLabel_ : choices.FirstOrDefault(c => c.Value == s[0]!.Number).Label ?? $"Valeur {s[0]!.Number}");

    /// <summary>A number stored as text (Control Panel values), within a range. Windows always holds it.</summary>
    private static PreferenceTarget Text(string key, string name, int min, int max) =>
        new(RegistryRoot.CurrentUser, key, name, RegValueKind.String, v => int.TryParse(v.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max && v.Text!.Length <= 4, Required: true);

    /// <summary>The state as stored in a profile: one serialized value per target.</summary>
    public static IReadOnlyList<string> Serialize(IReadOnlyList<RegValue?> state) => [.. state.Select(RegValue.Serialize)];

    /// <summary>Null when the text is not a valid state of this preference.</summary>
    public static IReadOnlyList<RegValue?>? Parse(WindowsPreference preference, IReadOnlyList<string>? values)
    {
        if (values is null || values.Count != preference.Targets.Count)
        {
            return null;
        }

        try
        {
            var state = values.Select(RegValue.Parse).ToList();
            return preference.Accepts(state) ? state : null;
        }
        catch (Exception e) when (e is FormatException or OverflowException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
