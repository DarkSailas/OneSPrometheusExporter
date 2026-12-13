namespace OneSPrometheusExporter.Tests;

using System;
using System.IO;
using FluentAssertions;
using OneSPrometheusExporter.Core;
using Xunit;

public class LogRetentionManagerTests : IDisposable
{
    private readonly string _testDir;

    public LogRetentionManagerTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "OneSPromTestLogs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, true);
            }
        }
        catch { }
    }

    [Fact]
    public void EnforceRetention_ShouldDeleteFiles_OlderThanRetainedDays()
    {
        // Arrange
        var oldFile = Path.Combine(_testDir, "exporter-20260101.log");
        var newFile = Path.Combine(_testDir, "exporter-20260907.log");

        File.WriteAllText(oldFile, "Old log contents");
        File.WriteAllText(newFile, "New log contents");

        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-45));
        File.SetLastWriteTimeUtc(newFile, DateTime.UtcNow.AddMinutes(-5));

        // Act
        var result = LogRetentionManager.EnforceRetention(_testDir, retainedDays: 30, maxTotalSizeMb: 500);

        // Assert
        result.DeletedExpiredCount.Should().Be(1);
        File.Exists(oldFile).Should().BeFalse();
        File.Exists(newFile).Should().BeTrue();
    }

    [Fact]
    public void EnforceRetention_ShouldDeleteOldestFiles_WhenTotalSizeExceedsBudget()
    {
        // Arrange: limit 1 MB, create 3 files of 600 KB each (total 1.8 MB)
        var file1 = Path.Combine(_testDir, "exporter-file1.log");
        var file2 = Path.Combine(_testDir, "exporter-file2.log");
        var file3 = Path.Combine(_testDir, "exporter-file3.log");

        var dummyData = new byte[600 * 1024];
        File.WriteAllBytes(file1, dummyData);
        File.WriteAllBytes(file2, dummyData);
        File.WriteAllBytes(file3, dummyData);

        File.SetLastWriteTimeUtc(file1, DateTime.UtcNow.AddHours(-3));
        File.SetLastWriteTimeUtc(file2, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(file3, DateTime.UtcNow.AddHours(-1));

        // Act: max total size 10 MB (safe limit clamped at 10 MB in implementation)
        // Let's create files totaling 15 MB to test exceeding 10 MB limit
        var largeData = new byte[6 * 1024 * 1024]; // 6 MB
        File.WriteAllBytes(file1, largeData);
        File.WriteAllBytes(file2, largeData);
        File.WriteAllBytes(file3, largeData); // total 18 MB > 10 MB

        var result = LogRetentionManager.EnforceRetention(_testDir, retainedDays: 30, maxTotalSizeMb: 10);

        // Assert: file1 (oldest) should be deleted
        result.DeletedOversizeCount.Should().BeGreaterThanOrEqualTo(1);
        File.Exists(file1).Should().BeFalse();
        File.Exists(file3).Should().BeTrue();
    }

    [Fact]
    public void EnforceRetention_ShouldHandleNonExistentDirectory_Gracefully()
    {
        var nonExistent = Path.Combine(_testDir, "non_existent_folder");
        var result = LogRetentionManager.EnforceRetention(nonExistent, retainedDays: 30, maxTotalSizeMb: 500);

        result.DeletedExpiredCount.Should().Be(0);
        result.DeletedOversizeCount.Should().Be(0);
    }
}
