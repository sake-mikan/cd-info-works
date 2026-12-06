using System.Net.Http.Headers;
using System.Net.Mail;
using CDInfoWorks.Application.Abstractions;

namespace CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

public sealed record MusicBrainzOptions(string Contact, string ApplicationName = "CDInfoWorks", string Version = "0.1.0")
{
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public int MaxRetries { get; init; } = 2;

    public string UserAgent()
    {
        try
        {
            if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(2) || MaxRetries is < 0 or > 3)
                throw new FormatException();
            return $"{new ProductInfoHeaderValue(ApplicationName, Version)} ({NormalizeContact(Contact)})";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        { throw new MetadataProviderException(MetadataProviderError.Configuration); }
    }

    private static string NormalizeContact(string contact)
    {
        // Contact is inserted into an HTTP comment, where parentheses and backslashes are special.
        if (string.IsNullOrWhiteSpace(contact) || contact.Any(c => char.IsControl(c) || c is '(' or ')' or '\\'))
            throw new FormatException();

        var value = contact.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" &&
            string.IsNullOrEmpty(uri.UserInfo))
            return uri.AbsoluteUri;

        if (value.All(c => c is >= '!' and <= '~') && MailAddress.TryCreate(value, out var address) &&
            string.Equals(value, address.Address, StringComparison.Ordinal))
            return address.Address;

        throw new FormatException();
    }
}
