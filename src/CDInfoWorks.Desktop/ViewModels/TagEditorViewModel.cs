using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Desktop.Localization;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class TagEditorViewModel(string language, AudioTagEditor editor) : ObservableObject, IDisposable
{
    private readonly CultureInfo culture = CultureInfo.GetCultureInfo(language);
    private readonly List<TagEditorFile> files = [];
    private int sortColumn;
    private bool descending;
    [ObservableProperty] private bool renumberPending;
    private bool changeCover;
    private AudioTagImage? pendingCover;
    private readonly Dictionary<TagEditorFile, AudioTagChange> stagedEdits = [];
    private readonly Dictionary<TagEditorFile, string> transferSources = [];

    [ObservableProperty] private IReadOnlyList<TagEditorFile> visibleFiles = [];
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string customName = "";
    [ObservableProperty] private string status = "";
    [ObservableProperty] private string errors = "";
    [ObservableProperty] private bool busy;
    [ObservableProperty] private Bitmap? cover;
    [ObservableProperty] private bool keepBackups;
    [ObservableProperty] private string coverDimensions = "";

    public ObservableCollection<TagEditorField> StandardFields { get; } = [];
    public ObservableCollection<TagEditorField> CustomFields { get; } = [];
    public IReadOnlyList<TagEditorField> StandardRows => StandardFields.Where(row => row.Field is not
        (AudioTagField.Track or AudioTagField.TrackTotal or AudioTagField.Disc or AudioTagField.DiscTotal)).ToArray();
    public IReadOnlyList<TagEditorFieldPair> NumberPairs =>
        new[] { (AudioTagField.Track, AudioTagField.TrackTotal), (AudioTagField.Disc, AudioTagField.DiscTotal) }.Select(pair =>
            (First: StandardFields.FirstOrDefault(row => row.Field == pair.Item1), Second: StandardFields.FirstOrDefault(row => row.Field == pair.Item2)))
            .Where(pair => pair.First is not null && pair.Second is not null).Select(pair => new TagEditorFieldPair(pair.First!, pair.Second!)).ToArray();
    public string Title => Text("TagEditorLabel");
    public string FileMenuLabel => Text("FileMenu");
    public string EditMenuLabel => Text("EditMenu");
    public string MetadataMenuLabel => Text("MetadataMenu");
    public string FileColumnLabel => Text("FileColumn");
    public string PathColumnLabel => Text("PathColumn");
    public string FormatColumnLabel => Text("FormatColumn");
    public string TitleColumnLabel => Text("FieldTrackTitle");
    public string ArtistColumnLabel => Text("FieldTrackArtist");
    public string AlbumColumnLabel => Text("TagFieldAlbum");
    public string GenreColumnLabel => Text("TagFieldGenre");
    public string TrackNumberColumnLabel => Text("TagFieldTrack");
    public string OpenFilesLabel => Text("TagOpenFiles");
    public string OpenFolderLabel => Text("TagOpenFolder");
    public string CheckVisibleLabel => Text("TagCheckVisible");
    public string ClearSelectionLabel => Text("TagClearSelection");
    public string FilterLabel => Text("TagFilter");
    public string StandardLabel => Text("TagStandard");
    public string ExtendedLabel => Text("TagExtended");
    public string AddFieldLabel => Text("TagAddField");
    public string FieldNameLabel => Text("TagFieldName");
    public string Help => Text("TagHelp");
    public string SaveLabel => Text("TagSave");
    public string DiscardLabel => Text("TagDiscard");
    public string CloseLabel => Text("TagClose");
    public string RenumberLabel => Text("TagRenumber");
    public string CoverLabel => Text("CoverHeading");
    public string CandidateTagsLabel => Text("CandidateTags");
    public string MusicCenterTagsLabel => Text("MusicCenterTags");
    public string ChangesLabel => Text("TagChanges");
    public string BackupLabel => Text("TagBackup");
    public string ReplaceCoverLabel => Text("TagReplaceCover");
    public string RemoveCoverLabel => Text("TagRemoveCover");
    public string SelectionText => FormatText("TagSelection", files.Count(file => file.Checked), files.Count);
    public string CoverText => Text(changeCover
        ? pendingCover is null ? "TagCoverRemovePending" : "TagCoverPending"
        : Cover is null ? "TagCoverNoneOrMixed" : "TagCoverCurrent");
    private bool HasBulkEdits => changeCover || RenumberPending || StandardFields.Concat(CustomFields).Any(row => row.Apply);
    public bool CanChangeSelection => !Busy && !HasBulkEdits;
    public bool CanEdit => !Busy && files.Any(file => file.Checked);
    public bool Dirty => HasBulkEdits || stagedEdits.Count > 0;
    public bool CanSave => !Busy && Dirty && (CanEdit || stagedEdits.Count > 0);
    public bool CanFindCandidates => CanChangeSelection && CanEdit && !Dirty;
    public bool CanOpenFiles => !Busy && !Dirty;

    internal string Text(string key) => UiStrings.Get(key, culture);
    private string FormatText(string key, params object?[] arguments) => UiStrings.Format(key, culture, arguments);

    internal async Task OpenAsync(IEnumerable<string> paths)
    {
        if (Busy || Dirty) return;
        var newPaths = paths.Where(AudioTagEditor.Supports).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Except(files.Select(file => file.Snapshot.Path), StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (newPaths.Length == 0) { Status = Text("TagNoNewFiles"); return; }
        await RunAsync(async failures =>
        {
            foreach (var path in newPaths)
            {
                try
                {
                    var file = new TagEditorFile(await Task.Run(() => editor.Read(path)), culture.TwoLetterISOLanguageName == "ja");
                    files.Add(file);
                }
                catch (Exception ex) when (IsFileError(ex)) { failures.Add(Failure(path, ex)); }
            }
            if (!files.Any(file => file.Checked) && files.Count > 0)
                files[0].Checked = true;
            UpdateVisibleFiles();
            RebuildFields();
            Status = FormatText("TagOpened", newPaths.Length - failures.Count, failures.Count);
        });
    }

    internal async Task OpenFolderAsync(string path)
    {
        if (Busy || Dirty) return;
        try { await OpenAsync(await Task.Run(() => Directory.GetFiles(path))); }
        catch (Exception ex) when (IsFileError(ex))
        {
            Status = Text("TagFileError");
            Errors = Failure(path, ex);
        }
    }

    internal void SetCover(byte[]? bytes)
    {
        if (!CanEdit) return;
        Bitmap? image = null;
        AudioTagImage? data = null;
        if (bytes is not null)
        {
            var coverFile = FrontCover.FromBytes(bytes);
            image = Decode(bytes) ?? throw new InvalidDataException("Invalid cover image.");
            data = new(bytes, coverFile.Extension == ".png" ? "image/png" : "image/jpeg");
        }
        changeCover = true;
        pendingCover = data;
        CoverDimensions = ImageDetails.Describe(data?.Data);
        ReplacePreview(image);
        NotifyState();
    }

    internal void PreventClose() => Status = Text(Busy ? "TagWorking" : "TagUnsaved");

    internal async Task<AlbumDiscMap?> LoadDiscContextAsync()
    {
        if (!CanFindCandidates) return null;
        var selected = SelectedFiles();
        AlbumDiscMap? map = null;
        await RunAsync(async _ =>
        {
            var folders = selected.Select(file => Path.GetDirectoryName(file.FullPath)!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (folders.Length != 1) { Status = Text("CandidateTagsOneFolder"); return; }
            try
            {
                map = await AlbumDiscMap.ReadFolderAsync(folders[0]);
                if (map is null || selected.Any(file => !map.Files.Values.Contains(file.DisplayName, StringComparer.OrdinalIgnoreCase)))
                {
                    Status = Text("CandidateTagsNoMap");
                    map = null;
                }
                else Status = Text("CandidateTagsDiscReady");
            }
            catch (Exception ex) when (IsFileError(ex) || ex is System.Text.Json.JsonException or OverflowException)
            { Status = Text("CandidateTagsBadMap"); }
        });
        return map;
    }

    internal void StageCandidateTags(AlbumDiscMap map, IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> tags)
    {
        if (!CanFindCandidates) return;
        var trackNumbers = map.Files.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var file in SelectedFiles())
        {
            if (!trackNumbers.TryGetValue(file.DisplayName, out var track) || !tags.TryGetValue(track, out var values)) continue;
            var changed = AudioTagEditor.ProjectFields(file.Snapshot, values).Where(field => !PreviousValues(file, field).SequenceEqual(field.Values)).ToArray();
            if (changed.Length > 0) SetStagedEdit(file, new(changed));
        }
        Status = Text(stagedEdits.Count > 0 ? "CandidateTagsStaged" : "CandidateTagsUnchanged");
        NotifyState();
    }

    internal async Task<bool> StageMusicCenterTagsAsync(string directory)
    {
        if (!CanFindCandidates) return false;
        var selected = SelectedFiles();
        await RunAsync(async failures =>
        {
            var folder = Path.GetDirectoryName(selected[0].FullPath)!;
            if (selected.Any(file => !string.Equals(folder, Path.GetDirectoryName(file.FullPath), StringComparison.OrdinalIgnoreCase)))
            {
                Status = Text("TagTransferOneFolder");
                return;
            }

            try
            {
                var plan = await BuildTransferPlanAsync(directory, folder, selected);
                var filesByPath = selected.ToDictionary(file => file.FullPath, StringComparer.OrdinalIgnoreCase);
                foreach (var item in plan.Where(item => item.Change.Fields.Count > 0 || item.Change.ReplaceCover))
                {
                    var file = filesByPath[item.TargetPath];
                    SetStagedEdit(file, item.Change);
                    transferSources.Add(file, Path.GetFileName(item.SourcePath));
                }
                Status = FormatText(stagedEdits.Count == 0 ? "TagTransferUnchanged" : "TagTransferReady", stagedEdits.Count);
            }
            catch (TagTransferException ex)
            {
                Status = Text("TagTransferFailed");
                failures.Add(Text("TagTransfer" + ex.Failure) + (ex.Track is int number ? $" ({number:00})" : ""));
            }
            catch (Exception ex) when (IsFileError(ex) || ex is System.Text.Json.JsonException or OverflowException)
            { Status = Text("TagTransferFailed"); failures.Add(Failure(directory, ex)); }
        });
        return transferSources.Count > 0;
    }

    private async Task<IReadOnlyList<TagTransferItem>> BuildTransferPlanAsync(string directory, string folder, TagEditorFile[] selected)
    {
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), Path.TrimEndingDirectorySeparator(folder),
                StringComparison.OrdinalIgnoreCase)) throw new TagTransferException(TagTransferFailure.SameFile);
        var map = await AlbumDiscMap.ReadFolderAsync(folder);
        var recordedTracks = map?.Files.ToDictionary(entry => entry.Value, entry => entry.Key, StringComparer.OrdinalIgnoreCase);
        return await Task.Run(() =>
        {
            var targets = selected.Select(file =>
            {
                var fresh = editor.Read(file.FullPath, includeDuration: true);
                if (fresh.Version != file.Snapshot.Version) throw new AudioTagFileChangedException();
                var track = recordedTracks is null ? MusicCenterTagTransfer.TrackNumber(fresh) : recordedTracks.GetValueOrDefault(file.DisplayName);
                if (track is null or 0) throw new TagTransferException(TagTransferFailure.InvalidNumbering);
                return new TagTransferTarget(fresh, track.Value);
            }).ToArray();
            var sources = MusicCenterTagTransfer.ReadSourceFolder(editor, directory, CancellationToken.None);
            return MusicCenterTagTransfer.Plan(sources, targets, culture.TwoLetterISOLanguageName == "ja");
        });
    }

    partial void OnFilterChanged(string value)
    {
        UpdateVisibleFiles();
        SetSelection(VisibleFiles.Where(file => file.Checked).ToArray());
    }
    partial void OnBusyChanged(bool value) => NotifyState();

    private void UpdateVisibleFiles()
    {
        var term = Filter.Trim();
        var filtered = files.Where(file => file.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            file.Summary.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            file.FullPath.Contains(term, StringComparison.OrdinalIgnoreCase));
        string Key(TagEditorFile file) => sortColumn switch
        {
            1 => file.FolderPath, 2 => file.Container, 3 => file.TrackTitle, 4 => file.Artist,
            5 => file.Album, 6 => file.TrackNumber, 7 => file.Genre, _ => file.DisplayName
        };
        var ordered = descending ? filtered.OrderByDescending(Key, StringComparer.CurrentCultureIgnoreCase) :
            filtered.OrderBy(Key, StringComparer.CurrentCultureIgnoreCase);
        VisibleFiles = ordered.ThenBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal void SortFiles(int column)
    {
        descending = column == sortColumn && !descending;
        sortColumn = column;
        UpdateVisibleFiles();
    }

    [RelayCommand]
    private void CheckVisible() => SetSelection(VisibleFiles);

    [RelayCommand]
    private void ClearSelection() => SetSelection([]);

    internal void SetSelection(IReadOnlyList<TagEditorFile> selected)
    {
        if (!CanChangeSelection) return;
        var set = selected.ToHashSet();
        if (files.All(file => file.Checked == set.Contains(file))) return;
        foreach (var file in files) file.Checked = set.Contains(file);
        RebuildFields(resetStaged: false);
    }

    internal void StageCell(TagEditorFile file, AudioTagField field, string text)
    {
        if (!CanChangeSelection || !files.Contains(file)) return;
        var values = AudioTagEditor.IsMultivalued(field)
            ? text.Split(["\r\n", "\n", "\r"], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : string.IsNullOrWhiteSpace(text) ? [] : new[] { text.Trim() };
        if (field == AudioTagField.Genre && culture.TwoLetterISOLanguageName == "ja")
            values = values.Select(GenreNames.ToJapanese).ToArray();
        var previous = stagedEdits.GetValueOrDefault(file) ?? new([]);
        if (!file.TagValues(field).SequenceEqual(values))
        {
            var edit = new AudioTagFieldValue(field, field.ToString(), values);
            var fields = previous.Fields.Where(existing => existing.Field != field).ToList();
            if (!PreviousValues(file, edit).SequenceEqual(values)) fields.Add(edit);
            SetStagedEdit(file, previous with { Fields = fields });
            NotifyState();
        }
    }

    private void SetStagedEdit(TagEditorFile file, AudioTagChange edit)
    {
        if (edit.Fields.Count > 0 || edit.ReplaceCover) stagedEdits[file] = edit;
        else stagedEdits.Remove(file);
        file.DisplayStagedFields(edit.Fields);
    }

    [RelayCommand]
    private void AddField()
    {
        if (!CanEdit) return;
        var name = CustomName.Trim();
        if (!AudioTagEditor.IsValidCustomName(name) || CustomFields.Any(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Status = Text("TagInvalidField");
            return;
        }
        CustomFields.Add(new(null, name, name, "", Text("TagMultipleValues"), NotifyState));
        CustomName = "";
    }

    partial void OnRenumberPendingChanged(bool value) => NotifyState();

    [RelayCommand]
    private void RemoveCover() => SetCover(null);

    [RelayCommand]
    private void Discard()
    {
        if (Busy) return;
        RebuildFields();
        Status = Text("TagDiscarded");
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanSave) return;
        var edits = PlannedEdits();
        await RunAsync(async failures =>
        {
            var changed = 0;
            foreach (var (file, change) in edits)
            {
                try
                {
                    file.Update(await Task.Run(() => editor.Save(file.Snapshot, change, KeepBackups)));
                    SetStagedEdit(file, new([]));
                    changed++;
                }
                catch (Exception ex) when (IsFileError(ex)) { failures.Add(Failure(file.FullPath, ex)); }
            }
            if (failures.Count == 0) RebuildFields();
            UpdateVisibleFiles();
            Status = FormatText("TagSaveResult", changed, failures.Count);
        });
    }

    internal string PreviewChanges() => string.Join("\n\n", PlannedEdits().Select(edit =>
        (transferSources.TryGetValue(edit.File, out var source) ? source + " → " : "") + edit.File.DisplayName + "\n" +
        string.Join("\n", edit.Change.Fields.Select(field =>
            $"  {(field.Field is { } key ? Text("TagField" + key) : field.Name)}  {Format(PreviousValues(edit.File, field))} → {Format(field.Values)}")
            .Concat(edit.Change.ReplaceCover ? [Text(edit.Change.Cover is null ? "TagCoverRemovePending" : "TagCoverPending")] : []))));

    private static string Format(IReadOnlyList<string> values) => values.Count == 0 ? "—" : string.Join(" / ", values.Select(value => value.ReplaceLineEndings(" ↵ ")));

    private static IReadOnlyList<string> PreviousValues(TagEditorFile file, AudioTagFieldValue field) => file.Snapshot.Fields
        .FirstOrDefault(old => FieldId(old).Equals(FieldId(field), StringComparison.OrdinalIgnoreCase))?.Values ?? [];

    private static string FieldId(AudioTagFieldValue field) => field.Field is { } key ? ":" + key : field.Name;

    private TagEditorFile[] SelectedFiles() => files.Where(file => file.Checked).OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();

    private IReadOnlyList<(TagEditorFile File, AudioTagChange Change)> PlannedEdits()
    {
        var selected = SelectedFiles();
        var fields = StandardFields.Concat(CustomFields).Where(row => row.Apply).Select(row =>
        {
            var values = AudioTagEditor.IsMultivalued(row.Field)
                ? row.Value.Split(["\r\n", "\n", "\r"], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                : row.Value.Length == 0 ? [] : new[] { row.Value.ReplaceLineEndings("\n") };
            if (row.Field == AudioTagField.Genre && culture.TwoLetterISOLanguageName == "ja")
                values = values.Select(GenreNames.ToJapanese).Where(value => value.Length > 0).ToArray();
            return new AudioTagFieldValue(row.Field, row.Name, values);
        }).ToArray();
        return selected.Concat(stagedEdits.Keys.Where(file => !file.Checked)).Select((file, index) =>
        {
            var numbering = RenumberPending && file.Checked ? new AudioTagFieldValue[]
            {
                new(AudioTagField.Track, nameof(AudioTagField.Track), [(index + 1).ToString(CultureInfo.InvariantCulture)]),
                new(AudioTagField.TrackTotal, nameof(AudioTagField.TrackTotal), [selected.Length.ToString(CultureInfo.InvariantCulture)])
            } : [];
            var staged = stagedEdits.GetValueOrDefault(file);
            var edits = numbering.Concat(file.Checked ? fields : []).Concat(staged?.Fields ?? [])
                .DistinctBy(FieldId, StringComparer.OrdinalIgnoreCase).ToArray();
            return (file, new AudioTagChange(edits, (file.Checked && changeCover) || staged?.ReplaceCover == true,
                file.Checked && changeCover ? pendingCover : staged?.Cover));
        }).Where(edit => edit.Item2.Fields.Count > 0 || edit.Item2.ReplaceCover).ToArray();
    }

    private async Task RunAsync(Func<List<string>, Task> work)
    {
        var failures = new List<string>();
        Busy = true;
        Status = Text("TagWorking");
        Errors = "";
        try { await work(failures); }
        finally { Errors = string.Join("\n", failures); Busy = false; }
    }

    private void RebuildFields(bool resetStaged = true)
    {
        var selected = files.Where(file => file.Checked).Select(file => file.Snapshot).ToArray();
        changeCover = false;
        RenumberPending = false;
        pendingCover = null;
        if (resetStaged)
        {
            foreach (var file in stagedEdits.Keys) file.DisplayStagedFields([]);
            stagedEdits.Clear();
            transferSources.Clear();
        }
        StandardFields.Clear();
        CustomFields.Clear();
        if (selected.Length > 0)
        {
            foreach (var field in Enum.GetValues<AudioTagField>())
                StandardFields.Add(MakeField(selected, field, field.ToString(), Text("TagField" + field)));
            foreach (var name in selected.SelectMany(file => file.Fields).Where(field => field.Field is null)
                .Select(field => field.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                CustomFields.Add(MakeField(selected, null, name, name));
        }
        OnPropertyChanged(nameof(StandardRows));
        OnPropertyChanged(nameof(NumberPairs));
        var firstCover = selected.FirstOrDefault()?.Cover;
        var shared = firstCover is not null && selected.All(file =>
            file.Cover is { } other && other.Data.AsSpan().SequenceEqual(firstCover.Data)) ? firstCover : null;
        CoverDimensions = ImageDetails.Describe(shared?.Data);
        ReplacePreview(shared is null ? null : Decode(shared.Data));
        NotifyState();
    }

    private TagEditorField MakeField(AudioFileTags[] selected, AudioTagField? field, string name, string label)
    {
        string Value(AudioFileTags file) => string.Join("\n", (file.Fields.FirstOrDefault(entry => entry.Field == field &&
            (field is not null || entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))?.Values ?? [])
            .Select(value => field == AudioTagField.Genre && culture.TwoLetterISOLanguageName == "ja" ? GenreNames.ToJapanese(value) : value));
        var first = Value(selected[0]);
        var same = selected.All(file => Value(file) == first);
        return new(field, name, label, same ? first : "", same ? AudioTagEditor.IsMultivalued(field) ? Text("TagMultipleValues") : "" :
            Text("TagMixed"), NotifyState);
    }

    private string Failure(string path, Exception exception)
    {
        var detail = exception switch
        {
            AudioTagFileChangedException => Text("TagFileChanged"),
            AudioTagValueException value => Text("TagBadValue") + " " +
                (Enum.TryParse<AudioTagField>(value.Field, out var field) ? Text("TagField" + field) : value.Field),
            _ => Text("TagFileError")
        };
        return Path.GetFileName(path) + " — " + detail;
    }

    internal static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or
        NotSupportedException or InvalidOperationException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException;

    private static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(stream, 230);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
        { return null; }
    }

    private void ReplacePreview(Bitmap? image)
    {
        var old = Cover;
        Cover = image;
        old?.Dispose();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(Dirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanOpenFiles));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanChangeSelection));
        OnPropertyChanged(nameof(CanFindCandidates));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(CoverText));
    }

    public void Dispose() => ReplacePreview(null);
}

public sealed record TagEditorFieldPair(TagEditorField Number, TagEditorField Total);

public sealed partial class TagEditorFile(AudioFileTags snapshot, bool japanese = false) : ObservableObject
{
    private IReadOnlyList<AudioTagFieldValue> stagedFields = [];
    public AudioFileTags Snapshot { get; private set; } = snapshot;
    public string DisplayName => Path.GetFileName(Snapshot.Path);
    public string FullPath => Snapshot.Path;
    public string FolderPath => Path.GetDirectoryName(FullPath) ?? "";
    public string Container => Path.GetExtension(FullPath).TrimStart('.').ToUpperInvariant();
    public string TrackTitle => TagValue(AudioTagField.Title);
    public string Artist => TagValue(AudioTagField.Artist);
    public string Album => TagValue(AudioTagField.Album);
    public string TrackNumber => TagValue(AudioTagField.Track);
    public string Genre => TagValue(AudioTagField.Genre);
    public string Summary => $"{TrackTitle} · {Artist} · {Album}";
    [ObservableProperty] private bool @checked;

    internal void Update(AudioFileTags value)
    {
        Snapshot = value;
        NotifyTagColumns();
    }

    internal void DisplayStagedFields(IReadOnlyList<AudioTagFieldValue> fields)
    {
        stagedFields = fields;
        NotifyTagColumns();
    }

    private void NotifyTagColumns()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(TrackTitle));
        OnPropertyChanged(nameof(Artist));
        OnPropertyChanged(nameof(Album));
        OnPropertyChanged(nameof(TrackNumber));
        OnPropertyChanged(nameof(Genre));
    }

    internal IReadOnlyList<string> TagValues(AudioTagField field) =>
        (stagedFields.FirstOrDefault(tag => tag.Field == field) ?? Snapshot.Fields.FirstOrDefault(tag => tag.Field == field))?.Values ?? [];

    private string TagValue(AudioTagField field) =>
        string.Join(" / ", field == AudioTagField.Genre && japanese ? TagValues(field).Select(GenreNames.ToJapanese) : TagValues(field));
}

public sealed partial class TagEditorField(AudioTagField? key, string name, string label, string initial, string hint, Action changed) : ObservableObject
{
    public AudioTagField? Field => key;
    public string Name => name;
    public string Label => label;
    public string Hint => hint;
    public string Storage => Field is { } credit ? AudioTagEditor.CreditStorage(credit) : "";
    public bool Multiline => AudioTagEditor.IsMultivalued(Field) || Field is AudioTagField.Comment or AudioTagField.Lyrics;
    [ObservableProperty] private string value = initial;
    [ObservableProperty] private bool apply;

    partial void OnValueChanged(string value) => Apply = true;
    partial void OnApplyChanged(bool value) => changed();
}
