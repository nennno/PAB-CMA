using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Dapper;

namespace PAB.CMA;

public class FileIngestionService
{
    private readonly ILogger<FileIngestionService> _logger;
    private readonly ClickXmlParser _parser;
    private readonly ClickRepository _repository;
    private readonly FileMover _fileMover;
    private readonly ILabelPrinter _printer;
    private readonly IConnectionFactory _cf;
    private readonly string _defaultWatchFolder;
    // Unify pattern: any file starting with chamada_click (case-insensitive)
    private readonly Regex _clickRegex = new Regex("^(?:Chamada_Click|Retorno_Chamada_Click).*\\.xml$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public FileIngestionService(ILogger<FileIngestionService> logger, ClickXmlParser parser, ClickRepository repository, FileMover fileMover, IOptions<IngestionOptions> options, ILabelPrinter printer, IConnectionFactory cf)
    {
        _logger = logger;
        _parser = parser;
        _repository = repository;
        _fileMover = fileMover;
        _printer = printer;
        _cf = cf;
        _defaultWatchFolder = options.Value.WatchFolder;
    }

    public async Task ProcessOnceAsync(CancellationToken ct)
    {
        var watchFolder = await GetWatchFolderAsync(ct) ?? _defaultWatchFolder;
        Directory.CreateDirectory(watchFolder);
        var files = Directory.GetFiles(watchFolder, "*.xml");
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);

            if (_clickRegex.IsMatch(name))
            {
                await ProcessClickAsync(file, name, ct);
            }
            else
            {
                var ex = new InvalidOperationException($"File name does not match expected patterns: {name}");
                _logger.LogWarning(ex, "Skipping and moving file to error: {File}", name);
                try
                {
                    await _fileMover.MoveToErrorAsync(file, ex, ct);
                }
                catch (Exception moveEx)
                {
                    _logger.LogError(moveEx, "Failed to move invalid file to error folder: {File}", name);
                }
                continue;
            }
        }
    }

    private async Task<string?> GetWatchFolderAsync(CancellationToken ct)
    {
        try
        {
            using var conn = _cf.Create();
            var value = await conn.QueryFirstOrDefaultAsync<string?>(new CommandDefinition("SELECT [Value] FROM dbo.AppSettings WHERE [Key] = 'WatchFolder'", cancellationToken: ct));
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read WatchFolder from DB. Using default.");
            return null;
        }
    }

    private async Task ProcessClickAsync(string file, string name, CancellationToken ct)
    {
        _logger.LogInformation("Processing file {File}", name);
        try
        {
            var xml = await File.ReadAllTextAsync(file, ct);
            var (header, materials) = _parser.Parse(xml);

            // Decide behavior per material based on MESSAGE_TYPE
            foreach (var m in materials)
            {
                var isCall = string.Equals(m.MESSAGE_TYPE, "1", StringComparison.OrdinalIgnoreCase);
                var isReturn = string.Equals(m.MESSAGE_TYPE, "2", StringComparison.OrdinalIgnoreCase);

                if (isCall)
                {
                    // On arrival for call: set pending if not defined
                    m.STATUS ??= ClickStatuses.PendenteEnvio;
                }
                else if (isReturn)
                {
                    // On return: set status and keep received info
                    m.STATUS = ClickStatuses.RecebidoJeep;
                }
            }

            // Upsert by TD (avoid duplicates across different ID_MSG)
            await _repository.UpsertByTdAsync(header, materials, ct);

            // Print labels only for MESSAGE_TYPE=1 (call)
            foreach (var m in materials)
            {
                if (string.Equals(m.MESSAGE_TYPE, "1", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        await _printer.PrintMaterialLabelAsync(header, m, ct);
                    }
                    catch (Exception pex)
                    {
                        _logger.LogError(pex, "Printing failed for TD {TD}", m.TD);
                    }
                }
            }

            await _fileMover.MoveToProcessedAsync(file, ct);
            _logger.LogInformation("Processed file {File} successfully with {Count} materials", name, materials.Count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed processing file {File}", name);
            await _fileMover.MoveToErrorAsync(file, ex, ct);
        }
    }
}
