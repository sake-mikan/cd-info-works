using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Application.Metadata;

public sealed class MetadataConfirmationService(TimeProvider timeProvider) : IMetadataConfirmationService
{
    public ConfirmedMetadata Confirm(MetadataDraft draft, bool userConfirmed) =>
        ConfirmedMetadata.Confirm(draft, userConfirmed, timeProvider.GetUtcNow());
}
