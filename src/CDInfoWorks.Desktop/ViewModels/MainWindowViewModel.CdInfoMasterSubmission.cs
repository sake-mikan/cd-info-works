using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.CdInfoMaster;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    public string CdInfoMasterSubmitLabel => Text("CdInfoMasterSubmitMenu");
    internal CdInfoMasterProvider? CdInfoMasterSite => cdInfoMasterProvider as CdInfoMasterProvider;
    internal DiscToc? CdInfoMasterSubmissionToc => IsIdle && CdInfoMasterSubmission.CanSubmit(toc) ? toc : null;

    /// <summary>The CD Info Master album this disc was found as, used as the target of a correction.</summary>
    internal string? CdInfoMasterTargetId => Candidates
        .Where(row => row.Candidate.Source.ProviderId == MetadataProviderIds.CdInfoMaster &&
            row.Candidate.MatchKind == MetadataMatchKind.ExactDiscId)
        .Select(row => row.Candidate.Source.RecordId).Distinct().Take(2).ToArray() is [var only] ? only : null;

    internal SubmissionEvidence CurrentSubmissionEvidence() => verification switch
    {
        { Status: VerificationStatus.Match } result => new("match", result.Tracks
            .Where(track => track.Status == VerificationStatus.Match && track.Confidence is not null)
            .Select(track => track.Confidence).DefaultIfEmpty(null).Min()),
        { Status: VerificationStatus.Mismatch } => new("mismatch", null),
        { Status: VerificationStatus.NotFound } => new("not_found", null),
        _ => SubmissionEvidence.NotChecked
    };
}
