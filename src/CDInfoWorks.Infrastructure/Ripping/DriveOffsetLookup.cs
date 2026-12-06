using System.Buffers.Binary;
using System.Text;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Ripping;

public sealed class DriveOffsetLookup(HttpClient http, string userAgent)
{
    private readonly Lazy<Task<IReadOnlyDictionary<string, int>>> offsets = new(() => LoadAsync(http, userAgent));

    public async Task<int?> FindAsync(CdDrive drive, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(drive.Model)) return null;
        var key = Normalize($"{drive.Vendor} - {drive.Model}");
        // Exact hardware alias for the verified GP68N. The online table is used for other models.
        if (key is "HL-DT-ST - DVDRAM GP68N" or "LG ELECTRONICS - DVDRAM GP68N" or "- DVDRAM GP68N" ||
            Normalize(drive.Model) == "HL-DT-ST DVDRAM GP68N") return 6;
        var table = await offsets.Value.WaitAsync(token).ConfigureAwait(false);
        return table.TryGetValue(key, out var value) ? value : null;
    }

    private static async Task<IReadOnlyDictionary<string, int>> LoadAsync(HttpClient http, string userAgent)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var request = ApplicationUserAgent.Get(new("https://www.accuraterip.com/accuraterip/DriveOffsets.bin"), userAgent);
            using var response = await http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return Parse(await BoundedResponse.ReadAsync(response.Content, 1024 * 1024, timeout.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        { return new Dictionary<string, int>(); }
    }

    public static IReadOnlyDictionary<string, int> Parse(ReadOnlySpan<byte> bytes)
    {
        const int recordSize = 69;
        if (bytes.Length % recordSize != 0) throw new InvalidDataException("Invalid AccurateRip drive-offset table.");
        var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        while (!bytes.IsEmpty)
        {
            var value = BinaryPrimitives.ReadInt16LittleEndian(bytes);
            var key = Normalize(Encoding.ASCII.GetString(bytes.Slice(2, 33)).TrimEnd('\0', ' '));
            if (key.Length > 0 && value is >= -DriveReadSettings.MaximumOffsetSamples and <= DriveReadSettings.MaximumOffsetSamples &&
                !offsets.TryAdd(key, value) && offsets[key] != value) conflicts.Add(key);
            bytes = bytes[recordSize..];
        }
        foreach (var key in conflicts) offsets.Remove(key);
        return offsets;
    }

    private static string Normalize(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
