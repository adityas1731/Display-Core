using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Presentation;

/// <summary>One in-flight inspector load per selection; stale completions cannot replace it.</summary>
public sealed class DisplaySettingsLoadState
{
    public DisplayIdentity? Identity { get; private set; }
    public int Version { get; private set; }
    public bool IsLoading { get; private set; }

    public int? TryBegin(DisplayIdentity identity)
    {
        if (IsLoading && Identity == identity) return null;
        Identity = identity;
        IsLoading = true;
        return ++Version;
    }

    public bool IsCurrent(DisplayIdentity identity, int version) =>
        Identity == identity && Version == version;

    public void Complete(int version)
    {
        if (Version == version) IsLoading = false;
    }

    public void Invalidate()
    {
        Version++;
        Identity = null;
        IsLoading = false;
    }
}
