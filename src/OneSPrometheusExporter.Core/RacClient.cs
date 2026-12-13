using System.Buffers;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace OneSPrometheusExporter.Core;

public sealed class RacClient : IRacClient
{
    private readonly OneSOptions _options;
    private readonly ILogger<RacClient> _logger;
    private readonly string _racPath;

    // Concurrency throttle for executing rac.exe processes
    private readonly SemaphoreSlim _execLock = new(1, 1);
    private readonly object _cacheLock = new();

    private string? _cachedClusterId;
    private DateTimeOffset _clusterIdExpiresAt;

    private IReadOnlyDictionary<string, string>? _cachedInfobases;
    private IReadOnlyList<OneSInfobase>? _cachedInfobaseList;
    private DateTimeOffset _infobasesExpiresAt;

    private IReadOnlyList<OneSSession>? _cachedSessions;
    private DateTimeOffset _sessionsExpiresAt;

    private IReadOnlyList<OneSConnection>? _cachedConnections;
    private DateTimeOffset _connectionsExpiresAt;

    private IReadOnlyList<OneSProcess>? _cachedProcesses;
    private DateTimeOffset _processesExpiresAt;

    private IReadOnlyList<OneSLicense>? _cachedLicenses;
    private DateTimeOffset _licensesExpiresAt;

    public RacClient(IOptions<OneSOptions> options, ILogger<RacClient> logger)
    {
        _options = options.Value;
        _logger = logger;
        _racPath = RacPathResolver.Resolve(_options.RacPath, logger);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async ValueTask<string> GetClusterIdAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(_options.ClusterId))
        {
            return _options.ClusterId;
        }

        lock (_cacheLock)
        {
            if (_cachedClusterId is not null && DateTimeOffset.UtcNow < _clusterIdExpiresAt)
            {
                return _cachedClusterId;
            }
        }

        var args = $"cluster list {GetRasEndpoint()}";
        var raw = await ExecuteCommandAsync(args, cancellationToken).ConfigureAwait(false);
        var blocks = RacParser.ParseBlocks(raw);

        if (blocks.Count == 0)
        {
            throw new InvalidOperationException($"No 1C clusters returned by rac at {GetRasEndpoint()}");
        }

        if (blocks[0].TryGetValue("cluster", out var clusterId) && !string.IsNullOrWhiteSpace(clusterId))
        {
            lock (_cacheLock)
            {
                _cachedClusterId = clusterId;
                _clusterIdExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30);
            }
            _logger.LogInformation("Discovered 1C Cluster ID: {ClusterId}", clusterId);
            return clusterId;
        }

        throw new InvalidOperationException("Could not parse cluster GUID from rac output.");
    }

    public async ValueTask<IReadOnlyDictionary<string, string>> GetInfobaseMapAsync(CancellationToken cancellationToken = default)
    {
        lock (_cacheLock)
        {
            if (_cachedInfobases is not null && DateTimeOffset.UtcNow < _infobasesExpiresAt)
            {
                return _cachedInfobases;
            }
        }

        await GetInfobasesAsync(cancellationToken).ConfigureAwait(false);
        lock (_cacheLock)
        {
            return _cachedInfobases ?? new Dictionary<string, string>();
        }
    }

    public async ValueTask<IReadOnlyList<OneSInfobase>> GetInfobasesAsync(CancellationToken cancellationToken = default)
    {
        lock (_cacheLock)
        {
            if (_cachedInfobaseList is not null && DateTimeOffset.UtcNow < _infobasesExpiresAt)
            {
                return _cachedInfobaseList;
            }
        }

        try
        {
            var clusterId = await GetClusterIdAsync(cancellationToken).ConfigureAwait(false);
            var args = $"infobase summary list --cluster={clusterId} {GetClusterAuthArgs()} {GetRasEndpoint()}";

            var raw = await ExecuteCommandAsync(args, cancellationToken).ConfigureAwait(false);
            var blocks = RacParser.ParseBlocks(raw);

            var list = new List<OneSInfobase>(blocks.Count);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in blocks)
            {
                var guid = b.GetValueOrDefault("infobase", string.Empty);
                var name = b.GetValueOrDefault("name", string.Empty);
                var denied = RacParser.ParseBool(b.GetValueOrDefault("scheduled-jobs-denied"));

                if (!string.IsNullOrEmpty(guid))
                {
                    map[guid] = !string.IsNullOrEmpty(name) ? name : guid;
                    list.Add(new OneSInfobase(guid, name, denied));
                }
            }

            lock (_cacheLock)
            {
                _cachedInfobases = map;
                _cachedInfobaseList = list;
                _infobasesExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15);
            }
            return list;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to retrieve infobase summary list. Infobase names may appear as GUIDs.");
            lock (_cacheLock)
            {
                return _cachedInfobaseList ?? [];
            }
        }
    }

    public async ValueTask<IReadOnlyList<OneSSession>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        lock (_cacheLock)
        {
            if (_cachedSessions is not null && DateTimeOffset.UtcNow < _sessionsExpiresAt)
            {
                return _cachedSessions;
            }
        }

        var clusterId = await GetClusterIdAsync(cancellationToken).ConfigureAwait(false);
        var args = $"session list --cluster={clusterId} {GetClusterAuthArgs()} {GetRasEndpoint()}";

        var raw = await ExecuteCommandAsync(args, cancellationToken).ConfigureAwait(false);
        var blocks = RacParser.ParseBlocks(raw);

        var list = new List<OneSSession>(blocks.Count);
        foreach (var b in blocks)
        {
            list.Add(new OneSSession(
                Id: b.GetValueOrDefault("session-id", string.Empty),
                Host: b.GetValueOrDefault("host", "unknown"),
                InfobaseId: b.GetValueOrDefault("infobase", string.Empty),
                AppId: b.GetValueOrDefault("app-id", "unknown"),
                UserName: b.GetValueOrDefault("user-name", string.Empty),
                ProcessId: b.GetValueOrDefault("process", string.Empty),
                MemoryTotal: RacParser.ParseLong(GetFirstNonEmpty(b, "memory-total", "memory-all")),
                MemoryCurrent: RacParser.ParseLong(GetFirstNonEmpty(b, "memory-current", "memory-last-5min")),
                ReadCurrent: RacParser.ParseLong(b.GetValueOrDefault("read-current")),
                ReadTotal: RacParser.ParseLong(b.GetValueOrDefault("read-total")),
                WriteCurrent: RacParser.ParseLong(b.GetValueOrDefault("write-current")),
                WriteTotal: RacParser.ParseLong(b.GetValueOrDefault("write-total")),
                DurationCurrent: RacParser.ParseDouble(b.GetValueOrDefault("duration-current")),
                DurationCurrentDbms: RacParser.ParseDouble(b.GetValueOrDefault("duration-current-dbms")),
                DurationAll: RacParser.ParseDouble(b.GetValueOrDefault("duration-all")),
                DurationAllDbms: RacParser.ParseDouble(b.GetValueOrDefault("duration-all-dbms")),
                CpuTimeCurrent: RacParser.ParseDouble(GetFirstNonEmpty(b, "cpu-time-current", "cpu-time-last-5min")),
                CpuTimeTotal: RacParser.ParseDouble(GetFirstNonEmpty(b, "cpu-time-total", "cpu-time-all")),
                DbmsBytesAll: RacParser.ParseLong(GetFirstNonEmpty(b, "dbms-bytes-all", "bytes-all")),
                CallsAll: RacParser.ParseLong(GetFirstNonEmpty(b, "calls-all", "calls-total"))));
        }

        lock (_cacheLock)
        {
            _cachedSessions = list;
            _sessionsExpiresAt = DateTimeOffset.UtcNow.AddSeconds(_options.CacheTtlSeconds);
        }
        return list;
    }

    public async ValueTask<IReadOnlyList<OneSConnection>> GetConnectionsAsync(CancellationToken cancellationToken = default)
    {
        lock (_cacheLock)
        {
            if (_cachedConnections is not null && DateTimeOffset.UtcNow < _connectionsExpiresAt)
            {
                return _cachedConnections;
            }
        }

        var clusterId = await GetClusterIdAsync(cancellationToken).ConfigureAwait(false);
        var args = $"connection list --cluster={clusterId} {GetClusterAuthArgs()} {GetRasEndpoint()}";

        var raw = await ExecuteCommandAsync(args, cancellationToken).ConfigureAwait(false);
        var blocks = RacParser.ParseBlocks(raw);

        var list = new List<OneSConnection>(blocks.Count);
        foreach (var b in blocks)
        {
            var id = b.GetValueOrDefault("conn-id");
            if (string.IsNullOrWhiteSpace(id))
            {
                id = b.GetValueOrDefault("connection", string.Empty);
            }

            var app = b.GetValueOrDefault("application");
            if (string.IsNullOrWhiteSpace(app))
            {
                app = b.GetValueOrDefault("app-id", "unknown");
            }

            list.Add(new OneSConnection(
                Id: id,
                Host: b.GetValueOrDefault("host", "unknown"),
                InfobaseId: b.GetValueOrDefault("infobase", string.Empty),
                AppId: app));
        }

        lock (_cacheLock)
        {
            _cachedConnections = list;
            _connectionsExpiresAt = DateTimeOffset.UtcNow.AddSeconds(_options.CacheTtlSeconds);
        }
        return list;
    }

    public async ValueTask<IReadOnlyList<OneSProcess>> GetProcessesAsync(CancellationToken cancellationToken = default)
    {
        lock (_cacheLock)
        {
            if (_cachedProcesses is not null && DateTimeOffset.UtcNow < _processesExpiresAt)
            {
                return _cachedProcesses;
            }
        }

        var clusterId = await GetClusterIdAsync(cancellationToken).ConfigureAwait(false);
        var args = $"process list --cluster={clusterId} {GetClusterAuthArgs()} {GetRasEndpoint()}";

        var raw = await ExecuteCommandAsync(args, cancellationToken).ConfigureAwait(false);
        var blocks = RacParser.ParseBlocks(raw);

        var list = new List<OneSProcess>(blocks.Count);
        foreach (var b in blocks)
        {
            list.Add(new OneSProcess(
                Id: b.GetValueOrDefault("process", string.Empty),
                Host: b.GetValueOrDefault("host", "unknown"),
                Pid: RacParser.ParseInt(b.GetValueOrDefault("pid")),
                AvailablePerformance: RacParser.ParseDouble(GetFirstNonEmpty(b, "available-perfomance", "available-performance")),
                AvgCallTime: RacParser.ParseDouble(b.GetValueOrDefault("avg-call-time")),
                AvgDbCallTime: RacParser.ParseDouble(b.GetValueOrDefault("avg-db-call-time")),
                AvgLockCallTime: RacParser.ParseDouble(b.GetValueOrDefault("avg-lock-call-time")),
                AvgServerCallTime: RacParser.ParseDouble(b.GetValueOrDefault("avg-server-call-time"))));
        }

        lock (_cacheLock)
        {
            _cachedProcesses = list;
            _processesExpiresAt = DateTimeOffset.UtcNow.AddSeconds(_options.CacheTtlSeconds);
        }
        return list;
    }

    public async ValueTask<IReadOnlyList<OneSLicense>> GetLicensesAsync(CancellationToken cancellationToken = default)
    {
        lock (_cacheLock)
        {
            if (_cachedLicenses is not null && DateTimeOffset.UtcNow < _licensesExpiresAt)
            {
                return _cachedLicenses;
            }
        }

        var clusterId = await GetClusterIdAsync(cancellationToken).ConfigureAwait(false);
        var args = $"session list --licenses --cluster={clusterId} {GetClusterAuthArgs()} {GetRasEndpoint()}";

        var raw = await ExecuteCommandAsync(args, cancellationToken).ConfigureAwait(false);
        var blocks = RacParser.ParseBlocks(raw);

        var list = new List<OneSLicense>(blocks.Count);
        foreach (var b in blocks)
        {
            list.Add(new OneSLicense(
                Host: b.GetValueOrDefault("host", "unknown"),
                LicenseType: b.GetValueOrDefault("license-type", "HASP"),
                RmngrAddress: b.GetValueOrDefault("rmngr-address", string.Empty)));
        }

        lock (_cacheLock)
        {
            _cachedLicenses = list;
            _licensesExpiresAt = DateTimeOffset.UtcNow.AddSeconds(_options.CacheTtlSeconds);
        }
        return list;
    }

    private string GetRasEndpoint()
    {
        var host = string.IsNullOrWhiteSpace(_options.RasHost) ? "localhost" : _options.RasHost;
        var port = _options.RasPort <= 0 ? 1545 : _options.RasPort;
        return $"{host}:{port}";
    }

    private string GetClusterAuthArgs()
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(_options.ClusterUser))
        {
            sb.Append($"--cluster-user=\"{_options.ClusterUser}\" ");
            if (!string.IsNullOrWhiteSpace(_options.ClusterPassword))
            {
                sb.Append($"--cluster-pwd=\"{_options.ClusterPassword}\" ");
            }
        }
        return sb.ToString().TrimEnd();
    }

    private async Task<string> ExecuteCommandAsync(string arguments, CancellationToken cancellationToken)
    {
        if (!File.Exists(_racPath))
        {
            throw new FileNotFoundException($"1C rac.exe not found at '{_racPath}'. Please verify 1C installation or configure 'OneS:RacPath' in appsettings.json.");
        }

        await _execLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _racPath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

            _logger.LogDebug("Executing: {FileName} {Arguments}", psi.FileName, arguments);

            using var process = new Process { StartInfo = psi };
            try
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException($"Failed to start rac.exe process: {_racPath}");
                }

                using var stdoutMs = new MemoryStream();
                using var stderrMs = new MemoryStream();

                var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(stdoutMs, cts.Token);
                var stderrTask = process.StandardError.BaseStream.CopyToAsync(stderrMs, cts.Token);

                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

                var stdout = DecodeRacOutput(stdoutMs.ToArray(), _options.Encoding);
                var stderr = DecodeRacOutput(stderrMs.ToArray(), _options.Encoding);

                if (process.ExitCode != 0)
                {
                    _logger.LogError("rac.exe failed with exit code {ExitCode}. Stderr: {Stderr}", process.ExitCode, stderr);
                    throw new InvalidOperationException($"rac.exe failed with exit code {process.ExitCode}: {stderr}");
                }

                return stdout;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                _logger.LogError("rac.exe execution timed out after {Timeout}s: {Arguments}", _options.TimeoutSeconds, arguments);
                throw new TimeoutException($"rac.exe command timed out after {_options.TimeoutSeconds}s");
            }
        }
        finally
        {
            _execLock.Release();
        }
    }

    private static readonly SearchValues<char> Mojibake1251Chars = SearchValues.Create(
        "®¬©«ўЄЇЈЉЊЋЌЎЏЂЃѓљњћќџҐ¤¦§€‰‹›†‡•–—™‘’’“”„…"
    );

    private static readonly SearchValues<char> BoxDrawingChars = SearchValues.Create(
        "─│┌┐└┘├┤┬┴┼═║╒╓╔╕╖╗╘╙╚╛╜╝╞╟╠╡╢╣╤╥╦╧╨╩╪╫╬█▄▌▐▀░▒▓"
    );

    public static string DecodeRacOutput(byte[] bytes, string? configuredEncoding = null)
    {
        if (bytes == null || bytes.Length == 0)
        {
            return string.Empty;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc866 = Encoding.GetEncoding("cp866");
        var enc1251 = Encoding.GetEncoding("windows-1251");

        // 1. Explicit encoding requested (other than empty or "auto")
        if (!string.IsNullOrWhiteSpace(configuredEncoding) &&
            !string.Equals(configuredEncoding, "auto", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var customEnc = Encoding.GetEncoding(configuredEncoding);
                var text = customEnc.GetString(bytes);

                // Auto-correct if windows-1251 was configured (by mistake or older default)
                // but CP866 produces a much better score (eliminating mojibake)
                if (string.Equals(configuredEncoding, "windows-1251", StringComparison.OrdinalIgnoreCase))
                {
                    string text866 = enc866.GetString(bytes);
                    if (ScoreRussianText(text866) > ScoreRussianText(text))
                    {
                        return text866;
                    }
                }

                return text;
            }
            catch
            {
                // Fall back to auto-detection
            }
        }

        // 2. Strict UTF-8 check (Linux or UTF-8 Windows consoles)
        try
        {
            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            var utf8Text = utf8Strict.GetString(bytes);

            // If it contains Cyrillic letters in UTF-8, it is genuine UTF-8
            if (CountRussianLetters(utf8Text) > 0)
            {
                return utf8Text;
            }

            // Pure ASCII is identical across UTF-8, CP866, and CP1251
            if (!HasNonAsciiBytes(bytes))
            {
                return utf8Text;
            }
        }
        catch (DecoderFallbackException)
        {
            // Not valid UTF-8
        }

        // 3. Score CP866 (Windows Console OEM) vs Windows-1251 (ANSI)
        string s866 = enc866.GetString(bytes);
        string s1251 = enc1251.GetString(bytes);

        int score866 = ScoreRussianText(s866);
        int score1251 = ScoreRussianText(s1251);

        if (score866 > score1251) return s866;
        if (score1251 > score866) return s1251;

        // Default to CP866 for 1C rac console on Russian Windows
        return s866;
    }

    private static bool HasNonAsciiBytes(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            if (b >= 0x80) return true;
        }
        return false;
    }

    private static int CountRussianLetters(string s)
    {
        int count = 0;
        foreach (char c in s)
        {
            if ((c >= '\u0430' && c <= '\u044F') || (c >= '\u0410' && c <= '\u042F') || c is '\u0401' or '\u0451')
            {
                count++;
            }
        }
        return count;
    }

    public static int ScoreRussianText(string s)
    {
        int score = 0;
        foreach (char c in s)
        {
            if ((c >= '\u0430' && c <= '\u044F') || (c >= '\u0410' && c <= '\u042F') || c is '\u0401' or '\u0451')
            {
                score += 1;
            }
            else if (Mojibake1251Chars.Contains(c) || BoxDrawingChars.Contains(c))
            {
                score -= 5;
            }
        }
        return score;
    }

    private static string? GetFirstNonEmpty(IReadOnlyDictionary<string, string> dict, string key1, string key2)
    {
        if (dict.TryGetValue(key1, out var val1) && !string.IsNullOrWhiteSpace(val1))
            return val1;
        if (dict.TryGetValue(key2, out var val2) && !string.IsNullOrWhiteSpace(val2))
            return val2;
        return null;
    }
}
