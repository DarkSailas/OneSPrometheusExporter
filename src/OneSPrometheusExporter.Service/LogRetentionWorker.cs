namespace OneSPrometheusExporter.Service;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OneSPrometheusExporter.Core;

/// <summary>
/// Фоновый сервис регламентного контроля объема дискового пространства и возраста логов.
/// </summary>
public sealed class LogRetentionWorker(IOptions<LoggingOptions> options, ILogger<LogRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Небольшая начальная пауза перед первым периодическим запуском
        await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var opt = options.Value;
                var logDir = Path.IsPathRooted(opt.Directory)
                    ? opt.Directory
                    : Path.Combine(AppContext.BaseDirectory, opt.Directory);

                var res = LogRetentionManager.EnforceRetention(logDir, opt.RetainedDays, opt.MaxTotalSizeMb, logger);
                if (res.DeletedExpiredCount > 0 || res.DeletedOversizeCount > 0)
                {
                    logger.LogInformation("Регламентная ротация логов: удалено {Expired} устаревших и {Oversize} избыточных файлов, освобождено {Mb:F2} МБ",
                        res.DeletedExpiredCount, res.DeletedOversizeCount, res.FreedBytes / (1024.0 * 1024.0));
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Ошибка при периодической проверке ротации логов");
            }

            // Повторная проверка каждый 1 час
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken).ConfigureAwait(false);
        }
    }
}
