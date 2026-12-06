using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Application.Abstractions;

public sealed record MetadataQuery(DiscToc? Toc, string? Barcode, string? CatalogNumber, string? SearchText);
public sealed record ProviderCapabilities(bool TocLookup, bool TextSearch, bool BarcodeLookup, bool CatalogNumberLookup);
public sealed record ProviderDescriptor(string Id, ProviderCapabilities Capabilities);
// Different identifiers/TOC algorithms belong in each provider adapter, never in the UI.
public interface IMetadataProvider
{
    ProviderDescriptor Descriptor { get; }
    Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken);
}
public sealed record FieldComparison(FieldKey Field, IReadOnlyDictionary<Guid, string?> CandidateValues);
public interface IMetadataComparer
{
    IReadOnlyList<FieldComparison> Compare(IReadOnlyList<MetadataCandidate> candidates);
}
public interface IMetadataConfirmationService
{
    ConfirmedMetadata Confirm(MetadataDraft draft, bool userConfirmed);
}
