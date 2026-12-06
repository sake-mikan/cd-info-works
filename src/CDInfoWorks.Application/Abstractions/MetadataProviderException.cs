namespace CDInfoWorks.Application.Abstractions;

public enum MetadataProviderError { Configuration, Network, Timeout, RateLimited, Http, InvalidResponse }

// Safe diagnostic category: never expose response bodies, contact information or request headers.
public sealed class MetadataProviderException(MetadataProviderError error, int? statusCode = null)
    : Exception($"Metadata provider: {error}")
{
    public MetadataProviderError Error { get; } = error;
    public int? StatusCode { get; } = statusCode;
}
