using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Displays;

/// <summary>A session holds exclusive ownership from load through save, including across app instances.</summary>
public interface IDisplayRegistryStore
{
    Task<IDisplayRegistrySession> OpenAsync(CancellationToken cancellationToken = default);
}

public interface IDisplayRegistrySession : IAsyncDisposable
{
    IReadOnlyList<KnownDisplay> Displays { get; }
    Task SaveAsync(IReadOnlyList<KnownDisplay> displays, CancellationToken cancellationToken = default);
}

public sealed class DisplayRegistryException(string message, Exception? innerException = null)
    : Exception(message, innerException);
