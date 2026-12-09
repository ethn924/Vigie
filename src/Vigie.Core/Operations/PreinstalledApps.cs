namespace Vigie.Core.Operations;

/// <summary>One Store application Windows ships or adds by itself that Vigie may remove for the current user.</summary>
/// <param name="Name">Package name (Get-AppxPackage Name); with <paramref name="Prefix"/>, every package starting with it.</param>
public sealed record PreinstalledApp(string Name, string Label, string Why, bool Prefix = false)
{
    public bool Matches(string packageName) =>
        Prefix ? packageName.StartsWith(Name, StringComparison.OrdinalIgnoreCase) : packageName.Equals(Name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The whitelist of preinstalled applications Vigie offers to remove. Only extras: never the Store, the App
/// Installer, Photos, Calculator, Notepad, Terminal, Paint, Snipping Tool, the Xbox app and overlay (games need them),
/// codecs, language packs, or anything a driver or the system relies on. Anything not listed here is refused.
/// </summary>
public static class PreinstalledApps
{
    public static IReadOnlyList<PreinstalledApp> All { get; } =
    [
        new("Microsoft.BingNews", "Actualités (Microsoft Start)", "Fil d'actualités ; les sites restent accessibles dans le navigateur."),
        new("Microsoft.BingWeather", "Météo", "Prévisions ; un site météo fait la même chose."),
        new("Microsoft.GetHelp", "Obtenir de l'aide", "Assistant d'aide en ligne de Microsoft."),
        new("Microsoft.Getstarted", "Astuces", "Présentation de Windows pour les débutants."),
        new("Microsoft.MicrosoftSolitaireCollection", "Microsoft Solitaire Collection", "Jeux de cartes avec publicités."),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office)", "Raccourci vers l'offre Office en ligne ; n'enlève pas Word ou Excel installés."),
        new("Microsoft.People", "Contacts", "Ancienne application Contacts."),
        new("Microsoft.PowerAutomateDesktop", "Power Automate", "Automatisation de tâches pour usage professionnel."),
        new("Microsoft.Todos", "Microsoft To Do", "Listes de tâches liées au compte Microsoft."),
        new("Microsoft.WindowsFeedbackHub", "Hub de commentaires", "Envoi de remarques à Microsoft."),
        new("Microsoft.WindowsMaps", "Cartes", "Cartes hors ligne ; abandonnées par Microsoft."),
        new("Microsoft.ZuneVideo", "Films et TV", "Ancien lecteur vidéo ; le Lecteur multimédia le remplace."),
        new("Microsoft.YourPhone", "Mobile connecté", "Liaison avec un téléphone ; inutile sans téléphone associé."),
        new("Microsoft.549981C3F5F10", "Cortana", "Assistant vocal arrêté par Microsoft."),
        new("Clipchamp.Clipchamp", "Clipchamp", "Montage vidéo en ligne."),
        new("MicrosoftTeams", "Teams (personnel)", "Discussion grand public de Windows 11 ; n'enlève pas Teams professionnel."),
        new("Microsoft.Windows.DevHome", "Dev Home", "Tableau de bord pour développeurs, abandonné par Microsoft."),
        new("Microsoft.XboxApp", "Compagnon de la console Xbox", "Ancienne application ; l'application Xbox actuelle n'est pas touchée."),
        new("Microsoft.MixedReality.Portal", "Portail de réalité mixte", "Utile seulement avec un casque Windows Mixed Reality."),
        new("Microsoft.Microsoft3DViewer", "Visionneuse 3D", "Affichage de modèles 3D."),
        new("Microsoft.MSPaint", "Paint 3D", "Abandonné ; Paint classique n'est pas touché."),
        new("Microsoft.Office.OneNote", "OneNote pour Windows 10", "Ancienne version ; OneNote actuel n'est pas touché."),
        new("Microsoft.SkypeApp", "Skype", "Service arrêté par Microsoft."),
        new("Microsoft.Wallet", "Portefeuille", "Ancienne application de paiement."),
        new("Microsoft.Messaging", "Messages", "Ancienne application de SMS."),
        new("Microsoft.OneConnect", "Forfaits mobiles", "Achat de données mobiles."),
        new("Microsoft.Print3D", "Print 3D", "Préparation d'impressions 3D."),
        new("Microsoft.Copilot", "Copilot", "Assistant IA de Microsoft ; à garder si vous vous en servez."),
        new("MicrosoftCorporationII.MicrosoftFamily", "Microsoft Family", "Contrôle parental lié au compte Microsoft."),
        new("MicrosoftWindows.Client.WebExperience", "Widgets", "Panneau d'actualités et de météo de la barre des tâches."),
        new("king.com.", "Jeux King (Candy Crush…)", "Jeux ajoutés par Windows, avec achats intégrés.", Prefix: true),
        new("Disney.37853FC22B2CE", "Disney+", "Application ajoutée par Windows."),
        new("BytedancePte.Ltd.TikTok", "TikTok", "Application ajoutée par Windows."),
    ];

    public static PreinstalledApp? Find(string? packageName) =>
        packageName is { Length: > 0 } n ? All.FirstOrDefault(a => a.Matches(n)) : null;
}
