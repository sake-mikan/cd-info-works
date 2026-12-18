using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Tests;

public sealed class MusicBrainzSubmissionTests
{
    private static DiscToc Published()
    {
        var bytes = WindowsTocParserTests.PublishedToc();
        return WindowsTocParser.Parse(bytes, bytes.Length);
    }

    [Fact]
    public void TocMatchesAttachUrlAndServerDiscIdCalculation()
    {
        var toc = Published();
        var text = MusicBrainzSubmission.Toc(toc);
        Assert.Equal("1 6 95462 150 15363 32314 46592 63414 80489", text);
        Assert.Equal(DiscIdentifiers.MusicBrainzSubmissionUri(toc), MusicBrainzSubmission.AttachUri(toc));
        // The same steps as MusicBrainz::Server::Entity::CDTOC->new_from_toc on the server.
        var parts = text.Split(' ').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        var message = new StringBuilder().Append(parts[0].ToString("X2")).Append(parts[1].ToString("X2")).Append(parts[2].ToString("X8"));
        for (var track = 1; track <= 99; track++) message.Append((track <= parts[1] ? parts[2 + track] : 0).ToString("X8"));
        var id = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(message.ToString()))).Replace('+', '.').Replace('/', '_').Replace('=', '-');
        Assert.Equal(DiscIdentifiers.MusicBrainz(toc), id);
    }

    [Fact]
    public void RejectsTocsMusicBrainzCannotAccept()
    {
        Assert.False(MusicBrainzSubmission.CanSubmit(null));
        Assert.False(MusicBrainzSubmission.CanSubmit(new DiscToc([new(2, 0, TrackKind.Audio, false)], 1000)));
        var enhanced = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 5000, TrackKind.Data, false)], 9000);
        Assert.False(MusicBrainzSubmission.CanSubmit(enhanced));
        Assert.Throws<NotSupportedException>(() => MusicBrainzSubmission.Toc(enhanced));
        Assert.True(MusicBrainzSubmission.CanSubmit(Published()));
    }

    [Fact]
    public void SeedsReleaseEditorFieldsFromReviewedValues()
    {
        var toc = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 7500, TrackKind.Audio, false)], 16500);
        var values = new Dictionary<FieldKey, string>
        {
            [new(MetadataField.AlbumTitle)] = "  アルバム\u0007 ",
            [new(MetadataField.AlbumArtist)] = "歌手",
            [new(MetadataField.Barcode)] = "4988000000000",
            [new(MetadataField.Label)] = "レーベル",
            [new(MetadataField.CatalogNumber)] = "ABCD-1234",
            [new(MetadataField.ReleaseDate)] = "2024-05-01",
            [new(MetadataField.ReleaseCountry)] = "Japan",
            [new(MetadataField.TrackTitle, 1)] = "一曲目",
            [new(MetadataField.TrackArtist, 1)] = "歌手",
            [new(MetadataField.TrackTitle, 2)] = "二曲目",
            [new(MetadataField.TrackArtist, 2)] = "ゲスト"
        };
        var fields = MusicBrainzSubmission.SeedFields(toc, values, "CD Info Works 1.2.0").ToDictionary(pair => pair.Key, pair => pair.Value);

        Assert.Equal("アルバム", fields["name"]);
        Assert.Equal("歌手", fields["artist_credit.names.0.name"]);
        Assert.Equal("4988000000000", fields["barcode"]);
        Assert.Equal("レーベル", fields["labels.0.name"]);
        Assert.Equal("ABCD-1234", fields["labels.0.catalog_number"]);
        Assert.Equal(("2024", "5", "1"), (fields["events.0.date.year"], fields["events.0.date.month"], fields["events.0.date.day"]));
        Assert.False(fields.ContainsKey("events.0.country")); // Only ISO codes are seeded.
        Assert.Equal("CD", fields["mediums.0.format"]);
        Assert.Equal("1 2 16650 150 7650", fields["mediums.0.toc"]);
        Assert.Equal("一曲目", fields["mediums.0.track.0.name"]);
        Assert.False(fields.ContainsKey("mediums.0.track.0.artist_credit.names.0.name"));
        Assert.Equal("ゲスト", fields["mediums.0.track.1.artist_credit.names.0.name"]);
        Assert.Contains("CD Info Works 1.2.0", fields["edit_note"]);
    }

    [Fact]
    public void SkipsInvalidOptionalValues()
    {
        var toc = new DiscToc([new(1, 0, TrackKind.Audio, false)], 16500);
        var values = new Dictionary<FieldKey, string>
        {
            [new(MetadataField.Barcode)] = "12-34",
            [new(MetadataField.ReleaseDate)] = "2023-02-30",
            [new(MetadataField.ReleaseYear)] = "2023",
            [new(MetadataField.ReleaseCountry)] = "JP"
        };
        var fields = MusicBrainzSubmission.SeedFields(toc, values, "test").ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.False(fields.ContainsKey("barcode"));
        Assert.False(fields.ContainsKey("name"));
        Assert.Equal("2023", fields["events.0.date.year"]);
        Assert.False(fields.ContainsKey("events.0.date.month"));
        Assert.Equal("JP", fields["events.0.country"]);
        Assert.Equal("1", fields["mediums.0.track.0.number"]);
    }

    [Fact]
    public void SeedPageEscapesValuesAndOnlyPostsToMusicBrainz()
    {
        var page = MusicBrainzSubmission.SeedPage([new("name", "\"><script>alert(1)</script>&")], "T<", "M&", "B\"");
        Assert.DoesNotContain("<script>alert", page);
        Assert.Contains("value=\"&quot;&gt;&lt;script&gt;alert(1)&lt;/script&gt;&amp;\"", page);
        Assert.Contains("action=\"https://musicbrainz.org/release/add\" method=\"post\"", page);
        Assert.Contains("form-action https://musicbrainz.org", page);
        Assert.Contains("<title>T&lt;</title>", page);
    }
}
