namespace OneSPrometheusExporter.Core;

/// <summary>
/// Настройки логирования и автоматической ротации/очистки дискового пространства логов.
/// </summary>
public sealed class LoggingOptions
{
    public const string SectionName = "Logging";

    /// <summary>Относительный или абсолютный каталог хранения логов (по умолчанию "logs")</summary>
    public string Directory { get; set; } = "logs";

    /// <summary>Срок хранения файлов логов в днях (по умолчанию 30 дней = 1 месяц)</summary>
    public int RetainedDays { get; set; } = 30;

    /// <summary>Максимальный суммарный объем всех файлов логов в МБ (по умолчанию 500 МБ, при превышении удаляются старейшие)</summary>
    public int MaxTotalSizeMb { get; set; } = 500;

    /// <summary>Максимальный размер одного файла лога в МБ до разделения/ротации (по умолчанию 20 МБ)</summary>
    public int MaxFileSizeMb { get; set; } = 20;

    /// <summary>Минимальный уровень логирования (Information, Debug, Warning, Error)</summary>
    public string LogLevel { get; set; } = "Information";
}
