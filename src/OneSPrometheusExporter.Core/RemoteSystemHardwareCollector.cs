using System.Globalization;

namespace OneSPrometheusExporter.Core;

public sealed record RemoteSystemMetrics(
    string ServerHost,
    double CpuPercent,
    IReadOnlyList<SystemHardwareCollector.DiskMetric> Disks,
    IReadOnlyList<SystemHardwareCollector.ProcessMetric> Processes,
    bool Success,
    string? ErrorMessage = null
);

public static class RemoteSystemHardwareCollector
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(4) };

    public static async Task<RemoteSystemMetrics> FetchAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        var targetHost = string.IsNullOrWhiteSpace(host) ? "localhost" : host.Trim();
        if (targetHost is "*" or "0.0.0.0" or "+") targetHost = "localhost";

        var url = $"http://{targetHost}:{port}/metrics";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(4));

            var response = await HttpClient.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new RemoteSystemMetrics(targetHost, 0.0, [], [], false, $"HTTP {(int)response.StatusCode}: {response.ReasonPhrase}");
            }

            var content = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return ParsePrometheusMetrics(targetHost, content);
        }
        catch (Exception ex)
        {
            return new RemoteSystemMetrics(targetHost, 0.0, [], [], false, ex.Message);
        }
    }

    public static RemoteSystemMetrics ParsePrometheusMetrics(string host, string content)
    {
        var cpuPercent = 0.0;
        var diskTotals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var diskFrees = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var diskUsedPcts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var procMems = new Dictionary<int, (string Name, long Bytes)>();
        var procThreads = new Dictionary<int, int>();

        var detectedHost = host;

        var lines = content.Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
            {
                continue;
            }

            // 1. CPU
            if (line.StartsWith("ones_cpu_utilization_percent", StringComparison.Ordinal) ||
                line.StartsWith("cpu_utilization_percent", StringComparison.Ordinal))
            {
                var h = ExtractLabel(line, "host");
                if (!string.IsNullOrEmpty(h)) detectedHost = h;

                var valStr = GetValueString(line);
                if (double.TryParse(valStr, CultureInfo.InvariantCulture, out var cpu))
                {
                    cpuPercent = cpu;
                }
            }
            // 2. Disk Total
            else if (line.StartsWith("ones_disk_total_bytes", StringComparison.Ordinal) ||
                     line.StartsWith("disk_total_bytes", StringComparison.Ordinal))
            {
                var dev = ExtractLabel(line, "device");
                var h = ExtractLabel(line, "host");
                if (!string.IsNullOrEmpty(h)) detectedHost = h;

                var valStr = GetValueString(line);
                if (!string.IsNullOrEmpty(dev) && long.TryParse(valStr, CultureInfo.InvariantCulture, out var bytes))
                {
                    diskTotals[dev] = bytes;
                }
            }
            // 3. Disk Free
            else if (line.StartsWith("ones_disk_free_bytes", StringComparison.Ordinal) ||
                     line.StartsWith("disk_free_bytes", StringComparison.Ordinal))
            {
                var dev = ExtractLabel(line, "device");
                var valStr = GetValueString(line);
                if (!string.IsNullOrEmpty(dev) && long.TryParse(valStr, CultureInfo.InvariantCulture, out var bytes))
                {
                    diskFrees[dev] = bytes;
                }
            }
            // 4. Disk Used Percent
            else if (line.StartsWith("ones_disk_used_percent", StringComparison.Ordinal) ||
                     line.StartsWith("disk_used_percent", StringComparison.Ordinal))
            {
                var dev = ExtractLabel(line, "device");
                var valStr = GetValueString(line);
                if (!string.IsNullOrEmpty(dev) && double.TryParse(valStr, CultureInfo.InvariantCulture, out var pct))
                {
                    diskUsedPcts[dev] = pct;
                }
            }
            // 5. Process Memory
            else if (line.StartsWith("ones_process_memory_bytes", StringComparison.Ordinal) ||
                     line.StartsWith("process_memory_bytes", StringComparison.Ordinal))
            {
                var pidStr = ExtractLabel(line, "pid");
                var procName = ExtractLabel(line, "proc_name") ?? ExtractLabel(line, "process") ?? "rphost";
                var h = ExtractLabel(line, "host");
                if (!string.IsNullOrEmpty(h)) detectedHost = h;

                var valStr = GetValueString(line);
                if (int.TryParse(pidStr, out var pid) && long.TryParse(valStr, CultureInfo.InvariantCulture, out var memBytes))
                {
                    procMems[pid] = (procName, memBytes);
                }
            }
            // 6. Process Threads
            else if (line.StartsWith("ones_process_threads_count", StringComparison.Ordinal) ||
                     line.StartsWith("process_threads_count", StringComparison.Ordinal))
            {
                var pidStr = ExtractLabel(line, "pid");
                var valStr = GetValueString(line);
                if (int.TryParse(pidStr, out var pid) && int.TryParse(valStr, CultureInfo.InvariantCulture, out var threads))
                {
                    procThreads[pid] = threads;
                }
            }
        }

        var disks = new List<SystemHardwareCollector.DiskMetric>();
        foreach (var (dev, total) in diskTotals)
        {
            diskFrees.TryGetValue(dev, out var free);
            if (!diskUsedPcts.TryGetValue(dev, out var usedPct))
            {
                usedPct = total > 0 ? (double)(total - free) / total * 100.0 : 0.0;
            }
            disks.Add(new SystemHardwareCollector.DiskMetric(dev, total, free, usedPct));
        }

        var processes = new List<SystemHardwareCollector.ProcessMetric>();
        foreach (var (pid, (name, mem)) in procMems)
        {
            procThreads.TryGetValue(pid, out var threads);
            processes.Add(new SystemHardwareCollector.ProcessMetric(name, pid, mem, threads));
        }

        return new RemoteSystemMetrics(detectedHost, cpuPercent, disks, processes, true);
    }

    private static string? ExtractLabel(string line, string labelName)
    {
        var key = labelName + "=\"";
        var idx = line.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return null;
        var start = idx + key.Length;
        var end = line.IndexOf('"', start);
        if (end < 0) return null;
        return line[start..end];
    }

    private static string GetValueString(string line)
    {
        var lastSpace = line.LastIndexOf(' ');
        if (lastSpace < 0) return string.Empty;
        return line[(lastSpace + 1)..].Trim();
    }
}
