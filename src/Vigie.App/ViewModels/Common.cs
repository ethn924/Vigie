using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vigie.App.Services;
using Vigie.Core.Model;

namespace Vigie.App.ViewModels;

public partial class RecommendationItem(Recommendation recommendation, bool selected, Action<RecommendationItem>? dismiss = null) : ObservableObject
{
    public Recommendation Recommendation { get; } = recommendation;

    public bool CanDismiss => dismiss is not null;

    [RelayCommand]
    private void Dismiss() => dismiss?.Invoke(this);

    public bool CanSelect => Recommendation.Actionable && Recommendation.Operation is not null;

    [ObservableProperty]
    private bool _isSelected = selected && recommendation.Actionable && recommendation.Operation is not null;

    [RelayCommand]
    private void OpenLink() => Dialogs.Open(Recommendation.OfficialLink);
}

/// <summary>An inventory value as shown: masked when sensitive, with its source and reliability.</summary>
public sealed class FieldView(InventoryField item, bool showSensitive)
{
    public string Label => item.Label;

    public string Value => ReportExporter.Value(item, showSensitive);

    public string? Note => item.Note;

    public Coverage Coverage => item.Coverage;

    public string Source => item.Source;

    public string SourceText => $"Source : {item.Source}\n{Localization.Loc.Enum(item.Reliability)}";
}

public sealed class ComponentView(HardwareComponent component, bool showSensitive)
{
    public string Name => component.Name;

    public ComponentCategory Category => component.Category;

    public IReadOnlyList<FieldView> Fields { get; } = [.. component.Fields.Select(f => new FieldView(f, showSensitive))];
}

/// <summary>A live value with its recent history, for the dashboard tiles.</summary>
public partial class LiveTile(string title, double maximum = double.NaN) : ObservableObject
{
    public string Title { get; } = title;

    /// <summary>Fluent icon name shown next to the title.</summary>
    public string Icon { get; init; } = "DataUsage24";

    public double Maximum { get; } = maximum;

    [ObservableProperty]
    private string _value = "—";

    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    private double[] _history = [];

    [ObservableProperty]
    private bool _available = true;

    /// <summary>Lowest and highest value over the chart's window (the last minute).</summary>
    [ObservableProperty]
    private string _range = string.Empty;

    public void Show(double[] history, string unit)
    {
        History = history;
        Range = history.Length > 1 ? $"Dernière minute : min {history.Min():0.#} · max {history.Max():0.#} {unit}" : string.Empty;
    }
}
