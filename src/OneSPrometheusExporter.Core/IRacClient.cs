namespace OneSPrometheusExporter.Core;

public interface IRacClient
{
    ValueTask<string> GetClusterIdAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyDictionary<string, string>> GetInfobaseMapAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<OneSInfobase>> GetInfobasesAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<OneSSession>> GetSessionsAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<OneSConnection>> GetConnectionsAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<OneSProcess>> GetProcessesAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<OneSLicense>> GetLicensesAsync(CancellationToken cancellationToken = default);
}
