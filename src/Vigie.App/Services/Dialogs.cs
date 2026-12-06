using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Vigie.App.Localization;
using Vigie.Core.Model;
using Wpf.Ui.Controls;
using MessageBox = Wpf.Ui.Controls.MessageBox;
using MessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Vigie.App.Services;

public static class Dialogs
{
    public static async Task<bool> ConfirmAsync(string title, UIElement content, string primary, string close = "Annuler")
    {
        var box = new MessageBox
        {
            Title = title,
            Content = new ScrollViewer { Content = content, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = primary,
            CloseButtonText = close,
            MinWidth = 560,
            MaxWidth = 760,
            Owner = Application.Current.MainWindow,
        };
        return await box.ShowDialogAsync() == MessageBoxResult.Primary;
    }

    public static Task InfoAsync(string title, string text) => new MessageBox
    {
        Title = title,
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 640 },
        CloseButtonText = Loc.T("Common_Close"),
        Owner = Application.Current.MainWindow,
    }.ShowDialogAsync();

    /// <summary>The confirmation every change goes through: what it does now, what it will do, risks and way back.</summary>
    public static UIElement Describe(IReadOnlyList<ActionPreview> previews, bool simulate)
    {
        var panel = new StackPanel { MaxWidth = 700 };
        if (simulate)
        {
            panel.Children.Add(Text("Mode simulation : rien ne sera modifié sur ce PC. Vigie montre ce qui serait fait.", bold: true, brush: "InfoBrush"));
        }

        foreach (var p in previews)
        {
            panel.Children.Add(Text(p.Title, bold: true, top: 10));
            if (!p.Validation.IsValid)
            {
                panel.Children.Add(Text("Refusé : " + string.Join(" ; ", p.Validation.Errors), brush: "BadBrush"));
                continue;
            }

            if (p.Inspection is { } i)
            {
                panel.Children.Add(Text($"Actuellement : {i.CurrentState}"));
                panel.Children.Add(Text(i.AlreadyInTargetState ? "Déjà dans l'état visé : rien ne sera changé." : $"Après : {i.PlannedState}"));
                if (!i.PreconditionsMet)
                {
                    panel.Children.Add(Text("Conditions non remplies : " + string.Join(" ; ", i.Preconditions), brush: "WarnBrush"));
                }

                foreach (var r in i.Risks.Where(r => r.Length > 0))
                {
                    panel.Children.Add(Text("• " + r, brush: "WarnBrush"));
                }
            }

            var tags = new List<string> { Loc.Enum(p.Reversibility) };
            if (p.NeedsAdmin)
            {
                tags.Add("droits administrateur (fenêtre de confirmation Windows)");
            }

            if (p.NeedsReboot)
            {
                tags.Add("redémarrage nécessaire");
            }

            panel.Children.Add(Text(string.Join(" · ", tags), caption: true));
        }

        panel.Children.Add(Text("Chaque changement est vérifié après application ; en cas d'échec, tout ce qui a été changé dans la transaction est remis comme avant. Vous pourrez aussi le défaire plus tard depuis l'Historique.", caption: true, top: 14));
        return panel;
    }

    private static TextBlock Text(string text, bool bold = false, string? brush = null, bool caption = false, double top = 2)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        if (brush is not null)
        {
            t.Foreground = (Brush)Application.Current.Resources[brush];
        }
        else if (caption)
        {
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            t.FontSize = 12;
        }

        return t;
    }

    /// <summary>Opens a web page or a ms-settings: page. Only the links Vigie itself writes are ever opened.</summary>
    public static void Open(string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || !(target.StartsWith("https://", StringComparison.Ordinal) || target.StartsWith("ms-settings:", StringComparison.Ordinal)))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// <summary>Runs a set of operations after confirmation; reports the outcome. Returns null when the user declined.</summary>
    public static async Task<ActionOutcome?> RunWithConfirmationAsync(string title, IReadOnlyList<Core.Model.OperationRequest> items, bool simulate, IProgress<Core.Operations.TransactionProgress>? progress = null)
    {
        var actions = AppServices.Current.Actions;
        var previews = await actions.PreviewAsync(items, CancellationToken.None);
        if (previews.All(p => !p.Validation.IsValid))
        {
            await InfoAsync(title, string.Join("\n", previews.SelectMany(p => p.Validation.Errors)));
            return null;
        }

        if (!await ConfirmAsync(title, Describe(previews, simulate), simulate ? "Simuler" : Loc.T("Common_Apply")))
        {
            return null;
        }

        var outcome = await actions.RunAsync(title, items, simulate, progress, CancellationToken.None);
        await InfoAsync(outcome.Success ? "Terminé" : "Terminé avec des réserves", outcome.Summary);
        return outcome;
    }
}
