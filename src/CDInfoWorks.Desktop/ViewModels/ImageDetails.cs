using SkiaSharp;

namespace CDInfoWorks.Desktop.ViewModels;

internal static class ImageDetails
{
    internal static (int Width, int Height) Dimensions(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return default;
        using var input = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(input);
        return codec is null ? default : (codec.Info.Width, codec.Info.Height);
    }

    internal static string Describe(byte[]? bytes)
    {
        var (width, height) = Dimensions(bytes);
        return width > 0 ? $"{width} × {height} px · {bytes!.Length / 1024d:0.#} KB" : "";
    }
}
