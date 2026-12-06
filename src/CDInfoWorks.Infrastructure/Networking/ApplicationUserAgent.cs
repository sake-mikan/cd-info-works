using System.Net.Http.Headers;

namespace CDInfoWorks.Infrastructure.Networking;

/// <summary>Identifies CD Info Works to services that ask clients to name the application, such as AccurateRip.</summary>
public static class ApplicationUserAgent
{
    public const string ProductName = "CDInfoWorks";
    public const string ContactUrl = "https://cdinfo-master.com/contact/";

    public static string Create(string version) =>
        $"{new ProductInfoHeaderValue(ProductName, version)} ({ContactUrl})";

    public static HttpRequestMessage Get(Uri uri, string userAgent)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd(userAgent);
        return request;
    }
}
