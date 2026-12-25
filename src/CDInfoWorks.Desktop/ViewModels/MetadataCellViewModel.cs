using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Domain.Metadata;
using System.Globalization;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed record MetadataChoice(string Value, string Label, Guid CandidateId)
{
    public string Provider { get; init; } = "";
    public string Record { get; init; } = "";
    public string Display { get; init; } = "";
    public IReadOnlyList<SourceBadge> Sources { get; init; } = [];
}

public sealed record MetadataSourceOption(SourceBadge Source, string Value, string Record, IRelayCommand Pick,
    IRelayCommand ApplyColumn, bool ShowApplyColumn, string ApplyColumnLabel)
{
    public string Prefix { get; init; } = "";
    public string Difference { get; init; } = "";
    public string Suffix { get; init; } = "";

    internal MetadataSourceOption MarkDifference(string adopted)
    {
        if (adopted.Length == 0 || Value == adopted) return this with { Prefix = Value };
        var current = StringInfo.ParseCombiningCharacters(Value);
        var other = StringInfo.ParseCombiningCharacters(adopted);
        static int Start(string text, int[] starts, int index) => index == starts.Length ? text.Length : starts[index];
        bool Equal(int left, int right) => Value.AsSpan(current[left], Start(Value, current, left + 1) - current[left])
            .SequenceEqual(adopted.AsSpan(other[right], Start(adopted, other, right + 1) - other[right]));
        var limit = Math.Min(current.Length, other.Length);
        var prefix = 0;
        while (prefix < limit && Equal(prefix, prefix)) prefix++;
        var suffix = 0;
        while (suffix < limit - prefix && Equal(current.Length - 1 - suffix, other.Length - 1 - suffix)) suffix++;
        var start = Start(Value, current, prefix);
        var end = Start(Value, current, current.Length - suffix);
        return this with { Prefix = Value[..start], Difference = Value[start..end], Suffix = Value[end..] };
    }
}
public sealed record MetadataLookupBadge(SourceBadge Source, string Status);
public sealed record MetadataSourceMark(SourceBadge Source, bool Agrees)
{
    public string Symbol => Agrees ? "●" : "○";
}

public sealed record MetadataSourceColumn(IReadOnlyList<MetadataSourceOption> Options);

public sealed partial class MetadataCellViewModel : ObservableObject
{
    private static readonly IBrush ManualColor = Brush.Parse("#674187");
    private readonly string fallback;
    private readonly string suggestedLabel;
    private readonly SourceBadge manualBadge;
    private readonly Func<string, string> comparisonKey;
    private readonly bool japaneseGenres;
    private readonly bool consensus;
    private readonly string emptyExplanation;
    private readonly Func<string, string> savedSpelling;
    [ObservableProperty] private MetadataChoice? selected;
    [ObservableProperty] private string? manualValue;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyEditCommand))] private string editText;
    [ObservableProperty] private bool showCell = true;

    internal MetadataCellViewModel(FieldKey key, string label, string fallback, string watermark,
        MetadataChoice[] options, MetadataChoice[] choices, MetadataChoice? selection, MetadataChoice? suggestion, string? manual,
        string applyEditLabel, string undoEditLabel, Func<string, string> applyColumnLabel, string manualLabel, string suggestedLabel,
        Action<MetadataChoice> applyColumn, Func<string, string> comparisonKey, bool japaneseGenres, bool consensus,
        string emptyExplanation, Func<string, string>? savedSpelling = null)
    {
        this.savedSpelling = savedSpelling ?? (value => value);
        Key = key;
        Label = label;
        this.fallback = fallback;
        this.comparisonKey = comparisonKey;
        this.japaneseGenres = japaneseGenres;
        this.consensus = consensus;
        this.emptyExplanation = emptyExplanation;
        this.suggestedLabel = suggestedLabel;
        Watermark = watermark;
        ApplyEditLabel = applyEditLabel;
        UndoEditLabel = undoEditLabel;
        Options = options;
        SourceChoices = choices;
        Recommendation = suggestion;
        selected = selection;
        manualValue = manual;
        editText = manual is not null ? Present(manual) : Saved((selection ?? suggestion)?.Value ?? "");
        manualBadge = new(manualLabel, ManualColor);
        SourceOptions = choices.Select(c => new MetadataSourceOption(c.Sources[0], c.Value.Length == 0 ? "—" : Present(c.Value),
            c.Record + (c.Value.Length > 0 ? "\n" + c.Value : ""),
            new RelayCommand(() => Choose(c), () => c.Value.Length > 0), new RelayCommand(() => applyColumn(c)),
            c.Value.Length > 0 && key.TrackNumber is not null && CanEdit, applyColumnLabel(c.Sources[0].Name))).ToArray();
    }

    public FieldKey Key { get; }
    public string Label { get; }
    public string Watermark { get; }
    public string ApplyEditLabel { get; }
    public string UndoEditLabel { get; }
    public MetadataSourceColumn Player => CompareColumn("Player");
    public MetadataSourceColumn MusicBrainz => CompareColumn("MusicBrainz");
    public MetadataSourceColumn Freedb => CompareColumn("freedb 日本語");
    public MetadataSourceColumn CdInfoMaster => CompareColumn("CD Info Master");
    public MetadataSourceColumn MusicCenter => CompareColumn("Music Center for PC");
    internal bool GroupedGenre { get; set; }

    private MetadataSourceColumn CompareColumn(string provider) => new(SourceOptions.Where(option => option.Source.Name == provider)
        .Select(option => option.MarkDifference(ManualValue is { } manual ? Present(manual) :
            (Selected ?? Recommendation ?? Options.FirstOrDefault())?.Display ?? "")).ToArray());
    public IReadOnlyList<MetadataChoice> Options { get; }
    internal IReadOnlyList<MetadataChoice> SourceChoices { get; }
    public IReadOnlyList<MetadataSourceOption> SourceOptions { get; }
    public MetadataChoice? Recommendation { get; }
    public string RecommendationText => Recommendation is not null && (NeedsChoice || ReviewRecommended)
        ? suggestedLabel + " · " + Recommendation.Label : "";
    public string AdoptedValue => NeedsChoice ? Watermark : Value;
    public bool CanEdit => Key.Field != MetadataField.TrackLength;
    public bool IsManual => ManualValue is not null;
    public bool HasConflict => Options.Count > 1;
    public bool NeedsChoice => CanEdit && HasConflict && !consensus && Selected is null && !IsManual;
    public bool ReviewRecommended => CanEdit && consensus && Selected is null && !IsManual;
    internal MetadataChoice? AppliedChoice => Selected ?? (consensus ? Recommendation : null);
    public bool IsEmpty => !IsManual && Selected is null && Recommendation is null && !NeedsChoice && fallback is "—" or "…";
    public string Value => ManualValue is { } manual ? Present(manual) :
        (Selected ?? Recommendation) is { } choice ? savedSpelling(choice.Display) : (NeedsChoice ? Watermark : fallback);
    public IReadOnlyList<SourceBadge> Badges => IsManual ? [manualBadge] : (Selected ?? Recommendation) is { } choice
        ? Options.FirstOrDefault(option => comparisonKey(option.Value) == comparisonKey(choice.Value))?.Sources ?? choice.Sources : [];
    public IReadOnlyList<MetadataSourceMark> SourceMarks
    {
        get
        {
            var adopted = ManualValue ?? AppliedChoice?.Value;
            return SourceChoices.Where(source => source.Value.Length > 0).GroupBy(source => source.Sources[0])
                .Select(group => new MetadataSourceMark(group.Key,
                    adopted is not null && group.Any(choice => comparisonKey(choice.Value) == comparisonKey(adopted)))).ToArray();
        }
    }
    public string Tooltip => string.Join("\n", new[]
    {
        Label, IsEmpty ? emptyExplanation : Value,
        (NeedsChoice || ReviewRecommended) && Recommendation is not null ? suggestedLabel : ""
    }.Concat(SourceChoices.Select(source => $"{source.Sources[0].Name} · {(source.Value.Length == 0 ? "—" : source.Value)}"))
        .Where(line => line.Length > 0));

    /// <summary>Every distinct value as the sources wrote it, the one in use marked. A manual edit comes first.</summary>
    internal IReadOnlyList<TrackDetailValue> FullValues()
    {
        var adopted = ManualValue is null ? AppliedChoice?.Value : null;
        var values = SourceChoices.Where(choice => choice.Value.Length > 0).GroupBy(choice => choice.Display, StringComparer.Ordinal)
            .Select(group => new TrackDetailValue(group.SelectMany(choice => choice.Sources).Distinct().ToArray(), group.Key,
                adopted is not null && group.Any(choice => comparisonKey(choice.Value) == comparisonKey(adopted))));
        return (ManualValue is { } manual ? values.Prepend(new([manualBadge], Present(manual), true)) : values).ToArray();
    }

    internal void SetDifferenceFilter(bool value) => ShowCell = !value || HasConflict;

    internal void Choose(MetadataChoice choice)
    {
        ManualValue = null;
        EditText = Saved(choice.Value);
        Selected = choice;
    }

    private bool CanApplyEdit() => CanEdit && EditText.Trim().Length is > 0 and <= 4096;

    [RelayCommand(CanExecute = nameof(CanApplyEdit))]
    private void ApplyEdit()
    {
        if (!CanEdit || EditText.Trim() is not { Length: > 0 and <= 4096 } value) return;
        ManualValue = value;
        EditText = Present(value);
    }

    [RelayCommand]
    private void UndoEdit()
    {
        ManualValue = null;
        EditText = Saved((Selected ?? Recommendation)?.Value ?? "");
    }

    /// <summary>A source's value as it will be saved.</summary>
    private string Saved(string value) => savedSpelling(Present(value));
    private string Present(string value) => GenreNames.ForField(Key.Field, value, japaneseGenres);

    partial void OnSelectedChanged(MetadataChoice? value) => RefreshDisplay();
    partial void OnManualValueChanged(string? value) => RefreshDisplay();

    private void RefreshDisplay()
    {
        OnPropertyChanged(nameof(NeedsChoice));
        OnPropertyChanged(nameof(ReviewRecommended));
        OnPropertyChanged(nameof(RecommendationText));
        OnPropertyChanged(nameof(AdoptedValue));
        OnPropertyChanged(nameof(IsManual));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Badges));
        OnPropertyChanged(nameof(SourceMarks));
        OnPropertyChanged(nameof(Player));
        OnPropertyChanged(nameof(MusicBrainz));
        OnPropertyChanged(nameof(Freedb));
        OnPropertyChanged(nameof(CdInfoMaster));
        OnPropertyChanged(nameof(MusicCenter));
        OnPropertyChanged(nameof(Tooltip));
    }
}
