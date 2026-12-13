using FluentAssertions;
using OneSPrometheusExporter.Core;
using Xunit;

namespace OneSPrometheusExporter.Tests;

public sealed class RemoteSystemHardwareCollectorTests
{
    [Fact]
    public void ParsePrometheusMetrics_ValidExposition_ParsesAllSystemMetricsCorrectly()
    {
        var raw = """
            # HELP ones_cpu_utilization_percent Total CPU utilization percentage of the host
            # TYPE ones_cpu_utilization_percent gauge
            ones_cpu_utilization_percent{host="LAB-S-APP12"} 9.21685

            # HELP ones_disk_total_bytes Total disk space in bytes
            # TYPE ones_disk_total_bytes gauge
            ones_disk_total_bytes{host="LAB-S-APP12",device="C:"} 128321581056
            ones_disk_total_bytes{host="LAB-S-APP12",device="D:"} 418756161536

            # HELP ones_disk_free_bytes Free disk space in bytes
            # TYPE ones_disk_free_bytes gauge
            ones_disk_free_bytes{host="LAB-S-APP12",device="C:"} 39769092096
            ones_disk_free_bytes{host="LAB-S-APP12",device="D:"} 147069857792

            # HELP ones_disk_used_percent Used disk space percentage
            # TYPE ones_disk_used_percent gauge
            ones_disk_used_percent{host="LAB-S-APP12",device="C:"} 69.008
            ones_disk_used_percent{host="LAB-S-APP12",device="D:"} 64.879

            # HELP ones_process_memory_bytes OS working set memory for 1C processes (rphost, ragent, rmngr)
            # TYPE ones_process_memory_bytes gauge
            ones_process_memory_bytes{host="LAB-S-APP12",pid="23340",proc_name="rphost"} 1058697216
            ones_process_memory_bytes{host="LAB-S-APP12",pid="6576",proc_name="ragent"} 74780672

            # HELP ones_process_threads_count Thread count for 1C processes
            # TYPE ones_process_threads_count gauge
            ones_process_threads_count{host="LAB-S-APP12",pid="23340",proc_name="rphost"} 48
            ones_process_threads_count{host="LAB-S-APP12",pid="6576",proc_name="ragent"} 16
            """;

        var result = RemoteSystemHardwareCollector.ParsePrometheusMetrics("lab-s-app12", raw);

        result.Success.Should().BeTrue();
        result.ServerHost.Should().Be("LAB-S-APP12");
        result.CpuPercent.Should().BeApproximately(9.21685, 0.001);
        result.Disks.Should().HaveCount(2);

        var cDrive = result.Disks.First(d => d.Device == "C:");
        cDrive.TotalBytes.Should().Be(128321581056);
        cDrive.FreeBytes.Should().Be(39769092096);
        cDrive.UsedPercent.Should().BeApproximately(69.008, 0.001);

        result.Processes.Should().HaveCount(2);
        var rphost = result.Processes.First(p => p.Pid == 23340);
        rphost.ProcessName.Should().Be("rphost");
        rphost.WorkingSetBytes.Should().Be(1058697216);
        rphost.ThreadCount.Should().Be(48);

        var ragent = result.Processes.First(p => p.Pid == 6576);
        ragent.ProcessName.Should().Be("ragent");
        ragent.WorkingSetBytes.Should().Be(74780672);
        ragent.ThreadCount.Should().Be(16);
    }
}
