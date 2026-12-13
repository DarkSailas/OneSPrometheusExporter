using FluentAssertions;
using OneSPrometheusExporter.Core;
using Xunit;

namespace OneSPrometheusExporter.Tests;

public sealed class RacParserTests
{
    [Fact]
    public void ParseBlocks_ValidMultiBlockOutput_ReturnsParsedDictionaries()
    {
        var raw = """
            cluster                         : 5c4602fc-f704-11e8-fa8d-005056031e96
            host                            : lab-s-app12
            port                            : 1541
            name                            : "ProdCluster"

            cluster                         : 6e991200-a1b2-44c3-8899-112233445566
            host                            : lab-s-app13
            port                            : 1541
            name                            : "DevCluster"
            """;

        var blocks = RacParser.ParseBlocks(raw);

        blocks.Should().HaveCount(2);
        blocks[0]["cluster"].Should().Be("5c4602fc-f704-11e8-fa8d-005056031e96");
        blocks[0]["host"].Should().Be("lab-s-app12");
        blocks[0]["port"].Should().Be("1541");
        blocks[0]["name"].Should().Be("ProdCluster");

        blocks[1]["cluster"].Should().Be("6e991200-a1b2-44c3-8899-112233445566");
        blocks[1]["name"].Should().Be("DevCluster");
    }

    [Fact]
    public void ParseBlocks_SessionOutput_CorrectlyParsesAppIdAndInfobase()
    {
        var raw = """
            session                         : a03b41d2-0001-4433-8822-aabbccddeeff
            session-id                      : 45912
            infobase                        : 98765432-1111-2222-3333-444455556666
            app-id                          : 1CV8C
            user-name                       : "Иванов И.И."
            host                            : app12-node1
            """;

        var blocks = RacParser.ParseBlocks(raw);

        blocks.Should().HaveCount(1);
        blocks[0]["session-id"].Should().Be("45912");
        blocks[0]["app-id"].Should().Be("1CV8C");
        blocks[0]["user-name"].Should().Be("Иванов И.И.");
        blocks[0]["host"].Should().Be("app12-node1");
    }

    [Fact]
    public void ParseDouble_ValidAndInvalidValues_ReturnsExpected()
    {
        RacParser.ParseDouble("123.45").Should().Be(123.45);
        RacParser.ParseDouble("0.001").Should().Be(0.001);
        RacParser.ParseDouble(null, 42.0).Should().Be(42.0);
        RacParser.ParseDouble("invalid", 10.0).Should().Be(10.0);
    }

    [Fact]
    public void ParseInt_ValidAndInvalidValues_ReturnsExpected()
    {
        RacParser.ParseInt("1545").Should().Be(1545);
        RacParser.ParseInt(null, 9091).Should().Be(9091);
        RacParser.ParseInt("invalid", -1).Should().Be(-1);
    }

    [Fact]
    public void ParseLong_ValidAndInvalidValues_ReturnsExpected()
    {
        RacParser.ParseLong("10737418240").Should().Be(10737418240L);
        RacParser.ParseLong(null, 500L).Should().Be(500L);
        RacParser.ParseLong("invalid", -1L).Should().Be(-1L);
    }

    [Fact]
    public void ParseBool_ValidAndInvalidValues_ReturnsExpected()
    {
        RacParser.ParseBool("yes").Should().BeTrue();
        RacParser.ParseBool("true").Should().BeTrue();
        RacParser.ParseBool("1").Should().BeTrue();
        RacParser.ParseBool("on").Should().BeTrue();
        RacParser.ParseBool("no").Should().BeFalse();
        RacParser.ParseBool("false").Should().BeFalse();
        RacParser.ParseBool(null, false).Should().BeFalse();
    }

    [Theory]
    [InlineData("Администратор кластера: Главный бухгалтер (DemoApp)")]
    [InlineData("Благовисная И.В.")]
    [InlineData("Прокуроры")]
    [InlineData("Майоров С.М.")]
    [InlineData("user-name: \"Отдел кадров\"")]
    public void DecodeRacOutput_Cp866BytesWithAutoOr1251_DecodesCorrectRussianText(string original)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var enc866 = System.Text.Encoding.GetEncoding("cp866");
        var bytes = enc866.GetBytes(original);

        // Auto mode
        var decodedAuto = RacClient.DecodeRacOutput(bytes, "auto");
        decodedAuto.Should().Be(original);

        // Auto-correct mode when windows-1251 was configured but console sent cp866
        var decoded1251Configured = RacClient.DecodeRacOutput(bytes, "windows-1251");
        decoded1251Configured.Should().Be(original);
    }

    [Fact]
    public void DecodeRacOutput_Windows1251Bytes_DecodesCorrectRussianText()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var enc1251 = System.Text.Encoding.GetEncoding("windows-1251");
        var original = "Пользователь базы: Сидоров С.С.";
        var bytes = enc1251.GetBytes(original);

        var decoded = RacClient.DecodeRacOutput(bytes, "auto");
        decoded.Should().Be(original);
    }

    [Fact]
    public void DecodeRacOutput_Utf8Bytes_DecodesCorrectRussianText()
    {
        var original = "Информационная база: Управление торговлей 11";
        var bytes = System.Text.Encoding.UTF8.GetBytes(original);

        var decoded = RacClient.DecodeRacOutput(bytes, "auto");
        decoded.Should().Be(original);
    }
}
