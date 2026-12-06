using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Ripping;

namespace CDInfoWorks.Application.Abstractions;

public interface ICdDriveService
{
    Task<IReadOnlyList<CdDrive>> DetectAsync(CancellationToken cancellationToken);
    Task<DiscToc> ReadTocAsync(DriveId drive, CancellationToken cancellationToken);
}
public interface ISecureRipper
{
    Task<RipResult> RipAsync(RipRequest request, IProgress<RipProgress>? progress, CancellationToken cancellationToken);
}
public interface IAccurateRipVerifier
{
    Task<AccurateRipResult> VerifyAsync(DiscToc toc, RipResult rip, CancellationToken cancellationToken);
    Task<AccurateRipResult> VerifyChecksumsAsync(DiscToc toc, IReadOnlyList<AccurateRipTrackResult> checksums, CancellationToken cancellationToken);
}
