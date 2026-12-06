using System.Collections.Immutable;
using CDInfoWorks.Application.Metadata;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Tests;

public sealed class MetadataConfirmationTests
{
    private static readonly FieldKey Title = new(MetadataField.AlbumTitle);
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 0, 0, 0, TimeSpan.Zero);
    private static MetadataCandidate Candidate(string title) => new(Guid.NewGuid(),
        new(MetadataProviderIds.MusicBrainz, "release-id", null, Now),
        ImmutableDictionary<FieldKey, string>.Empty.Add(Title, title));
    private static MetadataDraft Draft(MetadataCandidate source, FieldSelection selection) =>
        new([source], ImmutableDictionary<FieldKey, FieldSelection>.Empty.Add(Title, selection));
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    [Fact]
    public void DuplicateCandidateIdsAreRejected()
    {
        var source = Candidate("Album");
        var draft = Draft(source, new("Album", ValueOrigin.Provider, source.Id)) with { Candidates = [source, source] };
        Assert.Throws<ArgumentException>(() => ConfirmedMetadata.Confirm(draft, true, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingProviderIdentityIsRejected(string providerId)
    {
        var original = Candidate("Album");
        var source = original with { Source = original.Source with { ProviderId = providerId } };
        Assert.Throws<ArgumentException>(() => ConfirmedMetadata.Confirm(
            Draft(source, new("Album", ValueOrigin.Provider, source.Id)), true, Now));
    }

    [Fact]
    public void UserOnlyMetadataCanBeExplicitlyConfirmed()
    {
        var draft = new MetadataDraft([], ImmutableDictionary<FieldKey, FieldSelection>.Empty
            .Add(Title, new("My album", ValueOrigin.User, null)));
        var result = ConfirmedMetadata.Confirm(draft, true, Now);
        Assert.Empty(result.Candidates);
        Assert.Equal("My album", result.Fields[Title].Value);
    }

    [Fact]
    public void CannotConfirmWithoutUserConsent()
    {
        var source = Candidate("Album");
        Assert.Throws<InvalidOperationException>(() =>
            new MetadataConfirmationService(new Clock()).Confirm(Draft(source, new("Album", ValueOrigin.Provider, source.Id)), false));
    }

    [Fact]
    public void ConfirmationPreservesSourceAndChosenValueWithoutMerging()
    {
        var first = Candidate("作品A");
        var second = Candidate("Album B");
        var draft = new MetadataDraft([first, second],
            ImmutableDictionary<FieldKey, FieldSelection>.Empty.Add(Title, new("作品A", ValueOrigin.Provider, first.Id)));
        var result = new MetadataConfirmationService(new Clock()).Confirm(draft, true);
        Assert.Equal(Now, result.ConfirmedAt);
        Assert.Equal(2, result.Candidates.Length);
        Assert.Single(result.Fields);
        Assert.Equal(first.Id, result.Fields[Title].CandidateId);
        Assert.Equal("作品A", result.Fields[Title].Value);
        Assert.Equal("Album B", result.Candidates[1].Fields[Title]);
    }

    [Fact]
    public void ChangedProviderValueCannotClaimOriginalProvenance()
    {
        var source = Candidate("Original");
        Assert.Throws<ArgumentException>(() => ConfirmedMetadata.Confirm(
            Draft(source, new("Edited", ValueOrigin.Provider, source.Id)), true, Now));
    }

    [Fact]
    public void UnknownCandidateIsRejected()
    {
        var source = Candidate("Original");
        Assert.Throws<ArgumentException>(() => ConfirmedMetadata.Confirm(
            Draft(source, new("Original", ValueOrigin.Provider, Guid.NewGuid())), true, Now));
    }

    [Fact]
    public void ExplicitUserEditHasSeparateOrigin()
    {
        var source = Candidate("Original");
        var result = ConfirmedMetadata.Confirm(Draft(source, new("Edited", ValueOrigin.User, null)), true, Now);
        Assert.Equal(ValueOrigin.User, result.Fields[Title].Origin);
        Assert.Null(result.Fields[Title].CandidateId);
        Assert.Equal("Original", result.Candidates[0].Fields[Title]);
    }

    [Fact]
    public void UserValueCannotClaimProviderCandidate()
    {
        var source = Candidate("Original");
        Assert.Throws<ArgumentException>(() => ConfirmedMetadata.Confirm(
            Draft(source, new("Edited", ValueOrigin.User, source.Id)), true, Now));
    }

    [Fact]
    public void TrackFieldRequiresTrackNumber()
    {
        var draft = new MetadataDraft([], ImmutableDictionary<FieldKey, FieldSelection>.Empty
            .Add(new(MetadataField.TrackTitle), new("Song", ValueOrigin.User, null)));
        Assert.Throws<ArgumentException>(() => ConfirmedMetadata.Confirm(draft, true, Now));
    }

    [Fact]
    public void EmptySelectionsAreRejected() =>
        Assert.Throws<ArgumentException>(() => ConfirmedMetadata.Confirm(new([], ImmutableDictionary<FieldKey, FieldSelection>.Empty), true, Now));
}
