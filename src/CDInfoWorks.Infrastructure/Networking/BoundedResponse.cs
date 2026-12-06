namespace CDInfoWorks.Infrastructure.Networking;

internal static class BoundedResponse
{
    public static async Task<byte[]> ReadAsync(HttpContent content, int maximum, CancellationToken token)
    {
        if (content.Headers.ContentLength > maximum) throw new InvalidDataException("Response is too large.");
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > maximum) throw new InvalidDataException("Response is too large.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
