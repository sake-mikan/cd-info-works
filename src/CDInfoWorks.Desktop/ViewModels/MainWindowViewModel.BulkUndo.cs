using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record BulkChange(FieldKey Key, SavedFieldChoice? Before, SavedFieldChoice? After);
    private readonly Stack<BulkChange[]> bulkChanges = [];

    public string UndoBulkChoicesLabel => Text("UndoBulkChoices");
    public string UndoBulkChoicesTip => Text("UndoBulkChoicesTip");
    public bool ShowUndoBulkChoices => bulkChanges.Any(changes => changes.Any(StillInPlace));

    /// <summary>A field edited after the bulk change is the user's newer decision, so undo leaves it alone.</summary>
    private bool StillInPlace(BulkChange change) => fieldChoices.GetValueOrDefault(change.Key) == change.After;

    /// <summary>Chooses many fields as one step: values are recomputed once, and the step can be undone.</summary>
    private void ChangeInBulk(Action change)
    {
        var before = new Dictionary<FieldKey, SavedFieldChoice>(fieldChoices);
        confirmingMajority = true;
        try { change(); }
        finally
        {
            confirmingMajority = false;
            var changes = before.Keys.Union(fieldChoices.Keys)
                .Select(key => new BulkChange(key, before.GetValueOrDefault(key), fieldChoices.GetValueOrDefault(key)))
                .Where(entry => entry.Before != entry.After).ToArray();
            if (changes.Length > 0) bulkChanges.Push(changes);
            MetadataValuesChanged();
        }
    }

    private bool CanUndoBulkChoices() => IsIdle && ShowUndoBulkChoices;

    [RelayCommand(CanExecute = nameof(CanUndoBulkChoices))]
    private void UndoBulkChoices()
    {
        if (!CanUndoBulkChoices()) return;
        BulkChange[] changes;
        do changes = bulkChanges.Pop().Where(StillInPlace).ToArray();
        while (changes.Length == 0);
        var undone = changes.Select(change => cells.TryGetValue(change.Key, out var cell) ? ReviewKey(cell) : change.Key).Distinct().Count();
        foreach (var change in changes)
            if (change.Before is { } before) fieldChoices[change.Key] = before;
            else fieldChoices.Remove(change.Key);
        if (DiscId.Length > 0) SetChoicesState("SavedChoiceDirty");
        RebuildMetadata();
        ShowStatusText(FormatText("BulkChoicesUndone", undone));
    }
}
