namespace OneSPrometheusExporter.Core;

public sealed class ExportersOptions
{
    public const string SectionName = "Exporters";

    public bool ClientLic { get; set; } = true;
    public bool AvailablePerformance { get; set; } = true;
    public bool Session { get; set; } = true;
    public bool Connect { get; set; } = true;
    public bool Processes { get; set; } = true;
    public bool SessionsData { get; set; } = true;
    public bool ScheduleJob { get; set; } = true;
    public bool Cpu { get; set; } = true;
    public bool Disk { get; set; } = true;
}
