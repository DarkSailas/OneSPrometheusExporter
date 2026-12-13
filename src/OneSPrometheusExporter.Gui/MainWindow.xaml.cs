using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Win32;
using OneSPrometheusExporter.Core;

namespace OneSPrometheusExporter.Gui;

public partial class MainWindow : Window
{
    private const string ServiceName = "OneSPrometheusExporter";
    private readonly DispatcherTimer _autoRefreshTimer = new();
    private readonly DispatcherTimer _serviceStatusTimer = new();
    private string _configPath = string.Empty;
    private string _savedEncoding = "auto";
    private bool _isTrackingChanges = false;

    private record SettingsSnapshot(
        string ServerHost, string ServerPort,
        string RacPath, string RasHost, string RasPort,
        string ClusterId, string ClusterUser, string ClusterPassword,
        string Encoding, string Timeout, string CacheTtl,
        string Prefix, bool Compatibility,
        string LogRetainedDays, string LogMaxTotalSizeMb, string LogMaxFileSizeMb, string LogLevel,
        bool ClientLic, bool AvailablePerformance, bool Session, bool Connect,
        bool Processes, bool SessionsData, bool ScheduleJob, bool Cpu, bool Disk
    );

    private SettingsSnapshot? _initialSnapshot;

    public record SessionDisplayItem(
        string BaseName,
        string AppId,
        string UserName,
        string Host,
        string Id,
        double MemoryMb,
        double CpuTimeSec,
        long CallsCount,
        double DbmsTrafficMb,
        double DbmsDurationSec
    );
    public record ConnectionDisplayItem(string BaseName, string AppId, string Host, string Id);
    public record BaseDisplayItem(string Name, string Descr);
    public record DiskDisplayItem(string Device, double TotalGb, double FreeGb, double UsedPercent);
    public record SystemProcessDisplayItem(string Name, int Pid, double WorkingSetMb, int Threads);
    public record ProcessDisplayItem(
        string Host,
        int Pid,
        string ProcessName,
        double AvailablePerformance,
        double WorkingSetMb,
        double AvgCallTimeMs,
        double AvgDbCallTimeMs,
        double AvgLockCallTimeMs,
        double AvgServerCallTimeMs
    );

    private List<SessionDisplayItem> _allSessions = [];
    private List<ConnectionDisplayItem> _allConnections = [];
    private List<BaseDisplayItem> _allBases = [];
    private List<ProcessDisplayItem> _allProcesses = [];
    private List<DiskDisplayItem> _allDisks = [];
    private List<SystemProcessDisplayItem> _allSystemProcs = [];

    public MainWindow()
    {
        InitializeComponent();

        _autoRefreshTimer.Interval = TimeSpan.FromSeconds(10);
        _autoRefreshTimer.Tick += async (_, _) => await FetchMetricsAsync();

        _serviceStatusTimer.Interval = TimeSpan.FromSeconds(3);
        _serviceStatusTimer.Tick += (_, _) => UpdateServiceStatus();
        _serviceStatusTimer.Start();

        Loaded += MainWindow_Loaded;
        HookChangeEvents();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        LocateAndLoadConfig();
        UpdateServiceStatus();
        RefreshLogs();
    }

    private void TgLink_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/DarkSailas") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось открыть ссылку GitHub: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnCleanMemory_Click(object sender, RoutedEventArgs e)
    {
        var before = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var after = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
        SetStatus($"Очистка RAM выполнена: {before:F1} МБ → {after:F1} МБ");
    }

    #region Configuration Management

    private void LocateAndLoadConfig()
    {
        var possiblePaths = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
            Path.Combine(AppContext.BaseDirectory, "..", "appsettings.json"),
            Path.Combine(AppContext.BaseDirectory, "..", "Service", "appsettings.json"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "appsettings.json"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "publish", "appsettings.json")
        };

        foreach (var p in possiblePaths)
        {
            if (File.Exists(p))
            {
                _configPath = Path.GetFullPath(p);
                break;
            }
        }

        if (string.IsNullOrEmpty(_configPath))
        {
            _configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        }

        if (File.Exists(_configPath))
        {
            try
            {
                var json = File.ReadAllText(_configPath);
                var doc = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
                if (doc != null)
                {
                    TxtServerHost.Text = doc["Server"]?["Host"]?.ToString() ?? "localhost";
                    TxtServerPort.Text = doc["Server"]?["Port"]?.ToString() ?? "9091";

                    var ones = doc["OneS"];
                    if (ones != null)
                    {
                        TxtRacPath.Text = ones["RacPath"]?.ToString() ?? "auto";
                        TxtRasHost.Text = ones["RasHost"]?.ToString() ?? "localhost";
                        TxtRasPort.Text = ones["RasPort"]?.ToString() ?? "1545";
                        TxtClusterId.Text = ones["ClusterId"]?.ToString() ?? "";
                        TxtClusterUser.Text = ones["ClusterUser"]?.ToString() ?? "";
                        TxtClusterPassword.Password = ones["ClusterPassword"]?.ToString() ?? "";
                        TxtMetricPrefix.Text = ones["Prefix"]?.ToString() ?? "ones_";
                        TxtTimeout.Text = ones["TimeoutSeconds"]?.ToString() ?? "15";
                        TxtCacheTtl.Text = ones["CacheTtlSeconds"]?.ToString() ?? "10";
                        ChkCompatibility.IsChecked = ones["CompatibilityMode"]?.GetValue<bool>() ?? true;
                        _savedEncoding = ones["Encoding"]?.ToString() ?? "auto";
                        SelectEncoding(_savedEncoding);
                    }

                    var logging = doc["Logging"];
                    if (logging != null)
                    {
                        TxtLogRetainedDays.Text = logging["RetainedDays"]?.ToString() ?? "30";
                        TxtLogMaxTotalSizeMb.Text = logging["MaxTotalSizeMb"]?.ToString() ?? "500";
                        TxtLogMaxFileSizeMb.Text = logging["MaxFileSizeMb"]?.ToString() ?? "20";
                        var level = logging["LogLevel"]?.ToString() ?? "Information";
                        SelectComboBoxItem(CmbLogLevel, level);
                    }

                    var exp = doc["Exporters"];
                    if (exp != null)
                    {
                        ChkExpClientLic.IsChecked = exp["ClientLic"]?.GetValue<bool>() ?? true;
                        ChkExpAvailablePerformance.IsChecked = exp["AvailablePerformance"]?.GetValue<bool>() ?? true;
                        ChkExpSession.IsChecked = exp["Session"]?.GetValue<bool>() ?? true;
                        ChkExpConnect.IsChecked = exp["Connect"]?.GetValue<bool>() ?? true;
                        ChkExpProcesses.IsChecked = exp["Processes"]?.GetValue<bool>() ?? true;
                        ChkExpSessionsData.IsChecked = exp["SessionsData"]?.GetValue<bool>() ?? true;
                        ChkExpScheduleJob.IsChecked = exp["ScheduleJob"]?.GetValue<bool>() ?? true;
                        ChkExpCpu.IsChecked = exp["Cpu"]?.GetValue<bool>() ?? true;
                        ChkExpDisk.IsChecked = exp["Disk"]?.GetValue<bool>() ?? true;
                    }
                }
                SetStatus("Конфигурация успешно загружена (appsettings.json).");
            }
            catch (Exception ex)
            {
                SetStatus($"Ошибка загрузки настроек: {ex.Message}");
            }
            finally
            {
                UpdateHeaderInfo();
                _initialSnapshot = CaptureCurrentState();
                _isTrackingChanges = true;
                CheckDirty();
            }
        }
    }

    private void UpdateHeaderInfo()
    {
        var rasHost = string.IsNullOrWhiteSpace(TxtRasHost.Text) ? "localhost" : TxtRasHost.Text.Trim();
        var rasPort = string.IsNullOrWhiteSpace(TxtRasPort.Text) ? "1545" : TxtRasPort.Text.Trim();
        var srvHost = string.IsNullOrWhiteSpace(TxtServerHost.Text) ? "localhost" : TxtServerHost.Text.Trim();
        if (srvHost is "*" or "0.0.0.0" or "+") srvHost = "localhost";
        var srvPort = string.IsNullOrWhiteSpace(TxtServerPort.Text) ? "9091" : TxtServerPort.Text.Trim();

        TxtHeaderRasEndpoint.Text = $"{rasHost}:{rasPort}";
        TxtHeaderMetricsEndpoint.Text = $"http://{srvHost}:{srvPort}/metrics";
    }

    private void SelectComboBoxItem(ComboBox combo, string text)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                item.Content.ToString()!.Equals(text, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private void ReloadConfig_Click(object sender, RoutedEventArgs e)
    {
        LocateAndLoadConfig();
        SetStatus("Настройки сброшены к значениям из файла конфигурации.");
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            JsonObject root;
            if (File.Exists(_configPath))
            {
                var existing = File.ReadAllText(_configPath);
                root = JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })?.AsObject() ?? [];
            }
            else
            {
                root = [];
            }

            var server = root["Server"]?.AsObject() ?? [];
            server["Host"] = string.IsNullOrWhiteSpace(TxtServerHost.Text) ? "localhost" : TxtServerHost.Text.Trim();
            server["Port"] = int.TryParse(TxtServerPort.Text, out var port) ? port : 9091;
            root["Server"] = server;

            var ones = root["OneS"]?.AsObject() ?? [];
            ones["RacPath"] = TxtRacPath.Text.Trim();
            ones["RasHost"] = TxtRasHost.Text.Trim();
            ones["RasPort"] = int.TryParse(TxtRasPort.Text, out var rPort) ? rPort : 1545;
            ones["ClusterId"] = TxtClusterId.Text.Trim();
            ones["ClusterUser"] = TxtClusterUser.Text.Trim();
            ones["ClusterPassword"] = TxtClusterPassword.Password;
            _savedEncoding = GetSelectedEncoding();
            ones["Encoding"] = _savedEncoding;
            ones["TimeoutSeconds"] = int.TryParse(TxtTimeout.Text, out var t) ? t : 15;
            ones["CacheTtlSeconds"] = int.TryParse(TxtCacheTtl.Text, out var ttl) ? ttl : 10;
            ones["Prefix"] = TxtMetricPrefix.Text.Trim();
            ones["CompatibilityMode"] = ChkCompatibility.IsChecked == true;
            root["OneS"] = ones;

            var logging = root["Logging"]?.AsObject() ?? [];
            logging["Directory"] = "logs";
            logging["RetainedDays"] = int.TryParse(TxtLogRetainedDays.Text, out var rd) ? rd : 30;
            logging["MaxTotalSizeMb"] = int.TryParse(TxtLogMaxTotalSizeMb.Text, out var mts) ? mts : 500;
            logging["MaxFileSizeMb"] = int.TryParse(TxtLogMaxFileSizeMb.Text, out var mfs) ? mfs : 20;
            logging["LogLevel"] = ((ComboBoxItem)CmbLogLevel.SelectedItem).Content.ToString();
            root["Logging"] = logging;

            var exp = root["Exporters"]?.AsObject() ?? [];
            exp["ClientLic"] = ChkExpClientLic.IsChecked == true;
            exp["AvailablePerformance"] = ChkExpAvailablePerformance.IsChecked == true;
            exp["Session"] = ChkExpSession.IsChecked == true;
            exp["Connect"] = ChkExpConnect.IsChecked == true;
            exp["Processes"] = ChkExpProcesses.IsChecked == true;
            exp["SessionsData"] = ChkExpSessionsData.IsChecked == true;
            exp["ScheduleJob"] = ChkExpScheduleJob.IsChecked == true;
            exp["Cpu"] = ChkExpCpu.IsChecked == true;
            exp["Disk"] = ChkExpDisk.IsChecked == true;
            root["Exporters"] = exp;

            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(_configPath, root.ToJsonString(options));

            MessageBox.Show("Настройки успешно сохранены в appsettings.json", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            SetStatus("Настройки сохранены.");
            UpdateHeaderInfo();
            _initialSnapshot = CaptureCurrentState();
            CheckDirty();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка сохранения: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AutoDetectRac_Click(object sender, RoutedEventArgs e)
    {
        var resolved = RacPathResolver.Resolve("auto", NullLogger.Instance);
        TxtRacPath.Text = resolved;
        SetStatus($"Обнаружен путь: {resolved}");
    }

    private void BrowseRac_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "rac.exe|rac.exe|Исполняемые файлы (*.exe)|*.exe",
            Title = "Выберите утилиту rac.exe"
        };
        if (dlg.ShowDialog() == true)
        {
            TxtRacPath.Text = dlg.FileName;
        }
    }

    private async void TestRasConnection_Click(object sender, RoutedEventArgs e)
    {
        TxtTestResult.Visibility = Visibility.Visible;
        TxtTestResult.Text = "Проверка подключения к 1С RAS...";

        var options = GetCurrentOptions();
        var client = new RacClient(Options.Create(options), NullLogger<RacClient>.Instance);

        var sw = Stopwatch.StartNew();
        try
        {
            var clusterId = await client.GetClusterIdAsync();
            sw.Stop();
            TxtTestResult.Text = $"[OK] Подключение успешно!\nВремя ответа: {sw.ElapsedMilliseconds} мс\nКластер ID: {clusterId}\nRAS Endpoint: {options.RasHost}:{options.RasPort}";
            CardRasStatus.Text = "Online";
            CardRasStatus.Foreground = (Brush)FindResource("SuccessGreen");
            SetStatus($"Подключение к RAS успешно ({sw.ElapsedMilliseconds} мс).");
        }
        catch (Exception ex)
        {
            sw.Stop();
            TxtTestResult.Text = $"[ОШИБКА] Не удалось подключиться к RAS:\n{ex.Message}\nПроверьте запуск службы ras.exe на порту {options.RasPort}.";
            CardRasStatus.Text = "Offline";
            CardRasStatus.Foreground = (Brush)FindResource("DangerRed");
            SetStatus("Ошибка связи с RAS кластера 1С.");
        }
    }

    private OneSOptions GetCurrentOptions()
    {
        return new OneSOptions
        {
            RacPath = TxtRacPath.Text.Trim(),
            RasHost = TxtRasHost.Text.Trim(),
            RasPort = int.TryParse(TxtRasPort.Text, out var p) ? p : 1545,
            ClusterId = TxtClusterId.Text.Trim(),
            ClusterUser = TxtClusterUser.Text.Trim(),
            ClusterPassword = TxtClusterPassword.Password,
            Encoding = GetSelectedEncoding(),
            TimeoutSeconds = int.TryParse(TxtTimeout.Text, out var t) ? t : 15,
            CacheTtlSeconds = int.TryParse(TxtCacheTtl.Text, out var ttl) ? ttl : 10,
            Prefix = TxtMetricPrefix.Text.Trim(),
            CompatibilityMode = ChkCompatibility.IsChecked == true
        };
    }

    #endregion


    private void HookChangeEvents()
    {
        RoutedEventHandler checkChanged = (_, _) => CheckDirty();
        TextChangedEventHandler textChanged = (_, _) => CheckDirty();
        RoutedEventHandler passwordChanged = (_, _) => CheckDirty();
        SelectionChangedEventHandler comboChanged = (_, _) => CheckDirty();

        TxtServerHost.TextChanged += textChanged;
        TxtServerPort.TextChanged += textChanged;
        TxtTimeout.TextChanged += textChanged;
        TxtCacheTtl.TextChanged += textChanged;
        TxtMetricPrefix.TextChanged += textChanged;
        ChkCompatibility.Checked += checkChanged;
        ChkCompatibility.Unchecked += checkChanged;

        TxtRasHost.TextChanged += textChanged;
        TxtRasPort.TextChanged += textChanged;
        TxtRacPath.TextChanged += textChanged;
        TxtClusterUser.TextChanged += textChanged;
        TxtClusterPassword.PasswordChanged += passwordChanged;
        TxtClusterId.TextChanged += textChanged;
        CmbEncoding.SelectionChanged += comboChanged;

        ChkExpClientLic.Checked += checkChanged;
        ChkExpClientLic.Unchecked += checkChanged;
        ChkExpAvailablePerformance.Checked += checkChanged;
        ChkExpAvailablePerformance.Unchecked += checkChanged;
        ChkExpSession.Checked += checkChanged;
        ChkExpSession.Unchecked += checkChanged;
        ChkExpConnect.Checked += checkChanged;
        ChkExpConnect.Unchecked += checkChanged;
        ChkExpProcesses.Checked += checkChanged;
        ChkExpProcesses.Unchecked += checkChanged;
        ChkExpSessionsData.Checked += checkChanged;
        ChkExpSessionsData.Unchecked += checkChanged;
        ChkExpScheduleJob.Checked += checkChanged;
        ChkExpScheduleJob.Unchecked += checkChanged;
        ChkExpCpu.Checked += checkChanged;
        ChkExpCpu.Unchecked += checkChanged;
        ChkExpDisk.Checked += checkChanged;
        ChkExpDisk.Unchecked += checkChanged;

        TxtLogRetainedDays.TextChanged += textChanged;
        TxtLogMaxTotalSizeMb.TextChanged += textChanged;
        TxtLogMaxFileSizeMb.TextChanged += textChanged;
        CmbLogLevel.SelectionChanged += comboChanged;
    }

    private SettingsSnapshot CaptureCurrentState()
    {
        return new SettingsSnapshot(
            TxtServerHost.Text.Trim(),
            TxtServerPort.Text.Trim(),
            TxtRacPath.Text.Trim(),
            TxtRasHost.Text.Trim(),
            TxtRasPort.Text.Trim(),
            TxtClusterId.Text.Trim(),
            TxtClusterUser.Text.Trim(),
            TxtClusterPassword.Password,
            GetSelectedEncoding(),
            TxtTimeout.Text.Trim(),
            TxtCacheTtl.Text.Trim(),
            TxtMetricPrefix.Text.Trim(),
            ChkCompatibility.IsChecked == true,
            TxtLogRetainedDays.Text.Trim(),
            TxtLogMaxTotalSizeMb.Text.Trim(),
            TxtLogMaxFileSizeMb.Text.Trim(),
            ((ComboBoxItem)CmbLogLevel.SelectedItem)?.Content?.ToString() ?? "Information",
            ChkExpClientLic.IsChecked == true,
            ChkExpAvailablePerformance.IsChecked == true,
            ChkExpSession.IsChecked == true,
            ChkExpConnect.IsChecked == true,
            ChkExpProcesses.IsChecked == true,
            ChkExpSessionsData.IsChecked == true,
            ChkExpScheduleJob.IsChecked == true,
            ChkExpCpu.IsChecked == true,
            ChkExpDisk.IsChecked == true
        );
    }

    private void CheckDirty()
    {
        if (!_isTrackingChanges || _initialSnapshot == null) return;

        var current = CaptureCurrentState();
        bool isDirty = current != _initialSnapshot;

        BtnSaveConfigHeader.IsEnabled = isDirty;
        if (isDirty)
        {
            BtnSaveConfigHeader.Style = (Style)FindResource("PrimaryButton");
            BtnSaveConfigHeader.Content = "💾 СОХРАНИТЬ НАСТРОЙКИ *";
            BtnSaveConfigHeader.ToolTip = "Есть несохраненные изменения. Нажмите для записи в appsettings.json";
        }
        else
        {
            BtnSaveConfigHeader.Style = (Style)FindResource("GhostButton");
            BtnSaveConfigHeader.Content = "СОХРАНИТЬ НАСТРОЙКИ";
            BtnSaveConfigHeader.ToolTip = "Все параметры синхронизированы с appsettings.json";
        }
    }

    private string GetSelectedEncoding()
    {
        if (CmbEncoding.SelectedItem is ComboBoxItem item)
        {
            var text = item.Content.ToString() ?? "auto";
            if (text.StartsWith("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
            if (text.StartsWith("cp866", StringComparison.OrdinalIgnoreCase)) return "cp866";
            if (text.StartsWith("windows-1251", StringComparison.OrdinalIgnoreCase)) return "windows-1251";
            if (text.StartsWith("utf-8", StringComparison.OrdinalIgnoreCase)) return "utf-8";
        }
        return "auto";
    }

    private void SelectEncoding(string encoding)
    {
        if (string.IsNullOrWhiteSpace(encoding) || encoding.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            CmbEncoding.SelectedIndex = 0;
            return;
        }
        for (int i = 0; i < CmbEncoding.Items.Count; i++)
        {
            if (CmbEncoding.Items[i] is ComboBoxItem item &&
                item.Content.ToString()!.StartsWith(encoding, StringComparison.OrdinalIgnoreCase))
            {
                CmbEncoding.SelectedIndex = i;
                return;
            }
        }
        CmbEncoding.SelectedIndex = 0;
    }

    private void SelectAllExporters_Click(object sender, RoutedEventArgs e)
    {
        SetAllExporters(true);
    }

    private void DeselectAllExporters_Click(object sender, RoutedEventArgs e)
    {
        SetAllExporters(false);
    }

    private void SetAllExporters(bool enabled)
    {
        ChkExpClientLic.IsChecked = enabled;
        ChkExpAvailablePerformance.IsChecked = enabled;
        ChkExpSession.IsChecked = enabled;
        ChkExpConnect.IsChecked = enabled;
        ChkExpProcesses.IsChecked = enabled;
        ChkExpSessionsData.IsChecked = enabled;
        ChkExpScheduleJob.IsChecked = enabled;
        ChkExpCpu.IsChecked = enabled;
        ChkExpDisk.IsChecked = enabled;
        CheckDirty();
    }

    #region Metrics Gathering & Display & Search Filtering

    private async void FetchMetrics_Click(object sender, RoutedEventArgs e)
    {
        await FetchMetricsAsync();
    }

    private async Task FetchMetricsAsync()
    {
        SetStatus("Опрос кластера 1С через RAS...");
        var options = GetCurrentOptions();
        var client = new RacClient(Options.Create(options), NullLogger<RacClient>.Instance);

        var sw = Stopwatch.StartNew();
        try
        {
            var infobases = await client.GetInfobasesAsync();
            var ibMap = await client.GetInfobaseMapAsync();
            var sessions = await client.GetSessionsAsync();
            var connections = await client.GetConnectionsAsync();
            var licenses = await client.GetLicensesAsync();
            var processes = await client.GetProcessesAsync();
            sw.Stop();

            CardScrapeDuration.Text = $"{sw.ElapsedMilliseconds} ms";
            CardRasStatus.Text = "Online";
            CardRasStatus.Foreground = (Brush)FindResource("SuccessGreen");

            CardSessionsCount.Text = sessions.Count.ToString();
            CardConnectionsCount.Text = connections.Count.ToString();
            CardLicensesCount.Text = licenses.Count.ToString();

            _allBases = infobases.Select(b => new BaseDisplayItem(
                b.Name,
                $"GUID: {b.Id} • Регламентные задания: {(b.ScheduledJobsDenied ? "Заблокированы" : "Разрешены")}"
            )).ToList();

            _allSessions = sessions.Select(s => {
                var memBytes = s.MemoryTotal > 0 ? s.MemoryTotal : Math.Max(0, s.MemoryCurrent);
                var memMb = Math.Max(0.0, memBytes / (1024.0 * 1024.0));
                var cpuSec = Math.Max(0.0, (s.CpuTimeTotal > 0 ? s.CpuTimeTotal : s.CpuTimeCurrent) / 1000.0);
                var dbmsMb = Math.Max(0.0, s.DbmsBytesAll / (1024.0 * 1024.0));
                var dbmsDurSec = Math.Max(0.0, (s.DurationAllDbms > 0 ? s.DurationAllDbms : s.DurationCurrentDbms) / 1000.0);

                return new SessionDisplayItem(
                    ibMap.TryGetValue(s.InfobaseId, out var ibName) ? ibName : s.InfobaseId,
                    s.AppId,
                    s.UserName,
                    s.Host,
                    s.Id,
                    memMb,
                    cpuSec,
                    s.CallsAll,
                    dbmsMb,
                    dbmsDurSec
                );
            }).ToList();

            _allConnections = connections.Select(c => new ConnectionDisplayItem(
                string.IsNullOrWhiteSpace(c.InfobaseId) || c.InfobaseId.StartsWith("00000000-0000") 
                    ? "[Кластер 1С / Служебное]" 
                    : (ibMap.TryGetValue(c.InfobaseId, out var ibName) ? ibName : c.InfobaseId),
                string.IsNullOrWhiteSpace(c.AppId) ? "unknown" : c.AppId,
                c.Host,
                c.Id
            )).ToList();

            var targetHost = !string.IsNullOrWhiteSpace(options.RasHost) ? options.RasHost.Trim() : Environment.MachineName;
            var targetPort = int.TryParse(TxtServerPort.Text, out var sp) ? sp : 9091;

            bool isLocal = targetHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                           targetHost.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                           targetHost.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);

            RemoteSystemMetrics sysMetrics;
            if (isLocal)
            {
                var localDisks = SystemHardwareCollector.GetDiskMetrics();
                var localProcs = SystemHardwareCollector.GetOneSProcesses();
                var localCpu = SystemHardwareCollector.GetCpuUtilizationPercent();
                sysMetrics = new RemoteSystemMetrics(Environment.MachineName, localCpu, localDisks, localProcs, true);
            }
            else
            {
                sysMetrics = await RemoteSystemHardwareCollector.FetchAsync(targetHost, targetPort, CancellationToken.None).ConfigureAwait(true);
            }

            var osProcs = sysMetrics.Processes;
            var osMemMap = osProcs.ToDictionary(p => p.Pid, p => p.WorkingSetBytes);

            var sessionMemMap = sessions
                .Where(s => !string.IsNullOrEmpty(s.ProcessId))
                .GroupBy(s => s.ProcessId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(s => s.MemoryCurrent > 0 ? s.MemoryCurrent : s.MemoryTotal),
                    StringComparer.OrdinalIgnoreCase
                );

            _allProcesses = processes.Select(p => {
                double memMb;
                if (osMemMap.TryGetValue(p.Pid, out var osBytes) && osBytes > 0)
                {
                    memMb = osBytes / (1024.0 * 1024.0);
                }
                else if (sessionMemMap.TryGetValue(p.Id, out var sessBytes) && sessBytes > 0)
                {
                    memMb = sessBytes / (1024.0 * 1024.0);
                }
                else
                {
                    memMb = 0.0;
                }

                var procHost = !string.IsNullOrWhiteSpace(p.Host) && !p.Host.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                    ? p.Host
                    : (string.IsNullOrWhiteSpace(options.RasHost) ? Environment.MachineName : options.RasHost);

                return new ProcessDisplayItem(
                    procHost,
                    p.Pid,
                    "rphost",
                    p.AvailablePerformance,
                    memMb,
                    p.AvgCallTime,
                    p.AvgDbCallTime,
                    p.AvgLockCallTime,
                    Math.Max(0.0, p.AvgServerCallTime)
                );
            }).ToList();

            _allDisks = sysMetrics.Disks.Select(d => new DiskDisplayItem(
                d.Device,
                d.TotalBytes / (1024.0 * 1024.0 * 1024.0),
                d.FreeBytes / (1024.0 * 1024.0 * 1024.0),
                d.UsedPercent
            )).ToList();

            _allSystemProcs = sysMetrics.Processes.Select(p => new SystemProcessDisplayItem(
                p.ProcessName,
                p.Pid,
                p.WorkingSetBytes / (1024.0 * 1024.0),
                p.ThreadCount
            )).ToList();

            if (sysMetrics.Success)
            {
                var serverLabel = isLocal ? $"{sysMetrics.ServerHost} (локально)" : sysMetrics.ServerHost;
                TxtLocalHostInfo.Text = $"Целевой сервер: {serverLabel} • Загрузка CPU: {sysMetrics.CpuPercent:F1}% • Логических дисков: {_allDisks.Count} • Процессов 1С в ОС: {_allSystemProcs.Count}";
            }
            else
            {
                TxtLocalHostInfo.Text = $"Целевой сервер: {targetHost} • Служба экспортера на порту {targetPort} не отвечает: {sysMetrics.ErrorMessage}. Показатели дисков недоступны.";
            }

            ApplySearchFilter();

            TxtRawMetrics.Text = GeneratePrometheusText(sessions, connections, licenses, processes, ibMap, options, sysMetrics, sw.Elapsed.TotalSeconds);
            SetStatus($"Метрики обновлены за {sw.ElapsedMilliseconds} мс. Сеансов: {sessions.Count}, Соединений: {connections.Count}");
        }
        catch (Exception ex)
        {
            sw.Stop();
            CardRasStatus.Text = "Offline";
            CardRasStatus.Foreground = (Brush)FindResource("DangerRed");
            CardScrapeDuration.Text = $"{sw.ElapsedMilliseconds} ms";
            SetStatus($"Ошибка сбора метрик: {ex.Message}");
        }
    }

    private void TxtSearchFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtFilterPlaceholder.Visibility = string.IsNullOrEmpty(TxtSearchFilter.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplySearchFilter();
    }

    private void ApplySearchFilter()
    {
        var q = TxtSearchFilter.Text.Trim();

        if (string.IsNullOrEmpty(q))
        {
            UpdateGridItemsSource(GridSessions, _allSessions, s => s.Id);
            UpdateGridItemsSource(GridConnections, _allConnections, c => c.Id);
            UpdateGridItemsSource(GridProcesses, _allProcesses, p => p.Pid);
            UpdateGridItemsSource(GridBases, _allBases, b => b.Name);
            UpdateGridItemsSource(GridDisks, _allDisks, d => d.Device);
            UpdateGridItemsSource(GridSystemProcesses, _allSystemProcs, p => p.Pid);
            TxtFilterCount.Text = string.Empty;
            return;
        }

        var filteredSessions = _allSessions.Where(s =>
            s.BaseName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            s.UserName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            s.AppId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            s.Host.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            s.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var filteredConnections = _allConnections.Where(c =>
            c.BaseName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            c.AppId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            c.Host.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var filteredProcesses = _allProcesses.Where(p =>
            p.Host.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.Pid.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var filteredBases = _allBases.Where(b =>
            b.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            b.Descr.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var filteredDisks = _allDisks.Where(d =>
            d.Device.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var filteredSystemProcs = _allSystemProcs.Where(p =>
            p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.Pid.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        UpdateGridItemsSource(GridSessions, filteredSessions, s => s.Id);
        UpdateGridItemsSource(GridConnections, filteredConnections, c => c.Id);
        UpdateGridItemsSource(GridProcesses, filteredProcesses, p => p.Pid);
        UpdateGridItemsSource(GridBases, filteredBases, b => b.Name);
        UpdateGridItemsSource(GridDisks, filteredDisks, d => d.Device);
        UpdateGridItemsSource(GridSystemProcesses, filteredSystemProcs, p => p.Pid);

        TxtFilterCount.Text = $"Найдено: сеансов {filteredSessions.Count}/{_allSessions.Count}, процессов {filteredProcesses.Count}/{_allProcesses.Count}";
    }

    private static void UpdateGridItemsSource<T>(DataGrid grid, IEnumerable<T> newItems, Func<T, object>? keySelector = null)
    {
        if (grid == null) return;

        // 1. Сохранение текущих правил сортировки из CollectionView
        var sortDescriptions = new List<SortDescription>();
        if (grid.ItemsSource != null)
        {
            var oldView = CollectionViewSource.GetDefaultView(grid.ItemsSource);
            if (oldView?.SortDescriptions != null)
            {
                sortDescriptions.AddRange(oldView.SortDescriptions);
            }
        }
        else if (grid.Items.SortDescriptions.Count > 0)
        {
            sortDescriptions.AddRange(grid.Items.SortDescriptions);
        }

        // 2. Сохранение направлений сортировки столбцов и их путей (стрелки ▲/▼ в заголовках)
        var colSorts = grid.Columns
            .Where(c => c.SortDirection.HasValue)
            .Select(c => (Column: c, Direction: c.SortDirection!.Value, Path: c.SortMemberPath))
            .ToList();

        // Защитный фоллбек: если SortDescriptions был пуст, но стрелка на заголовке активна
        if (sortDescriptions.Count == 0 && colSorts.Count > 0)
        {
            foreach (var cs in colSorts)
            {
                if (!string.IsNullOrEmpty(cs.Path))
                {
                    sortDescriptions.Add(new SortDescription(cs.Path, cs.Direction));
                }
            }
        }

        // 3. Сохранение ключа выделенной строки
        object? selectedKey = null;
        if (grid.SelectedItem is T selectedItem && keySelector != null)
        {
            selectedKey = keySelector(selectedItem);
        }

        // 4. Обновление ItemsSource
        grid.ItemsSource = newItems;

        // 5. Восстановление сортировки на новом CollectionView
        var newView = CollectionViewSource.GetDefaultView(grid.ItemsSource);
        if (newView != null && sortDescriptions.Count > 0)
        {
            using (newView.DeferRefresh())
            {
                newView.SortDescriptions.Clear();
                foreach (var sd in sortDescriptions)
                {
                    newView.SortDescriptions.Add(sd);
                }
            }

            foreach (var (col, dir, _) in colSorts)
            {
                col.SortDirection = dir;
            }
        }

        // 6. Восстановление выделенной строки
        if (selectedKey != null && keySelector != null)
        {
            foreach (var item in grid.Items)
            {
                if (item is T typedItem && Equals(keySelector(typedItem), selectedKey))
                {
                    grid.SelectedItem = item;
                    break;
                }
            }
        }
    }

    private string GeneratePrometheusText(
        IReadOnlyList<OneSSession> sessions,
        IReadOnlyList<OneSConnection> connections,
        IReadOnlyList<OneSLicense> licenses,
        IReadOnlyList<OneSProcess> processes,
        IReadOnlyDictionary<string, string> ibMap,
        OneSOptions opt,
        RemoteSystemMetrics sysMetrics,
        double durationSec)
    {
        var sb = new StringBuilder();
        var p = string.IsNullOrWhiteSpace(opt.Prefix) ? "ones_" : opt.Prefix;
        var host = string.IsNullOrWhiteSpace(opt.RasHost) ? "localhost" : opt.RasHost;

        // Service up and scrape duration
        sb.AppendLine($"# HELP {p}up Status of 1C RAS and cluster connection (1 = up, 0 = down)");
        sb.AppendLine($"# TYPE {p}up gauge");
        sb.AppendLine($"{p}up 1");

        sb.AppendLine($"# HELP {p}scrape_duration_seconds Duration of the 1C metrics scrape in seconds");
        sb.AppendLine($"# TYPE {p}scrape_duration_seconds gauge");
        sb.AppendLine($"{p}scrape_duration_seconds {durationSec:F4}");

        // 1. Sessions count
        if (ChkExpSession.IsChecked == true)
        {
            sb.AppendLine($"# HELP {p}sessions Number of active 1C sessions");
            sb.AppendLine($"# TYPE {p}sessions gauge");
            foreach (var grp in sessions.GroupBy(x => new { Base = ibMap.GetValueOrDefault(x.InfobaseId, x.InfobaseId), x.AppId }))
            {
                sb.AppendLine($"{p}sessions{{cluster_host=\"{host}\",base=\"{grp.Key.Base}\",app_id=\"{grp.Key.AppId}\"}} {grp.Count()}");
            }
        }

        // 2. Connections count
        if (ChkExpConnect.IsChecked == true)
        {
            sb.AppendLine($"# HELP {p}connections Number of active 1C connections");
            sb.AppendLine($"# TYPE {p}connections gauge");
            foreach (var grp in connections.GroupBy(x => new { Base = ibMap.GetValueOrDefault(x.InfobaseId, x.InfobaseId), x.AppId }))
            {
                sb.AppendLine($"{p}connections{{cluster_host=\"{host}\",base=\"{grp.Key.Base}\",app_id=\"{grp.Key.AppId}\"}} {grp.Count()}");
            }
        }

        // 3. Client licenses
        if (ChkExpClientLic.IsChecked == true)
        {
            sb.AppendLine($"# HELP {p}client_licenses Count of active 1C licenses");
            sb.AppendLine($"# TYPE {p}client_licenses gauge");
            foreach (var grp in licenses.GroupBy(x => new { x.Host, x.LicenseType, x.RmngrAddress }))
            {
                sb.AppendLine($"{p}client_licenses{{cluster_host=\"{host}\",license_type=\"{grp.Key.LicenseType}\",rmngr_address=\"{grp.Key.RmngrAddress}\"}} {grp.Count()}");
            }
        }

        // 4. Processes (Available Performance + Call Timings)
        if (ChkExpAvailablePerformance.IsChecked == true && processes.Count > 0)
        {
            sb.AppendLine($"# HELP {p}process_available_performance Available performance capacity score of 1C working process (rphost) for cluster load balancing (0-100+)");
            sb.AppendLine($"# TYPE {p}process_available_performance gauge");
            foreach (var proc in processes)
            {
                sb.AppendLine($"{p}process_available_performance{{cluster_host=\"{host}\",pid=\"{proc.Pid}\",type=\"rphost\"}} {proc.AvailablePerformance}");
            }
        }

        if (ChkExpProcesses.IsChecked == true && processes.Count > 0)
        {
            sb.AppendLine($"# HELP {p}process_avg_call_time_seconds Average duration of client call servicing in 1C working process (rphost) in seconds");
            sb.AppendLine($"# TYPE {p}process_avg_call_time_seconds gauge");
            foreach (var proc in processes)
            {
                sb.AppendLine($"{p}process_avg_call_time_seconds{{cluster_host=\"{host}\",pid=\"{proc.Pid}\",type=\"rphost\"}} {(proc.AvgCallTime / 1000.0):F4}");
            }

            sb.AppendLine($"# HELP {p}process_avg_db_call_time_seconds Average duration of database queries execution (DBMS latency) in 1C working process (rphost) in seconds");
            sb.AppendLine($"# TYPE {p}process_avg_db_call_time_seconds gauge");
            foreach (var proc in processes)
            {
                sb.AppendLine($"{p}process_avg_db_call_time_seconds{{cluster_host=\"{host}\",pid=\"{proc.Pid}\",type=\"rphost\"}} {(proc.AvgDbCallTime / 1000.0):F4}");
            }

            sb.AppendLine($"# HELP {p}process_avg_lock_call_time_seconds Average duration of lock manager acquisitions in 1C working process (rphost) in seconds");
            sb.AppendLine($"# TYPE {p}process_avg_lock_call_time_seconds gauge");
            foreach (var proc in processes)
            {
                sb.AppendLine($"{p}process_avg_lock_call_time_seconds{{cluster_host=\"{host}\",pid=\"{proc.Pid}\",type=\"rphost\"}} {(proc.AvgLockCallTime / 1000.0):F4}");
            }

            sb.AppendLine($"# HELP {p}process_avg_server_call_time_seconds Average duration of server-side 1C business logic execution (excluding DBMS and lock waits) in seconds");
            sb.AppendLine($"# TYPE {p}process_avg_server_call_time_seconds gauge");
            foreach (var proc in processes)
            {
                sb.AppendLine($"{p}process_avg_server_call_time_seconds{{cluster_host=\"{host}\",pid=\"{proc.Pid}\",type=\"rphost\"}} {(proc.AvgServerCallTime / 1000.0):F4}");
            }

            // OS process metrics (Memory and threads)
            if (sysMetrics.Processes.Count > 0)
            {
                var sysHost = !string.IsNullOrEmpty(sysMetrics.ServerHost) ? sysMetrics.ServerHost : host;
                sb.AppendLine($"# HELP {p}process_memory_bytes Working set memory of 1C processes (rphost, ragent, rmngr) in bytes");
                sb.AppendLine($"# TYPE {p}process_memory_bytes gauge");
                foreach (var op in sysMetrics.Processes)
                {
                    sb.AppendLine($"{p}process_memory_bytes{{host=\"{sysHost}\",pid=\"{op.Pid}\",process=\"{op.ProcessName}\"}} {op.WorkingSetBytes}");
                }

                sb.AppendLine($"# HELP {p}process_threads_count Thread count of 1C processes");
                sb.AppendLine($"# TYPE {p}process_threads_count gauge");
                foreach (var op in sysMetrics.Processes)
                {
                    sb.AppendLine($"{p}process_threads_count{{host=\"{sysHost}\",pid=\"{op.Pid}\",process=\"{op.ProcessName}\"}} {op.ThreadCount}");
                }
            }
        }

        // 5. Sessions detailed data telemetry
        if (ChkExpSessionsData.IsChecked == true && sessions.Count > 0)
        {
            sb.AppendLine($"# HELP {p}session_data_memory_current_bytes Current session memory usage in bytes");
            sb.AppendLine($"# TYPE {p}session_data_memory_current_bytes gauge");
            foreach (var s in sessions)
            {
                var baseName = ibMap.GetValueOrDefault(s.InfobaseId, s.InfobaseId);
                sb.AppendLine($"{p}session_data_memory_current_bytes{{cluster_host=\"{host}\",base=\"{baseName}\",user=\"{s.UserName}\",session_id=\"{s.Id}\"}} {s.MemoryCurrent}");
            }

            sb.AppendLine($"# HELP {p}session_data_cpu_time_total_seconds Total session CPU execution time in seconds");
            sb.AppendLine($"# TYPE {p}session_data_cpu_time_total_seconds gauge");
            foreach (var s in sessions)
            {
                var baseName = ibMap.GetValueOrDefault(s.InfobaseId, s.InfobaseId);
                sb.AppendLine($"{p}session_data_cpu_time_total_seconds{{cluster_host=\"{host}\",base=\"{baseName}\",user=\"{s.UserName}\",session_id=\"{s.Id}\"}} {(s.CpuTimeTotal / 1000.0):F3}");
            }
        }

        // 6. Scheduled jobs denied
        if (ChkExpScheduleJob.IsChecked == true)
        {
            sb.AppendLine($"# HELP {p}scheduled_jobs_denied Scheduled jobs lock status (1 = denied, 0 = active)");
            sb.AppendLine($"# TYPE {p}scheduled_jobs_denied gauge");
            foreach (var ib in ibMap)
            {
                sb.AppendLine($"{p}scheduled_jobs_denied{{cluster_host=\"{host}\",base=\"{ib.Value}\"}} 0");
            }
        }

        // 7. System CPU
        if (ChkExpCpu.IsChecked == true && sysMetrics.Success)
        {
            var sysHost = !string.IsNullOrEmpty(sysMetrics.ServerHost) ? sysMetrics.ServerHost : host;
            sb.AppendLine($"# HELP {p}cpu_utilization_percent Total CPU utilization percentage of server");
            sb.AppendLine($"# TYPE {p}cpu_utilization_percent gauge");
            sb.AppendLine($"{p}cpu_utilization_percent{{host=\"{sysHost}\"}} {sysMetrics.CpuPercent:F1}");
        }

        // 8. System Disks
        if (ChkExpDisk.IsChecked == true && sysMetrics.Disks.Count > 0)
        {
            var sysHost = !string.IsNullOrEmpty(sysMetrics.ServerHost) ? sysMetrics.ServerHost : host;
            sb.AppendLine($"# HELP {p}disk_total_bytes Total disk capacity in bytes");
            sb.AppendLine($"# TYPE {p}disk_total_bytes gauge");
            foreach (var d in sysMetrics.Disks)
            {
                sb.AppendLine($"{p}disk_total_bytes{{host=\"{sysHost}\",device=\"{d.Device}\"}} {d.TotalBytes}");
            }

            sb.AppendLine($"# HELP {p}disk_free_bytes Free disk space in bytes");
            sb.AppendLine($"# TYPE {p}disk_free_bytes gauge");
            foreach (var d in sysMetrics.Disks)
            {
                sb.AppendLine($"{p}disk_free_bytes{{host=\"{sysHost}\",device=\"{d.Device}\"}} {d.FreeBytes}");
            }

            sb.AppendLine($"# HELP {p}disk_used_percent Used disk space percentage");
            sb.AppendLine($"# TYPE {p}disk_used_percent gauge");
            foreach (var d in sysMetrics.Disks)
            {
                sb.AppendLine($"{p}disk_used_percent{{host=\"{sysHost}\",device=\"{d.Device}\"}} {d.UsedPercent:F1}");
            }
        }

        return sb.ToString();
    }

    private void AutoRefresh_Changed(object sender, RoutedEventArgs e)
    {
        if (AutoRefreshCheck.IsChecked == true)
        {
            _autoRefreshTimer.Start();
            SetStatus("Автообновление метрик ВКЛЮЧЕНО (интервал 10 с).");
        }
        else
        {
            _autoRefreshTimer.Stop();
            SetStatus("Автообновление метрик ВЫКЛЮЧЕНО.");
        }
    }

    private void CopyMetrics_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(TxtRawMetrics.Text))
        {
            Clipboard.SetText(TxtRawMetrics.Text);
            SetStatus("Текст метрик скопирован в буфер обмена.");
        }
        else
        {
            MessageBox.Show("Метрики еще не собраны. Нажмите «Запросить метрики».", "Информация", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ExportMetrics_Click(object sender, RoutedEventArgs e)
    {
        if (_allSessions.Count == 0 && _allConnections.Count == 0 && string.IsNullOrEmpty(TxtRawMetrics.Text))
        {
            MessageBox.Show("Данные для экспорта отсутствуют. Сначала нажмите «Запросить метрики».", "Информация", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Экспорт данных кластера 1С",
            Filter = "Таблица Excel / CSV с отборами (*.csv)|*.csv|Структурированные данные JSON (*.json)|*.json|Метрики Prometheus (*.prom;*.txt)|*.prom;*.txt|Все файлы (*.*)|*.*",
            FileName = $"ones_export_{DateTime.Now:yyyyMMdd_HHmmss}"
        };

        if (dlg.ShowDialog() != true) return;

        try
        {
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();

            if (ext == ".csv")
            {
                // Экспорт активной таблицы в CSV с учетом текущего поискового фильтра
                var sb = new StringBuilder();
                var selectedTabIndex = DataSubTabControl.SelectedIndex;

                if (selectedTabIndex == 1) // Соединения
                {
                    var items = GridConnections.ItemsSource as IEnumerable<ConnectionDisplayItem> ?? _allConnections;
                    sb.AppendLine("База данных;Тип соединения;Хост;ID соединения");
                    foreach (var c in items)
                    {
                        sb.AppendLine($"\"{EscapeCsv(c.BaseName)}\";\"{EscapeCsv(c.AppId)}\";\"{EscapeCsv(c.Host)}\";\"{EscapeCsv(c.Id)}\"");
                    }
                }
                else if (selectedTabIndex == 2) // Процессы 1С
                {
                    var items = GridProcesses.ItemsSource as IEnumerable<ProcessDisplayItem> ?? _allProcesses;
                    sb.AppendLine("Хост;PID;Процесс;Производительность (0-100);Память (МБ);Вызовы (мс);СУБД (мс);Блокировки (мс);Сервер (мс)");
                    foreach (var p in items)
                    {
                        sb.AppendLine($"\"{EscapeCsv(p.Host)}\";{p.Pid};\"{EscapeCsv(p.ProcessName)}\";{p.AvailablePerformance:F1};{p.WorkingSetMb:F1};{p.AvgCallTimeMs:F1};{p.AvgDbCallTimeMs:F1};{p.AvgLockCallTimeMs:F1};{p.AvgServerCallTimeMs:F1}");
                    }
                }
                else if (selectedTabIndex == 3) // Информационные базы
                {
                    var items = GridBases.ItemsSource as IEnumerable<BaseDisplayItem> ?? _allBases;
                    sb.AppendLine("Имя базы;ID / Описание");
                    foreach (var b in items)
                    {
                        sb.AppendLine($"\"{EscapeCsv(b.Name)}\";\"{EscapeCsv(b.Descr)}\"");
                    }
                }
                else if (selectedTabIndex == 4) // Диски и ОС хоста
                {
                    var items = GridDisks.ItemsSource as IEnumerable<DiskDisplayItem> ?? _allDisks;
                    sb.AppendLine("Диск / Том;Всего (ГБ);Свободно (ГБ);Занято (%)");
                    foreach (var d in items)
                    {
                        sb.AppendLine($"\"{EscapeCsv(d.Device)}\";{d.TotalGb:F1};{d.FreeGb:F1};{d.UsedPercent:F1}%");
                    }
                }
                else // Сеансы по умолчанию (tab 0)
                {
                    var items = GridSessions.ItemsSource as IEnumerable<SessionDisplayItem> ?? _allSessions;
                    sb.AppendLine("База данных;Пользователь;Клиент (AppId);Хост подключения;Память (МБ);CPU (с);Вызовы;СУБД (МБ);СУБД время (с);ID сеанса");
                    foreach (var s in items)
                    {
                        sb.AppendLine($"\"{EscapeCsv(s.BaseName)}\";\"{EscapeCsv(s.UserName)}\";\"{EscapeCsv(s.AppId)}\";\"{EscapeCsv(s.Host)}\";{s.MemoryMb:F1};{s.CpuTimeSec:F2};{s.CallsCount};{s.DbmsTrafficMb:F2};{s.DbmsDurationSec:F2};\"{EscapeCsv(s.Id)}\"");
                    }
                }

                // UTF-8 с BOM для прямого открытия в Microsoft Excel
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                SetStatus($"Таблица успешно экспортирована в Excel/CSV: {Path.GetFileName(dlg.FileName)}");
                MessageBox.Show($"Файл Excel/CSV успешно сохранен:\n{Path.GetFileName(dlg.FileName)}", "Экспорт завершен", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (ext == ".json")
            {
                // Экспорт в JSON с учетом фильтров
                var currentSessions = GridSessions.ItemsSource as IEnumerable<SessionDisplayItem> ?? _allSessions;
                var currentConnections = GridConnections.ItemsSource as IEnumerable<ConnectionDisplayItem> ?? _allConnections;
                var currentProcesses = GridProcesses.ItemsSource as IEnumerable<ProcessDisplayItem> ?? _allProcesses;
                var currentBases = GridBases.ItemsSource as IEnumerable<BaseDisplayItem> ?? _allBases;

                var exportPayload = new
                {
                    ExportTimestamp = DateTime.Now,
                    FilterQuery = TxtSearchFilter.Text.Trim(),
                    ClusterHost = TxtRasHost.Text.Trim(),
                    ClusterPort = TxtRasPort.Text.Trim(),
                    SessionsCount = currentSessions.Count(),
                    ConnectionsCount = currentConnections.Count(),
                    ProcessesCount = currentProcesses.Count(),
                    Sessions = currentSessions,
                    Connections = currentConnections,
                    Processes = currentProcesses,
                    Infobases = currentBases
                };

                var jsonStr = JsonSerializer.Serialize(exportPayload, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(dlg.FileName, jsonStr, Encoding.UTF8);
                SetStatus($"Данные кластера экспортированы в JSON: {Path.GetFileName(dlg.FileName)}");
                MessageBox.Show($"Файл JSON успешно сохранен:\n{Path.GetFileName(dlg.FileName)}", "Экспорт завершен", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                // Экспорт сырого Prometheus
                File.WriteAllText(dlg.FileName, TxtRawMetrics.Text, Encoding.UTF8);
                SetStatus($"Метрики Prometheus сохранены: {Path.GetFileName(dlg.FileName)}");
                MessageBox.Show($"Файл метрик успешно сохранен:\n{Path.GetFileName(dlg.FileName)}", "Экспорт завершен", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка при экспорте файла: {ex.Message}", "Ошибка экспорта", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string EscapeCsv(string val) => val?.Replace("\"", "\"\"") ?? string.Empty;

    private void OpenBrowser_Click(object sender, RoutedEventArgs e)
    {
        var host = !string.IsNullOrWhiteSpace(TxtServerHost.Text) ? TxtServerHost.Text.Trim() : "localhost";
        if (host is "*" or "0.0.0.0" or "+") host = "localhost";
        var port = int.TryParse(TxtServerPort.Text, out var p) ? p : 9091;
        var url = $"http://{host}:{port}/metrics";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось открыть браузер: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    #endregion

    #region Service Management & Status

    private void UpdateServiceStatus()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            var status = sc.Status;
            switch (status)
            {
                case ServiceControllerStatus.Running:
                    DotServiceStatus.Fill = (Brush)FindResource("SuccessGreen");
                    TxtServiceStatus.Text = "Служба: Работает";
                    BadgeServiceStatus.BorderBrush = (Brush)FindResource("SuccessGreen");
                    TxtServiceDetailStatus.Text = "Служба Windows OneSPrometheusExporter активна и собирает метрики (Статус: Running).";
                    TxtServiceDetailStatus.Foreground = (Brush)FindResource("SuccessGreen");
                    break;
                case ServiceControllerStatus.Stopped:
                    DotServiceStatus.Fill = (Brush)FindResource("WarningAmber");
                    TxtServiceStatus.Text = "Служба: Остановлена";
                    BadgeServiceStatus.BorderBrush = (Brush)FindResource("WarningAmber");
                    TxtServiceDetailStatus.Text = "Служба Windows установлена, но сейчас остановлена (Статус: Stopped).";
                    TxtServiceDetailStatus.Foreground = (Brush)FindResource("WarningAmber");
                    break;
                default:
                    DotServiceStatus.Fill = (Brush)FindResource("EmberDiode");
                    TxtServiceStatus.Text = $"Служба: {status}";
                    BadgeServiceStatus.BorderBrush = (Brush)FindResource("HairlineBorder");
                    TxtServiceDetailStatus.Text = $"Служба Windows в переходном состоянии: {status}";
                    TxtServiceDetailStatus.Foreground = (Brush)FindResource("Vapor");
                    break;
            }
        }
        catch
        {
            DotServiceStatus.Fill = (Brush)FindResource("MidAsh");
            TxtServiceStatus.Text = "Служба: Не установлена";
            BadgeServiceStatus.BorderBrush = (Brush)FindResource("HairlineBorder");
            TxtServiceDetailStatus.Text = "Служба Windows OneSPrometheusExporter не установлена в системе.";
            TxtServiceDetailStatus.Foreground = (Brush)FindResource("MidAsh");
        }
    }

    private void InstallService_Click(object sender, RoutedEventArgs e)
    {
        RunScriptElevated("INSTALL_SERVICE.ps1");
    }

    private void StartService_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            UpdateServiceStatus();
            SetStatus("Служба OneSPrometheusExporter успешно запущена.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка запуска службы: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void StopService_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
            UpdateServiceStatus();
            SetStatus("Служба OneSPrometheusExporter успешно остановлена.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка остановки службы: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RestartService_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            if (sc.Status == ServiceControllerStatus.Running)
            {
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
            }
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            UpdateServiceStatus();
            SetStatus("Служба OneSPrometheusExporter успешно перезапущена.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка перезапуска службы: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UninstallService_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show("Вы действительно хотите удалить службу Windows OneSPrometheusExporter?", "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result == MessageBoxResult.Yes)
        {
            RunScriptElevated("UNINSTALL_SERVICE.ps1");
        }
    }

    private void RunScriptElevated(string scriptName)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "scripts", scriptName),
            Path.Combine(AppContext.BaseDirectory, "..", "Service", "scripts", scriptName),
            Path.Combine(AppContext.BaseDirectory, "..", "Service", scriptName),
            Path.Combine(AppContext.BaseDirectory, "..", "scripts", scriptName),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "scripts", scriptName),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "scripts", scriptName)
        };

        var scriptPath = candidates.FirstOrDefault(File.Exists);

        if (string.IsNullOrEmpty(scriptPath))
        {
            MessageBox.Show($"Скрипт {scriptName} не найден в каталогах службы или проекта!", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi);
            SetStatus($"Скрипт {scriptName} запущен с правами администратора.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Сбой запуска скрипта: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    #endregion

    #region Logging & Retention

    private void EnforceLogRetention_Click(object sender, RoutedEventArgs e)
    {
        var logsDir = GetLogsDirectory();
        if (!Directory.Exists(logsDir))
        {
            MessageBox.Show("Каталог логов пока пуст или отсутствует.", "Информация", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var retainedDays = int.TryParse(TxtLogRetainedDays.Text, out var rd) ? rd : 30;
        var maxTotalMb = int.TryParse(TxtLogMaxTotalSizeMb.Text, out var mts) ? mts : 500;

        var res = LogRetentionManager.EnforceRetention(logsDir, retainedDays, maxTotalMb);
        MessageBox.Show($"Регламентная очистка логов завершена:\n• Удалено устаревших (> {retainedDays} дн.): {res.DeletedExpiredCount}\n• Удалено избыточных по лимиту ({maxTotalMb} МБ): {res.DeletedOversizeCount}\n• Освобождено: {res.FreedBytes / (1024.0 * 1024.0):F2} МБ",
            "Очистка логов", MessageBoxButton.OK, MessageBoxImage.Information);

        RefreshLogs();
        SetStatus($"Ротация логов выполнена: освобождено {res.FreedBytes / (1024.0 * 1024.0):F2} МБ");
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        var logsDir = GetLogsDirectory();
        if (Directory.Exists(logsDir))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", logsDir) { UseShellExecute = true });
        }
        else
        {
            MessageBox.Show("Каталог логов (logs/) пока не создан.", "Информация", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private string GetLogsDirectory()
    {
        var logsDir = Path.Combine(AppContext.BaseDirectory, "logs");
        if (!Directory.Exists(logsDir) && !string.IsNullOrEmpty(_configPath))
        {
            var configDir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(configDir))
            {
                var candidate = Path.Combine(configDir, "logs");
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        return logsDir;
    }

    private void CopyYaml_Click(object sender, RoutedEventArgs e)
    {
        var host = !string.IsNullOrWhiteSpace(TxtServerHost.Text) ? TxtServerHost.Text.Trim() : "localhost";
        if (host is "*" or "0.0.0.0" or "+") host = "localhost";
        var port = int.TryParse(TxtServerPort.Text, out var p) ? p : 9091;
        var yaml = $@"scrape_configs:
  - job_name: '1c-cluster-exporter'
    scrape_interval: 15s
    scrape_timeout: 10s
    metrics_path: '/metrics'
    static_configs:
      - targets: ['{host}:{port}']
        labels:
          environment: 'production'
          cluster: 'main_1c'";
        Clipboard.SetText(yaml);
        SetStatus("Конфигурация scrape_configs для Prometheus скопирована в буфер обмена.");
    }

    private void CopyLogs_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(TxtServiceLogs.Text))
        {
            Clipboard.SetText(TxtServiceLogs.Text);
            SetStatus("Журнал службы скопирован в буфер обмена.");
        }
    }

    private void RefreshLogs_Click(object sender, RoutedEventArgs e)
    {
        RefreshLogs();
    }

    private void ClearLogsView_Click(object sender, RoutedEventArgs e)
    {
        TxtServiceLogs.Text = string.Empty;
    }

    private void RefreshLogs()
    {
        try
        {
            var logsDir = GetLogsDirectory();
            if (!Directory.Exists(logsDir))
            {
                TxtLogFileInfo.Text = "Каталог logs/ пока не создан";
                TxtServiceLogs.Text = $"[{DateTime.Now:HH:mm:ss}] [INF] Инициализация журнала событий...\n[{DateTime.Now:HH:mm:ss}] [INF] Файлы журнала *.log в каталоге 'logs/' пока не созданы.\n[{DateTime.Now:HH:mm:ss}] [INF] Записи появятся автоматически после запуска службы или выполнения первого запроса к RAS.";
                return;
            }

            var di = new DirectoryInfo(logsDir);
            var lastLog = di.GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (lastLog == null)
            {
                TxtLogFileInfo.Text = "Файлы *.log в logs/ отсутствуют";
                TxtServiceLogs.Text = $"[{DateTime.Now:HH:mm:ss}] [INF] Каталог логов обнаружен (logs/).\n[{DateTime.Now:HH:mm:ss}] [INF] Файлы журнала *.log пока не созданы.\n[{DateTime.Now:HH:mm:ss}] [INF] Запустите службу OneSPrometheusExporter или выполните «Запросить метрики».";
                return;
            }

            var sizeKb = lastLog.Length / 1024.0;
            var sizeStr = sizeKb > 1024 ? $"{sizeKb / 1024.0:F2} МБ" : $"{sizeKb:F1} КБ";
            TxtLogFileInfo.Text = $"Файл: {lastLog.Name} ({sizeStr}) • Изменен: {lastLog.LastWriteTime:HH:mm:ss}";

            using var fs = new FileStream(lastLog.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var content = reader.ReadToEnd();

            var lines = content.Split('\n');
            var lastLines = lines.Skip(Math.Max(0, lines.Length - 100));
            TxtServiceLogs.Text = string.Join("\n", lastLines);
            TxtServiceLogs.ScrollToEnd();
        }
        catch (Exception ex)
        {
            TxtLogFileInfo.Text = "Ошибка чтения журнала";
            TxtServiceLogs.Text = $"[{DateTime.Now:HH:mm:ss}] [ERR] Ошибка чтения журнала логов: {ex.Message}";
        }
    }

    private void SetStatus(string msg)
    {
        TxtStatus.Text = $"{DateTime.Now:HH:mm:ss} — {msg}";
    }

    #endregion
}
