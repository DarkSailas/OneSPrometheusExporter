using System.Diagnostics;
using Microsoft.Extensions.Options;
using OneSPrometheusExporter.Core;
using Prometheus;

namespace OneSPrometheusExporter.Metrics;

public sealed class OneSMetricsCollector
{
    private readonly IRacClient _racClient;
    private readonly OneSOptions _options;
    private readonly ExportersOptions _exporters;
    private readonly ILogger<OneSMetricsCollector> _logger;

    // Core exporters
    private readonly Gauge _upGauge;
    private readonly Gauge _scrapeDurationGauge;

    // 1. client_lic
    private readonly Gauge? _licensesGauge;
    private readonly Gauge? _compatLicensesGauge;

    // 2. available_performance
    private readonly Gauge? _processAvailablePerformanceGauge;
    private readonly Gauge? _compatAvailablePerformanceGauge;

    // 3. session
    private readonly Gauge? _sessionsGauge;
    private readonly Gauge? _compatSessionsGauge;

    // 4. connect
    private readonly Gauge? _connectionsGauge;
    private readonly Gauge? _compatConnectionsGauge;

    // 5. processes
    private readonly Gauge? _processAvgCallTimeGauge;
    private readonly Gauge? _processAvgDbCallTimeGauge;
    private readonly Gauge? _processAvgLockCallTimeGauge;
    private readonly Gauge? _processAvgServerCallTimeGauge;
    private readonly Gauge? _osProcessMemoryGauge;
    private readonly Gauge? _osProcessThreadsGauge;
    private readonly Gauge? _compatProcessesGauge;

    // 6. sessions_data
    private readonly Gauge? _sessionsDataGauge;
    private readonly Gauge? _compatSessionsDataGauge;

    // 7. shedule_job
    private readonly Gauge? _scheduleJobGauge;
    private readonly Gauge? _compatScheduleJobGauge;
    private readonly Gauge? _compatScheduleJobAltGauge;
    private readonly Gauge? _compatConnectionsSumGauge;

    // 8. cpu
    private readonly Gauge? _cpuGauge;
    private readonly Gauge? _compatCpuGauge;

    // 9. disk
    private readonly Gauge? _diskTotalGauge;
    private readonly Gauge? _diskFreeGauge;
    private readonly Gauge? _diskUsedPercentGauge;
    private readonly Gauge? _compatDiskGauge;

    // Track active label combinations to clean up stale series
    private readonly HashSet<string[]> _activeSessionLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeConnectionLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeLicenseLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeProcessLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeCompatProcessLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeOsProcessLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeSessionsDataLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeScheduleJobLabels = new(StringArrayComparer.Instance);
    private readonly HashSet<string[]> _activeDiskLabels = new(StringArrayComparer.Instance);

    private readonly SemaphoreSlim _collectLock = new(1, 1);

    public OneSMetricsCollector(
        IRacClient racClient,
        IOptions<OneSOptions> options,
        IOptions<ExportersOptions> exportersOptions,
        ILogger<OneSMetricsCollector> logger)
    {
        _racClient = racClient;
        _options = options.Value;
        _exporters = exportersOptions.Value;
        _logger = logger;

        var p = string.IsNullOrWhiteSpace(_options.Prefix) ? "ones_" : _options.Prefix;
        var compat = _options.CompatibilityMode;

        _upGauge = Prometheus.Metrics.CreateGauge(
            $"{p}up",
            "Indicates whether 1C RAS and cluster are reachable (1 for success, 0 for failure)");

        _scrapeDurationGauge = Prometheus.Metrics.CreateGauge(
            $"{p}scrape_duration_seconds",
            "Duration of the 1C metrics scrape from rac in seconds");

        // 1. client_lic
        if (_exporters.ClientLic)
        {
            _licensesGauge = Prometheus.Metrics.CreateGauge(
                $"{p}client_licenses",
                "Number of client licenses used in 1C cluster",
                new GaugeConfiguration { LabelNames = ["cluster_host", "license_type", "rmngr_address"] });

            if (compat)
            {
                _compatLicensesGauge = Prometheus.Metrics.CreateGauge(
                    "client_lic",
                    "Number of client licenses (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["cluster_host", "licSRV"] });
            }
        }

        // 2. available_performance
        if (_exporters.AvailablePerformance)
        {
            _processAvailablePerformanceGauge = Prometheus.Metrics.CreateGauge(
                $"{p}process_available_performance",
                "Available performance capacity score of 1C working process (rphost) for cluster load balancing (0-100+)",
                new GaugeConfiguration { LabelNames = ["cluster_host", "pid", "type"] });

            if (compat)
            {
                _compatAvailablePerformanceGauge = Prometheus.Metrics.CreateGauge(
                    "available_performance",
                    "Available performance capacity (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["cluster_host", "pid", "type"] });
            }
        }

        // 3. session
        if (_exporters.Session)
        {
            _sessionsGauge = Prometheus.Metrics.CreateGauge(
                $"{p}sessions",
                "Number of active 1C sessions",
                new GaugeConfiguration { LabelNames = ["cluster_host", "base", "app_id"] });

            if (compat)
            {
                _compatSessionsGauge = Prometheus.Metrics.CreateGauge(
                    "session",
                    "Number of active 1C sessions (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["cluster_host", "base", "app_id"] });
            }
        }

        // 4. connect
        if (_exporters.Connect)
        {
            _connectionsGauge = Prometheus.Metrics.CreateGauge(
                $"{p}connections",
                "Number of active 1C cluster connections",
                new GaugeConfiguration { LabelNames = ["cluster_host", "base"] });

            if (compat)
            {
                _compatConnectionsGauge = Prometheus.Metrics.CreateGauge(
                    "connect",
                    "Number of active 1C connections (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["cluster_host", "base"] });

                _compatConnectionsSumGauge = Prometheus.Metrics.CreateGauge(
                    "connect_sum",
                    "Number of active 1C connections (compatibility mode summary alias)",
                    new GaugeConfiguration { LabelNames = ["cluster_host", "base"] });
            }
        }

        // 5. processes
        if (_exporters.Processes)
        {
            _processAvgCallTimeGauge = Prometheus.Metrics.CreateGauge(
                $"{p}process_avg_call_time_seconds",
                "Average duration of client call servicing in 1C working process (rphost) in seconds",
                new GaugeConfiguration { LabelNames = ["cluster_host", "pid", "type"] });

            _processAvgDbCallTimeGauge = Prometheus.Metrics.CreateGauge(
                $"{p}process_avg_db_call_time_seconds",
                "Average duration of database queries execution (DBMS latency) in 1C working process (rphost) in seconds",
                new GaugeConfiguration { LabelNames = ["cluster_host", "pid", "type"] });

            _processAvgLockCallTimeGauge = Prometheus.Metrics.CreateGauge(
                $"{p}process_avg_lock_call_time_seconds",
                "Average duration of lock manager acquisitions in 1C working process (rphost) in seconds",
                new GaugeConfiguration { LabelNames = ["cluster_host", "pid", "type"] });

            _processAvgServerCallTimeGauge = Prometheus.Metrics.CreateGauge(
                $"{p}process_avg_server_call_time_seconds",
                "Average duration of server-side 1C business logic execution (excluding DBMS and lock waits) in seconds",
                new GaugeConfiguration { LabelNames = ["cluster_host", "pid", "type"] });

            _osProcessMemoryGauge = Prometheus.Metrics.CreateGauge(
                $"{p}process_memory_bytes",
                "OS working set memory for 1C processes (rphost, ragent, rmngr)",
                new GaugeConfiguration { LabelNames = ["host", "pid", "proc_name"] });

            _osProcessThreadsGauge = Prometheus.Metrics.CreateGauge(
                $"{p}process_threads_count",
                "Thread count for 1C processes",
                new GaugeConfiguration { LabelNames = ["host", "pid", "proc_name"] });

            if (compat)
            {
                _compatProcessesGauge = Prometheus.Metrics.CreateGauge(
                    "processes",
                    "Metrics of 1C processes (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["host", "pid", "procName", "metrics"] });
            }
        }

        // 6. sessions_data
        if (_exporters.SessionsData)
        {
            _sessionsDataGauge = Prometheus.Metrics.CreateGauge(
                $"{p}sessions_data",
                "Detailed 1C session metrics from cluster console",
                new GaugeConfiguration { LabelNames = ["cluster_host", "base", "user", "id", "datatype", "appid"] });

            if (compat)
            {
                _compatSessionsDataGauge = Prometheus.Metrics.CreateGauge(
                    "sessions_data",
                    "Detailed 1C session metrics (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["cluster_host", "base", "user", "id", "datatype", "appid"] });
            }
        }

        // 7. shedule_job
        if (_exporters.ScheduleJob)
        {
            _scheduleJobGauge = Prometheus.Metrics.CreateGauge(
                $"{p}scheduled_jobs_denied",
                "Scheduled jobs lock status (1 = denied/blocked, 0 = active)",
                new GaugeConfiguration { LabelNames = ["cluster_host", "base"] });

            if (compat)
            {
                _compatScheduleJobGauge = Prometheus.Metrics.CreateGauge(
                    "shedule_job",
                    "Scheduled jobs lock status (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["base"] });

                _compatScheduleJobAltGauge = Prometheus.Metrics.CreateGauge(
                    "schedule_job",
                    "Scheduled jobs lock status (compatibility mode with correct spelling)",
                    new GaugeConfiguration { LabelNames = ["base"] });
            }
        }

        // 8. cpu
        if (_exporters.Cpu)
        {
            _cpuGauge = Prometheus.Metrics.CreateGauge(
                $"{p}cpu_utilization_percent",
                "Total CPU utilization percentage of the host",
                new GaugeConfiguration { LabelNames = ["host"] });

            if (compat)
            {
                _compatCpuGauge = Prometheus.Metrics.CreateGauge(
                    "cpu",
                    "CPU utilization percentage (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["host"] });
            }
        }

        // 9. disk
        if (_exporters.Disk)
        {
            _diskTotalGauge = Prometheus.Metrics.CreateGauge(
                $"{p}disk_total_bytes",
                "Total disk space in bytes",
                new GaugeConfiguration { LabelNames = ["host", "device"] });

            _diskFreeGauge = Prometheus.Metrics.CreateGauge(
                $"{p}disk_free_bytes",
                "Free disk space in bytes",
                new GaugeConfiguration { LabelNames = ["host", "device"] });

            _diskUsedPercentGauge = Prometheus.Metrics.CreateGauge(
                $"{p}disk_used_percent",
                "Used disk space percentage",
                new GaugeConfiguration { LabelNames = ["host", "device"] });

            if (compat)
            {
                _compatDiskGauge = Prometheus.Metrics.CreateGauge(
                    "disk",
                    "Disk metrics (compatibility mode)",
                    new GaugeConfiguration { LabelNames = ["host", "device", "metric"] });
            }
        }
    }

    public async Task UpdateMetricsAsync(CancellationToken cancellationToken = default)
    {
        if (!await _collectLock.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning("Scrape collection skipped due to lock contention.");
            return;
        }

        var sw = Stopwatch.StartNew();
        var hostName = Environment.MachineName;
        var clusterHost = !string.IsNullOrWhiteSpace(_options.RasHost) &&
                          !_options.RasHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
                          !_options.RasHost.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            ? _options.RasHost
            : hostName;
        try
        {
            var infobasesTask = _racClient.GetInfobasesAsync(cancellationToken).AsTask();
            var sessionsTask = (_exporters.Session || _exporters.SessionsData)
                ? _racClient.GetSessionsAsync(cancellationToken).AsTask()
                : Task.FromResult<IReadOnlyList<OneSSession>>([]);
            var connectionsTask = _exporters.Connect
                ? _racClient.GetConnectionsAsync(cancellationToken).AsTask()
                : Task.FromResult<IReadOnlyList<OneSConnection>>([]);
            var processesTask = _exporters.AvailablePerformance || _exporters.Processes
                ? _racClient.GetProcessesAsync(cancellationToken).AsTask()
                : Task.FromResult<IReadOnlyList<OneSProcess>>([]);
            var licensesTask = _exporters.ClientLic
                ? _racClient.GetLicensesAsync(cancellationToken).AsTask()
                : Task.FromResult<IReadOnlyList<OneSLicense>>([]);

            await Task.WhenAll(infobasesTask, sessionsTask, connectionsTask, processesTask, licensesTask).ConfigureAwait(false);

            var infobases = await infobasesTask;
            var sessions = await sessionsTask;
            var connections = await connectionsTask;
            var processes = await processesTask;
            var licenses = await licensesTask;

            var infobaseMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ib in infobases)
            {
                infobaseMap[ib.Id] = !string.IsNullOrEmpty(ib.Name) ? ib.Name : ib.Id;
            }

            // 1. Update Sessions
            if (_exporters.Session && _sessionsGauge != null)
            {
                var currentSessionCounts = new Dictionary<(string Host, string Base, string AppId), int>();
                foreach (var s in sessions)
                {
                    var baseName = infobaseMap.GetValueOrDefault(s.InfobaseId, s.InfobaseId);
                    var key = (clusterHost, baseName, s.AppId);
                    currentSessionCounts[key] = currentSessionCounts.GetValueOrDefault(key) + 1;
                }

                var newSessionLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                foreach (var (key, count) in currentSessionCounts)
                {
                    string[] labels = [key.Host, key.Base, key.AppId];
                    _sessionsGauge.WithLabels(labels).Set(count);
                    _compatSessionsGauge?.WithLabels(labels).Set(count);
                    newSessionLabels.Add(labels);
                }
                RemoveStaleLabels(_sessionsGauge, _activeSessionLabels, newSessionLabels);
                if (_compatSessionsGauge != null) RemoveStaleLabels(_compatSessionsGauge, _activeSessionLabels, newSessionLabels);
                _activeSessionLabels.Clear();
                _activeSessionLabels.UnionWith(newSessionLabels);
            }

            // 2. Update Connections
            if (_exporters.Connect && _connectionsGauge != null)
            {
                var currentConnectionCounts = new Dictionary<(string Host, string Base), int>();
                foreach (var c in connections)
                {
                    var baseName = infobaseMap.GetValueOrDefault(c.InfobaseId, c.InfobaseId);
                    var key = (clusterHost, baseName);
                    currentConnectionCounts[key] = currentConnectionCounts.GetValueOrDefault(key) + 1;
                }

                var newConnectionLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                foreach (var (key, count) in currentConnectionCounts)
                {
                    string[] labels = [key.Host, key.Base];
                    _connectionsGauge.WithLabels(labels).Set(count);
                    _compatConnectionsGauge?.WithLabels(labels).Set(count);
                    _compatConnectionsSumGauge?.WithLabels(labels).Set(count);
                    newConnectionLabels.Add(labels);
                }
                RemoveStaleLabels(_connectionsGauge, _activeConnectionLabels, newConnectionLabels);
                if (_compatConnectionsGauge != null) RemoveStaleLabels(_compatConnectionsGauge, _activeConnectionLabels, newConnectionLabels);
                _activeConnectionLabels.Clear();
                _activeConnectionLabels.UnionWith(newConnectionLabels);
            }

            // 3. Update Licenses
            if (_exporters.ClientLic && _licensesGauge != null)
            {
                var currentLicenseCounts = new Dictionary<(string Host, string LicenseType, string Rmngr), int>();
                foreach (var lic in licenses)
                {
                    var key = (clusterHost, lic.LicenseType, lic.RmngrAddress);
                    currentLicenseCounts[key] = currentLicenseCounts.GetValueOrDefault(key) + 1;
                }

                var newLicenseLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                foreach (var (key, count) in currentLicenseCounts)
                {
                    string[] labels = [key.Host, key.LicenseType, key.Rmngr];
                    _licensesGauge.WithLabels(labels).Set(count);
                    var licSrv = !string.IsNullOrWhiteSpace(key.Rmngr) ? key.Rmngr : key.LicenseType;
                    _compatLicensesGauge?.WithLabels([key.Host, licSrv]).Set(count);
                    newLicenseLabels.Add(labels);
                }
                RemoveStaleLabels(_licensesGauge, _activeLicenseLabels, newLicenseLabels);
                if (_compatLicensesGauge != null) RemoveStaleLabels(_compatLicensesGauge, _activeLicenseLabels, newLicenseLabels);
                _activeLicenseLabels.Clear();
                _activeLicenseLabels.UnionWith(newLicenseLabels);
            }

            // 4. Update Available Performance & Processes
            if (_exporters.AvailablePerformance && _processAvailablePerformanceGauge != null)
            {
                var newProcessLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                var newCompatProcessLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                foreach (var p in processes)
                {
                    var procHost = !string.IsNullOrWhiteSpace(p.Host) && !p.Host.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                        ? p.Host
                        : clusterHost;
                    string pidStr = p.Pid.ToString();
                    string[] labels = [procHost, pidStr, "rphost"];
                    _processAvailablePerformanceGauge.WithLabels(labels).Set(p.AvailablePerformance);

                    if (_compatAvailablePerformanceGauge != null)
                    {
                        _compatAvailablePerformanceGauge.WithLabels(labels).Set(p.AvailablePerformance);
                        newCompatProcessLabels.Add(labels);
                    }

                    if (_exporters.Processes)
                    {
                        _processAvgCallTimeGauge?.WithLabels(labels).Set(p.AvgCallTime / 1000.0);
                        _processAvgDbCallTimeGauge?.WithLabels(labels).Set(p.AvgDbCallTime / 1000.0);
                        _processAvgLockCallTimeGauge?.WithLabels(labels).Set(p.AvgLockCallTime / 1000.0);
                        _processAvgServerCallTimeGauge?.WithLabels(labels).Set(Math.Max(0.0, p.AvgServerCallTime) / 1000.0);
                    }
                    newProcessLabels.Add(labels);
                }
                RemoveStaleLabels(_processAvailablePerformanceGauge, _activeProcessLabels, newProcessLabels);
                if (_processAvgCallTimeGauge != null) RemoveStaleLabels(_processAvgCallTimeGauge, _activeProcessLabels, newProcessLabels);
                if (_processAvgDbCallTimeGauge != null) RemoveStaleLabels(_processAvgDbCallTimeGauge, _activeProcessLabels, newProcessLabels);
                if (_processAvgLockCallTimeGauge != null) RemoveStaleLabels(_processAvgLockCallTimeGauge, _activeProcessLabels, newProcessLabels);
                if (_processAvgServerCallTimeGauge != null) RemoveStaleLabels(_processAvgServerCallTimeGauge, _activeProcessLabels, newProcessLabels);

                if (_compatAvailablePerformanceGauge != null)
                {
                    RemoveStaleLabels(_compatAvailablePerformanceGauge, _activeCompatProcessLabels, newCompatProcessLabels);
                    _activeCompatProcessLabels.Clear();
                    _activeCompatProcessLabels.UnionWith(newCompatProcessLabels);
                }

                _activeProcessLabels.Clear();
                _activeProcessLabels.UnionWith(newProcessLabels);
            }

            // 5. Update OS Process Metrics (rphost, ragent, rmngr)
            if (_exporters.Processes && _osProcessMemoryGauge != null)
            {
                var osProcesses = SystemHardwareCollector.GetOneSProcesses();
                var newOsProcLabels = new HashSet<string[]>(StringArrayComparer.Instance);

                foreach (var proc in osProcesses)
                {
                    string[] memLabels = [hostName, proc.Pid.ToString(), proc.ProcessName];
                    _osProcessMemoryGauge.WithLabels(memLabels).Set(proc.WorkingSetBytes);
                    _osProcessThreadsGauge?.WithLabels(memLabels).Set(proc.ThreadCount);
                    newOsProcLabels.Add(memLabels);

                    if (_compatProcessesGauge != null)
                    {
                        _compatProcessesGauge.WithLabels([hostName, proc.Pid.ToString(), proc.ProcessName, "memory"]).Set(proc.WorkingSetBytes);
                        _compatProcessesGauge.WithLabels([hostName, proc.Pid.ToString(), proc.ProcessName, "threads"]).Set(proc.ThreadCount);
                    }
                }

                // If exporter is running on a remote monitoring node, estimate rphost memory from active session cluster memory
                if (osProcesses.Count == 0 && processes.Count > 0)
                {
                    var sessionMemMap = sessions
                        .Where(s => !string.IsNullOrEmpty(s.ProcessId))
                        .GroupBy(s => s.ProcessId)
                        .ToDictionary(
                            g => g.Key,
                            g => g.Sum(s => s.MemoryCurrent > 0 ? s.MemoryCurrent : s.MemoryTotal),
                            StringComparer.OrdinalIgnoreCase
                        );

                    foreach (var proc in processes)
                    {
                        var memBytes = sessionMemMap.GetValueOrDefault(proc.Id, 0L);
                        var procHost = !string.IsNullOrWhiteSpace(proc.Host) && !proc.Host.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                            ? proc.Host
                            : clusterHost;
                        string[] memLabels = [procHost, proc.Pid.ToString(), "rphost"];
                        _osProcessMemoryGauge.WithLabels(memLabels).Set(memBytes);
                        newOsProcLabels.Add(memLabels);

                        if (_compatProcessesGauge != null)
                        {
                            _compatProcessesGauge.WithLabels([procHost, proc.Pid.ToString(), "rphost", "memory"]).Set(memBytes);
                        }
                    }
                }

                RemoveStaleLabels(_osProcessMemoryGauge, _activeOsProcessLabels, newOsProcLabels);
                _activeOsProcessLabels.Clear();
                _activeOsProcessLabels.UnionWith(newOsProcLabels);
            }

            // 6. Update Sessions Data
            if (_exporters.SessionsData && _sessionsDataGauge != null)
            {
                var newSessionsDataLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                foreach (var s in sessions)
                {
                    var baseName = infobaseMap.GetValueOrDefault(s.InfobaseId, s.InfobaseId);
                    var userName = string.IsNullOrEmpty(s.UserName) ? "unknown" : s.UserName;

                    void SetMetric(string datatype, double value)
                    {
                        string[] labels = [clusterHost, baseName, userName, s.Id, datatype, s.AppId];
                        _sessionsDataGauge.WithLabels(labels).Set(value);
                        _compatSessionsDataGauge?.WithLabels(labels).Set(value);
                        newSessionsDataLabels.Add(labels);
                    }

                    SetMetric("callsall", s.CallsAll);
                    SetMetric("memorytotal", s.MemoryTotal);
                    SetMetric("memorycurrent", s.MemoryCurrent);
                    SetMetric("readcurrent", s.ReadCurrent);
                    SetMetric("readtotal", s.ReadTotal);
                    SetMetric("writecurrent", s.WriteCurrent);
                    SetMetric("writetotal", s.WriteTotal);
                    SetMetric("durationcurrent", s.DurationCurrent);
                    SetMetric("durationcurrentdbms", s.DurationCurrentDbms);
                    SetMetric("durationall", s.DurationAll);
                    SetMetric("durationalldbms", s.DurationAllDbms);
                    SetMetric("cputimecurrent", s.CpuTimeCurrent);
                    SetMetric("cputimetotal", s.CpuTimeTotal);
                    SetMetric("dbmsbytesall", s.DbmsBytesAll);
                }
                RemoveStaleLabels(_sessionsDataGauge, _activeSessionsDataLabels, newSessionsDataLabels);
                if (_compatSessionsDataGauge != null) RemoveStaleLabels(_compatSessionsDataGauge, _activeSessionsDataLabels, newSessionsDataLabels);
                _activeSessionsDataLabels.Clear();
                _activeSessionsDataLabels.UnionWith(newSessionsDataLabels);
            }

            // 7. Update Schedule Job
            if (_exporters.ScheduleJob && _scheduleJobGauge != null)
            {
                var newSchedLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                foreach (var ib in infobases)
                {
                    var baseName = !string.IsNullOrEmpty(ib.Name) ? ib.Name : ib.Id;
                    var val = ib.ScheduledJobsDenied ? 1.0 : 0.0;

                    string[] labels = [clusterHost, baseName];
                    _scheduleJobGauge.WithLabels(labels).Set(val);
                    _compatScheduleJobGauge?.WithLabels([baseName]).Set(val);
                    _compatScheduleJobAltGauge?.WithLabels([baseName]).Set(val);
                    newSchedLabels.Add(labels);
                }
                RemoveStaleLabels(_scheduleJobGauge, _activeScheduleJobLabels, newSchedLabels);
                _activeScheduleJobLabels.Clear();
                _activeScheduleJobLabels.UnionWith(newSchedLabels);
            }

            // 8. Update CPU
            if (_exporters.Cpu && _cpuGauge != null)
            {
                var cpuPercent = SystemHardwareCollector.GetCpuUtilizationPercent();
                _cpuGauge.WithLabels([hostName]).Set(cpuPercent);
                _compatCpuGauge?.WithLabels([hostName]).Set(cpuPercent);
            }

            // 9. Update Disk
            if (_exporters.Disk && _diskTotalGauge != null)
            {
                var disks = SystemHardwareCollector.GetDiskMetrics();
                var newDiskLabels = new HashSet<string[]>(StringArrayComparer.Instance);
                foreach (var d in disks)
                {
                    string[] labels = [hostName, d.Device];
                    _diskTotalGauge.WithLabels(labels).Set(d.TotalBytes);
                    _diskFreeGauge?.WithLabels(labels).Set(d.FreeBytes);
                    _diskUsedPercentGauge?.WithLabels(labels).Set(d.UsedPercent);
                    newDiskLabels.Add(labels);

                    if (_compatDiskGauge != null)
                    {
                        _compatDiskGauge.WithLabels([hostName, d.Device, "total_bytes"]).Set(d.TotalBytes);
                        _compatDiskGauge.WithLabels([hostName, d.Device, "free_bytes"]).Set(d.FreeBytes);
                        _compatDiskGauge.WithLabels([hostName, d.Device, "used_percent"]).Set(d.UsedPercent);
                    }
                }
                RemoveStaleLabels(_diskTotalGauge, _activeDiskLabels, newDiskLabels);
                _activeDiskLabels.Clear();
                _activeDiskLabels.UnionWith(newDiskLabels);
            }

            _upGauge.Set(1);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to collect 1C metrics");
            _upGauge.Set(0);
        }
        finally
        {
            sw.Stop();
            _scrapeDurationGauge.Set(sw.Elapsed.TotalSeconds);
            _collectLock.Release();
        }
    }

    private static void RemoveStaleLabels(Gauge gauge, HashSet<string[]> oldLabels, HashSet<string[]> newLabels)
    {
        foreach (var old in oldLabels)
        {
            if (!newLabels.Contains(old))
            {
                try
                {
                    gauge.RemoveLabelled(old);
                }
                catch
                {
                    // Ignore if already removed
                }
            }
        }
    }

    private sealed class StringArrayComparer : IEqualityComparer<string[]>
    {
        public static readonly StringArrayComparer Instance = new();

        public bool Equals(string[]? x, string[]? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            if (x.Length != y.Length) return false;

            for (var i = 0; i < x.Length; i++)
            {
                if (!string.Equals(x[i], y[i], StringComparison.Ordinal))
                    return false;
            }

            return true;
        }

        public int GetHashCode(string[] obj)
        {
            var hash = new HashCode();
            foreach (var item in obj)
            {
                hash.Add(item, StringComparer.Ordinal);
            }
            return hash.ToHashCode();
        }
    }
}
