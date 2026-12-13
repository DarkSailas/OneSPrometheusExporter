namespace OneSPrometheusExporter.Core;

public sealed class OneSOptions
{
    public const string SectionName = "OneS";

    /// <summary>
    /// Path to rac.exe or "auto" to detect the latest installed version in standard directories.
    /// </summary>
    public string RacPath { get; set; } = "auto";

    /// <summary>
    /// Host of the 1C RAS service (Remote Administration Server).
    /// </summary>
    public string RasHost { get; set; } = "localhost";

    /// <summary>
    /// Port of the 1C RAS service (default is 1545).
    /// </summary>
    public int RasPort { get; set; } = 1545;

    /// <summary>
    /// Cluster ID (GUID). If empty, auto-discovered via "rac cluster list".
    /// </summary>
    public string ClusterId { get; set; } = string.Empty;

    /// <summary>
    /// 1C Cluster administrator username.
    /// </summary>
    public string ClusterUser { get; set; } = string.Empty;

    /// <summary>
    /// 1C Cluster administrator password.
    /// </summary>
    public string ClusterPassword { get; set; } = string.Empty;

    /// <summary>
    /// Output encoding of rac.exe ("auto", "cp866", "utf-8", "windows-1251"). Default is "auto".
    /// </summary>
    public string Encoding { get; set; } = "auto";

    /// <summary>
    /// Process execution timeout in seconds.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// In-memory cache TTL for rac queries in seconds to avoid re-invoking rac on overlapping scrapes.
    /// </summary>
    public int CacheTtlSeconds { get; set; } = 10;

    /// <summary>
    /// Metric name prefix (e.g. "ones_" or "p1c_").
    /// </summary>
    public string Prefix { get; set; } = "ones_";

    /// <summary>
    /// If true, also exports metrics with original names (session, connect, client_lic, available_performance)
    /// to remain 100% compatible with existing Grafana dashboards from LazarenkoA/prometheus_1C_exporter.
    /// </summary>
    public bool CompatibilityMode { get; set; } = true;
}
