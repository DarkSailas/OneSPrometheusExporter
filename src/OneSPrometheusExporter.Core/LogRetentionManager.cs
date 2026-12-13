namespace OneSPrometheusExporter.Core;

using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;

/// <summary>
/// Результат выполнения регламентной очистки и ротации логов.
/// </summary>
public sealed record LogRetentionResult(int DeletedExpiredCount, int DeletedOversizeCount, long FreedBytes);

/// <summary>
/// Менеджер регламентного контроля объема логов на диске и ротации устаревших записей.
/// </summary>
public static class LogRetentionManager
{
    /// <summary>
    /// Проверяет каталог логов, удаляет файлы старше указанного срока (по умолчанию 30 дней)
    /// и контролирует суммарный лимит дискового пространства (по умолчанию 500 МБ).
    /// </summary>
    public static LogRetentionResult EnforceRetention(string logDirectory, int retainedDays, int maxTotalSizeMb, ILogger? logger = null)
    {
        int deletedExpired = 0;
        int deletedOversize = 0;
        long freedBytes = 0;

        try
        {
            if (!Directory.Exists(logDirectory))
            {
                return new LogRetentionResult(0, 0, 0);
            }

            var di = new DirectoryInfo(logDirectory);
            var logFiles = di.GetFiles("*.log")
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();

            if (logFiles.Count == 0)
            {
                return new LogRetentionResult(0, 0, 0);
            }

            // 1. Удаление файлов старше RetainedDays (по умолчанию 30 дней = 1 месяц)
            var safeRetainedDays = Math.Max(1, retainedDays);
            var cutoffUtc = DateTime.UtcNow.AddDays(-safeRetainedDays);

            foreach (var file in logFiles.ToList())
            {
                if (file.LastWriteTimeUtc < cutoffUtc)
                {
                    try
                    {
                        var len = file.Length;
                        file.Delete();
                        logFiles.Remove(file);
                        deletedExpired++;
                        freedBytes += len;
                        logger?.LogInformation("Удален устаревший лог-файл (> {Days} дн.): {Name} ({SizeKb:F1} КБ)",
                            safeRetainedDays, file.Name, len / 1024.0);
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(ex, "Не удалось удалить устаревший лог-файл: {Name}", file.Name);
                    }
                }
            }

            // 2. Контроль суммарного объема (по умолчанию 500 МБ): удаление старейших файлов
            var safeMaxTotalBytes = (long)Math.Max(10, maxTotalSizeMb) * 1024 * 1024;
            long currentTotalBytes = logFiles.Sum(f => f.Length);

            while (currentTotalBytes > safeMaxTotalBytes && logFiles.Count > 1)
            {
                var oldest = logFiles[0];
                try
                {
                    var len = oldest.Length;
                    oldest.Delete();
                    logFiles.RemoveAt(0);
                    deletedOversize++;
                    freedBytes += len;
                    currentTotalBytes -= len;
                    logger?.LogInformation("Превышен лимит логов ({MaxMb} МБ). Удален старейший лог: {Name} ({SizeMb:F1} МБ)",
                        maxTotalSizeMb, oldest.Name, len / (1024.0 * 1024.0));
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Не удалось удалить старейший лог-файл при контроле размера: {Name}", oldest.Name);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Ошибка при выполнении регламентной ротации логов в {Dir}", logDirectory);
        }

        return new LogRetentionResult(deletedExpired, deletedOversize, freedBytes);
    }
}
