using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CDInfoWorks.Domain.Discs;

namespace CDInfoWorks.Infrastructure.Metadata;

/// <summary>Provider-specific pure calculations. No network, browser or device operations.</summary>
public static class DiscIdentifiers
{
    public static string MusicBrainz(DiscToc toc)
    {
        ValidateAudioToc(toc);
        var offsets = new int[100];
        offsets[0] = checked(toc.LeadOutLba + 150);
        foreach (var track in toc.Tracks) offsets[track.Number] = checked(track.StartLba + 150);
        var payload = new StringBuilder(804)
            .Append(toc.Tracks[0].Number.ToString("X2", CultureInfo.InvariantCulture))
            .Append(toc.Tracks[^1].Number.ToString("X2", CultureInfo.InvariantCulture));
        foreach (var offset in offsets) payload.Append(offset.ToString("X8", CultureInfo.InvariantCulture));
        return Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(payload.ToString())))
            .Replace('+', '.').Replace('/', '_').Replace('=', '-');
    }

    public static string Freedb(DiscToc toc)
    {
        ValidateAudioToc(toc);
        if (toc.Tracks[0].Number != 1)
            throw new NotSupportedException("freedb calculation currently requires first track 1.");
        var checksum = toc.Tracks.Sum(t => DigitSum((t.StartLba + 150) / 75));
        // Truncate each absolute timestamp before subtracting; not (leadout - first) / 75.
        var seconds = (toc.LeadOutLba + 150) / 75 - (toc.Tracks[0].StartLba + 150) / 75;
        if (seconds > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(toc), "Duration exceeds freedb field size.");
        var id = ((uint)(checksum % 255) << 24) | ((uint)seconds << 8) | (uint)toc.Tracks.Length;
        return id.ToString("x8", CultureInfo.InvariantCulture);
    }

    public static Uri MusicBrainzSubmissionUri(DiscToc toc)
    {
        ValidateAudioToc(toc);
        var values = new[] { toc.Tracks[0].Number, toc.Tracks[^1].Number, checked(toc.LeadOutLba + 150) }
            .Concat(toc.Tracks.Select(t => checked(t.StartLba + 150)));
        var serialized = string.Join("+", values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
        return new Uri("https://musicbrainz.org/cdtoc/attach?toc=" + serialized);
    }

    private static void ValidateAudioToc(DiscToc toc)
    {
        ArgumentNullException.ThrowIfNull(toc);
        if (toc.Tracks.Any(t => t.Kind != TrackKind.Audio))
            throw new NotSupportedException("Mixed/data TOCs need an explicitly verified audio-session projection before identification.");
        if (toc.Tracks.Any(t => t.StartLba < -150) || toc.LeadOutLba > int.MaxValue - 150)
            throw new ArgumentOutOfRangeException(nameof(toc), "TOC cannot be represented as absolute frame offsets.");
    }

    private static int DigitSum(int value)
    {
        var sum = 0;
        for (; value > 0; value /= 10) sum += value % 10;
        return sum;
    }
}
