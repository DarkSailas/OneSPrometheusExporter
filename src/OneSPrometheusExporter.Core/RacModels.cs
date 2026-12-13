namespace OneSPrometheusExporter.Core;

public readonly record struct OneSCluster(
    string Id,
    string Name,
    string Host,
    int Port);

public readonly record struct OneSInfobase(
    string Id,
    string Name,
    bool ScheduledJobsDenied = false);

public readonly record struct OneSSession(
    string Id,
    string Host,
    string InfobaseId,
    string AppId,
    string UserName,
    string ProcessId = "",
    long MemoryTotal = 0,
    long MemoryCurrent = 0,
    long ReadCurrent = 0,
    long ReadTotal = 0,
    long WriteCurrent = 0,
    long WriteTotal = 0,
    double DurationCurrent = 0,
    double DurationCurrentDbms = 0,
    double DurationAll = 0,
    double DurationAllDbms = 0,
    double CpuTimeCurrent = 0,
    double CpuTimeTotal = 0,
    long DbmsBytesAll = 0,
    long CallsAll = 0);

public readonly record struct OneSConnection(
    string Id,
    string Host,
    string InfobaseId,
    string AppId);

public readonly record struct OneSProcess(
    string Id,
    string Host,
    int Pid,
    double AvailablePerformance,
    double AvgCallTime,
    double AvgDbCallTime,
    double AvgLockCallTime,
    double AvgServerCallTime);

public readonly record struct OneSLicense(
    string Host,
    string LicenseType,
    string RmngrAddress);
