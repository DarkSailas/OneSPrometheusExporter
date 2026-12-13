using Microsoft.Extensions.Logging;

namespace OneSPrometheusExporter.Core;

public static class RacPathResolver
{
    private static readonly string[] SearchRoots =
    [
        @"C:\Program Files\1cv8",
        @"C:\Program Files (x86)\1cv8",
        @"D:\Program Files\1cv8",
        @"D:\Program Files (x86)\1cv8"
    ];

    public static string Resolve(string configuredPath, ILogger logger)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && !configuredPath.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(configuredPath))
            {
                logger.LogInformation("Using configured rac.exe path: {Path}", configuredPath);
                return configuredPath;
            }

            logger.LogWarning("Configured rac.exe path not found: {Path}. Attempting auto-detection.", configuredPath);
        }

        logger.LogInformation("Auto-detecting rac.exe in standard 1C directories...");

        var candidates = new List<(string Path, Version Version)>();

        foreach (var root in SearchRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var versionDir in Directory.EnumerateDirectories(root))
                {
                    var dirName = Path.GetFileName(versionDir);
                    if (Version.TryParse(dirName, out var parsedVersion))
                    {
                        var racPath = Path.Combine(versionDir, "bin", "rac.exe");
                        if (File.Exists(racPath))
                        {
                            candidates.Add((racPath, parsedVersion));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error scanning directory {Root} for 1C versions", root);
            }
        }

        if (candidates.Count > 0)
        {
            var best = candidates.OrderByDescending(c => c.Version).First();
            logger.LogInformation("Auto-detected latest rac.exe: {Path} (Version {Version})", best.Path, best.Version);
            return best.Path;
        }

        var defaultFallback = @"C:\Program Files\1cv8\current\bin\rac.exe";
        logger.LogWarning("No 1C versions discovered in standard paths. Defaulting to fallback: {Fallback}", defaultFallback);
        return defaultFallback;
    }
}
