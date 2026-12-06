using System.Text.Json;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Desktop.Settings;

internal sealed record SavedCandidateCheck(string Provider, string Record, bool Checked);
internal sealed record SavedFieldChoice(FieldKey Field, string Value, string? Provider, string? Record);
internal sealed record SavedDiscChoices(SavedCandidateCheck[] Candidates, SavedFieldChoice[] Fields, string? Title = null);
internal sealed record SavedChoiceEntry(string DiscId, string? Title)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? DiscId : $"{Title}  ·  {DiscId}";
}

internal sealed class DiscChoicesStore(string directory)
{
    private const long MaximumBytes = 512 * 1024;
    internal static DiscChoicesStore ForCurrentUser() =>
        new(Path.Combine(DesktopPaths.UserRoot, "disc-choices"));

    internal SavedDiscChoices? Load(string id)
    {
        try
        {
            using var stream = File.OpenRead(PathFor(id));
            return stream.Length <= MaximumBytes ? JsonSerializer.Deserialize<SavedDiscChoices>(stream) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal void Save(string id, SavedDiscChoices choices)
    {
        var path = PathFor(id);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(directory);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(stream, choices);
                if (stream.Length > MaximumBytes) throw new IOException("Disc choices are too large.");
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal IReadOnlyList<SavedChoiceEntry> Entries() => Directory.Exists(directory) ?
        Directory.EnumerateFiles(directory, "*.json")
            .Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Select(id => (Id: id, Choice: Load(id)))
            .Where(entry => entry.Choice is not null)
            .Select(entry => new SavedChoiceEntry(entry.Id, entry.Choice!.Title))
            .OrderBy(entry => entry.Title ?? entry.DiscId, StringComparer.CurrentCultureIgnoreCase).ToArray()
        : [];

    internal void Delete(string id) => File.Delete(PathFor(id));

    private string PathFor(string id)
    {
        if (id.Length is < 12 or > 64 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            throw new IOException("Invalid disc ID.");
        return Path.Combine(directory, id + ".json");
    }
}
