using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Dapper;
using Microsoft.Extensions.Configuration;
using System.Text.RegularExpressions;

namespace PAB.CMA;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly FileIngestionService _ingestionService;
    private readonly IOptions<IngestionOptions> _options;
    private readonly IConnectionFactory _cf;
    private readonly IConfiguration _config;
    private DateTime _lastCleanup = DateTime.MinValue;

    public Worker(ILogger<Worker> logger, FileIngestionService ingestionService, IOptions<IngestionOptions> options, IConnectionFactory cf, IConfiguration config)
    {
        _logger = logger;
        _ingestionService = ingestionService;
        _options = options;
        _cf = cf;
        _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.Value.ScanIntervalSeconds));
        _logger.LogInformation("Worker started. Scanning every {Interval}s in {Folder}", interval.TotalSeconds, _options.Value.WatchFolder);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _ingestionService.ProcessOnceAsync(stoppingToken);
                await TryCleanupAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // graceful shutdown
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during ingestion loop");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // stopping
            }
        }

        _logger.LogInformation("Worker stopping");
    }

    private async Task TryCleanupAsync(CancellationToken ct)
    {
        // Run once per day
        if (_lastCleanup.Date == DateTime.UtcNow.Date) return;
        _lastCleanup = DateTime.UtcNow;

        try
        {
            using var conn = _cf.Create();
            var pVal = await conn.ExecuteScalarAsync<string?>("SELECT [Value] FROM dbo.AppSettings WHERE [Key] = 'RetentionProcessedDays'");
            var lVal = await conn.ExecuteScalarAsync<string?>("SELECT [Value] FROM dbo.AppSettings WHERE [Key] = 'RetentionLogDays'");
            int.TryParse(pVal, out var pDays);
            int.TryParse(lVal, out var lDays);
            if (pDays > 0)
            {
                CleanupProcessedAndError(_options.Value.WatchFolder, pDays);
            }
            if (lDays > 0)
            {
                var (dir, pattern) = GetLogsDirAndPattern();
                CleanupLogs(dir, lDays, pattern);

                // Also scan common dev locations (project root) in case logs were generated before SetCurrentDirectory change
                var baseDir = AppContext.BaseDirectory;
                var parent = Directory.GetParent(baseDir);
                for (int i = 0; i < 4 && parent != null; i++)
                {
                    var devLogs = Path.Combine(parent.FullName, "logs");
                    if (!string.Equals(Path.GetFullPath(devLogs), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                    {
                        CleanupLogs(devLogs, lDays, pattern);
                    }
                    parent = parent.Parent;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cleanup routine failed");
        }
    }

    private void CleanupProcessedAndError(string watchFolder, int days)
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-days);
            foreach (var sub in new[] { "processed", "error" })
            {
                var dir = Path.Combine(watchFolder, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        var t = info.LastWriteTimeUtc;
                        if (t < cutoff)
                        {
                            File.Delete(file);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed to delete file {File}", file);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "CleanupProcessedAndError failed");
        }
    }

    private (string dir, string pattern) GetLogsDirAndPattern()
    {
        // Default
        var baseDir = AppContext.BaseDirectory;
        var dir = Path.Combine(baseDir, "logs");
        var filePattern = "*.log";

        try
        {
            // Try read Serilog File sink path
            var writeTo = _config.GetSection("Serilog:WriteTo").GetChildren();
            foreach (var s in writeTo)
            {
                var name = s["Name"];
                if (!string.Equals(name, "File", StringComparison.OrdinalIgnoreCase)) continue;
                var path = s.GetSection("Args")["path"];
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (!Path.IsPathRooted(path)) path = Path.Combine(baseDir, path);
                dir = Path.GetDirectoryName(path) ?? dir;
                var baseName = Path.GetFileName(path);
                // Convert Serilog rolling file "pab-cma-.log" to search pattern "pab-cma-*.log"
                if (baseName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                    filePattern = baseName.Replace(".log", "*.log");
                break;
            }
        }
        catch { }

        return (dir, filePattern);
    }

    private void CleanupLogs(string logsDir, int days, string filePattern = "*.log")
    {
        try
        {
            if (!Directory.Exists(logsDir)) return;
            var cutoff = DateTime.UtcNow.AddDays(-days).Date;
            var reDateDash = new Regex(@"(\d{4}-\d{2}-\d{2})", RegexOptions.Compiled); // yyyy-MM-dd
            var reDateCompact = new Regex(@"(\d{8})", RegexOptions.Compiled); // yyyyMMdd
            var todayDash = DateTime.UtcNow.ToString("yyyy-MM-dd");
            var todayCompact = DateTime.UtcNow.ToString("yyyyMMdd");

            foreach (var file in Directory.EnumerateFiles(logsDir, filePattern, SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    // Skip today's active log by pattern match
                    if (name.Contains(todayDash) || name.Contains(todayCompact)) continue;

                    DateTime? byName = null;
                    var m1 = reDateDash.Match(name);
                    if (m1.Success && DateTime.TryParse(m1.Groups[1].Value, out var d1)) byName = d1.Date;
                    if (byName == null)
                    {
                        var m2 = reDateCompact.Match(name);
                        if (m2.Success && DateTime.TryParseExact(m2.Groups[1].Value, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d2)) byName = d2.Date;
                    }

                    var info = new FileInfo(file);
                    var byTime = info.LastWriteTimeUtc.Date;
                    var candidateDate = byName ?? byTime;
                    if (candidateDate < cutoff)
                    {
                        File.Delete(file);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to delete log file {File}", file);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "CleanupLogs failed");
        }
    }
}
