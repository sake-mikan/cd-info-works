using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Output;

namespace CDInfoWorks.Application.Abstractions;

public interface IAudioEncoder
{
    AudioFormat Format { get; }
    Task<EncodeResult> EncodeAsync(EncodeRequest request, CancellationToken cancellationToken);
}
public interface IOutputPathPlanner
{
    // Planning must validate templates, OS names, root containment and collisions before any write.
    Task<OutputPathPlan> PlanAsync(OutputSettings settings, ConfirmedMetadata metadata, int trackNumber,
        AudioFormat format, CancellationToken cancellationToken);
}
public interface IOutputSettingsStore
{
    Task<OutputSettings?> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(OutputSettings settings, CancellationToken cancellationToken);
}
