using System.Globalization;

namespace OneSPrometheusExporter.Core;

public static class RacParser
{
    public static List<Dictionary<string, string>> ParseBlocks(string rawOutput)
    {
        var result = new List<Dictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return result;
        }

        var currentBlock = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(rawOutput);

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmedLine = line.Trim();
            if (trimmedLine.Length == 0)
            {
                if (currentBlock.Count > 0)
                {
                    result.Add(currentBlock);
                    currentBlock = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                continue;
            }

            var colonIndex = trimmedLine.IndexOf(':');
            if (colonIndex > 0)
            {
                var key = trimmedLine[..colonIndex].Trim();
                var value = colonIndex < trimmedLine.Length - 1
                    ? trimmedLine[(colonIndex + 1)..].Trim().Trim('"')
                    : string.Empty;

                currentBlock[key] = value;
            }
        }

        if (currentBlock.Count > 0)
        {
            result.Add(currentBlock);
        }

        return result;
    }

    public static double ParseDouble(string? value, double defaultValue = 0.0)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultValue;
    }

    public static int ParseInt(string? value, int defaultValue = 0)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultValue;
    }

    public static long ParseLong(string? value, long defaultValue = 0)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultValue;
    }

    public static bool ParseBool(string? value, bool defaultValue = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        var v = value.Trim().ToLowerInvariant();
        return v is "yes" or "true" or "1" or "on" or "да";
    }
}
