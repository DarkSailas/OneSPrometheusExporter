using System.Text;
using Microsoft.Extensions.Options;
using OneSPrometheusExporter.Core;
using OneSPrometheusExporter.Metrics;
using OneSPrometheusExporter.Service;
using Prometheus;
using Serilog;
using Serilog.Events;

// 1. Register codepages for Windows-1251 and CP866
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

var builder = WebApplication.CreateBuilder(args);

// 2. Configure Windows Service hosting
builder.Host.UseWindowsService();

// 3. Configure logging with retention limits from appsettings.json
var loggingOptions = builder.Configuration.GetSection(LoggingOptions.SectionName).Get<LoggingOptions>() ?? new LoggingOptions();
var logDir = Path.IsPathRooted(loggingOptions.Directory)
    ? loggingOptions.Directory
    : Path.Combine(AppContext.BaseDirectory, loggingOptions.Directory);

Directory.CreateDirectory(logDir);

// Perform initial retention & disk cleanup before starting logger
LogRetentionManager.EnforceRetention(logDir, loggingOptions.RetainedDays, loggingOptions.MaxTotalSizeMb);

var minLevel = loggingOptions.LogLevel.Equals("Debug", StringComparison.OrdinalIgnoreCase) ? LogEventLevel.Debug :
               loggingOptions.LogLevel.Equals("Warning", StringComparison.OrdinalIgnoreCase) ? LogEventLevel.Warning :
               loggingOptions.LogLevel.Equals("Error", StringComparison.OrdinalIgnoreCase) ? LogEventLevel.Error :
               LogEventLevel.Information;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Is(minLevel)
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        path: Path.Combine(logDir, "exporter-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: Math.Max(1, loggingOptions.RetainedDays),
        fileSizeLimitBytes: (long)Math.Max(1, loggingOptions.MaxFileSizeMb) * 1024 * 1024,
        rollOnFileSizeLimit: true,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

builder.Host.UseSerilog();

// 4. Configure port
var port = builder.Configuration.GetValue<int>("Server:Port", 9091);
builder.WebHost.UseUrls($"http://*:{port}");

// 5. Register Services & Workers
builder.Services.Configure<OneSOptions>(builder.Configuration.GetSection(OneSOptions.SectionName));
builder.Services.Configure<LoggingOptions>(builder.Configuration.GetSection(LoggingOptions.SectionName));
builder.Services.Configure<ExportersOptions>(builder.Configuration.GetSection(ExportersOptions.SectionName));
builder.Services.AddSingleton<IRacClient, RacClient>();
builder.Services.AddSingleton<OneSMetricsCollector>();
builder.Services.AddHostedService<LogRetentionWorker>();

var app = builder.Build();

var collector = app.Services.GetRequiredService<OneSMetricsCollector>();

// 6. Hook Prometheus before-collect callback
Prometheus.Metrics.DefaultRegistry.AddBeforeCollectCallback(async (cancel) =>
{
    await collector.UpdateMetricsAsync(cancel).ConfigureAwait(false);
});

// 7. Map Endpoints
app.MapMetrics();

app.MapGet("/", () => Results.Text(
    "<h1>1C Prometheus Exporter (.NET 10)</h1><p>Endpoints: <a href='/metrics'>/metrics</a> | <a href='/healthz'>/healthz</a></p>",
    "text/html"));

app.MapGet("/healthz", () => Results.Ok(new
{
    status = "Healthy",
    server = Environment.MachineName,
    framework = Environment.Version.ToString(),
    time = DateTimeOffset.UtcNow
}));

Log.Information("Starting OneSPrometheusExporter on port {Port} (Logs: {Dir}, Retained: {Days}d, MaxSize: {Mb}MB)...",
    port, logDir, loggingOptions.RetainedDays, loggingOptions.MaxTotalSizeMb);

try
{
    await app.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "OneSPrometheusExporter terminated unexpectedly");
}
finally
{
    await Log.CloseAndFlushAsync();
}
