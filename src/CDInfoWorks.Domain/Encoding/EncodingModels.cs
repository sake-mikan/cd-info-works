using System.Collections.Immutable;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Domain.Encoding;

public enum AudioFormat { Flac, Alac, LameMp3, Aac, Wav, Wma, WmaLossless = 8 }

public sealed record AudioEncodingOptions
{
    public static IReadOnlyList<int> Bitrates { get; } = Array.AsReadOnly(new[] { 64, 96, 128, 160, 192, 224, 256, 320 });
    public static AudioEncodingOptions Default { get; } = new();

    public bool Mp3Vbr { get; init; } = true;
    public int Mp3Bitrate { get; init; } = 192;
    public int Mp3Quality { get; init; }
    public bool AacVbr { get; init; }
    public int AacBitrate { get; init; } = 192;
    public int AacQuality { get; init; } = 2;
    public int FlacCompression { get; init; } = 5;
    public int WmaBitrate { get; init; } = 192;

    public bool IsValid() => Bitrates.Contains(Mp3Bitrate) && Bitrates.Contains(AacBitrate) && Bitrates.Contains(WmaBitrate) &&
        Mp3Quality is >= 0 and <= 9 && AacQuality is >= 1 and <= 5 && FlacCompression is >= 0 and <= 12;
}
public sealed record PcmFormat(int SampleRate, int BitsPerSample, int Channels)
{
    public static PcmFormat CdAudio { get; } = new(44100, 16, 2);
}
public sealed record EncoderSettings(AudioFormat Format, ImmutableDictionary<string, string> Options);
public sealed record EncodeRequest(string PcmPath, PcmFormat PcmFormat, int TrackNumber, string OutputPath, EncoderSettings Settings, ConfirmedMetadata Metadata);
public sealed record EncodeResult(string OutputPath, string EncoderName, string EncoderVersion);
