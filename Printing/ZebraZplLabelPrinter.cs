using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;
using Dapper;
using System.Text.RegularExpressions;
using System.Globalization;

namespace PAB.CMA;

public interface ILabelPrinter
{
    Task<bool> PrintMaterialLabelAsync(ClickHeader header, ClickMaterial material, CancellationToken ct);
    Task<bool> PrintMaterialLabelAsync(ClickHeader header, ClickMaterial material, int copies, CancellationToken ct);
}

public class ZebraZplLabelPrinter : ILabelPrinter
{
    private readonly ILogger<ZebraZplLabelPrinter> _logger;
    private readonly PrintingOptions _options;
    private readonly IConnectionFactory _cf;

    public ZebraZplLabelPrinter(ILogger<ZebraZplLabelPrinter> logger, IOptions<PrintingOptions> options, IConnectionFactory cf)
    {
        _logger = logger;
        _options = options.Value;
        _cf = cf;
    }

    public Task<bool> PrintMaterialLabelAsync(ClickHeader header, ClickMaterial material, CancellationToken ct)
        => PrintMaterialLabelAsync(header, material, _options.Copies, ct);

    public async Task<bool> PrintMaterialLabelAsync(ClickHeader header, ClickMaterial material, int copies, CancellationToken ct)
    {
        var (enabled, ip, port, resolvedCopies, companyName) = await ResolvePrinterAsync(header.TARGET, material.DISEGNO, copies, ct);
        if (!enabled)
        {
            _logger.LogInformation("Printing disabled for TARGET {Target}. Skipping TD {TD}", header.TARGET, material.TD);
            return false;
        }
        if (string.IsNullOrWhiteSpace(ip))
        {
            _logger.LogWarning("No printer configured for TARGET {Target}. Skipping TD {TD}", header.TARGET, material.TD);
            return false;
        }

        var zpl = await BuildZplAsync(header, material, resolvedCopies, companyName, ct);
        try
        {
            await SendRawAsync(ip!, port, zpl, ct);
            _logger.LogInformation("Sent ZPL to {Ip}:{Port} for TARGET {Target}, TD {TD} (copies={Copies})", ip, port, header.TARGET, material.TD, resolvedCopies);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to print TD {TD} on {Ip}:{Port}. Marking as not printed.", material.TD, ip, port);
            try { await UpdateStatusAsync(header.ID_MSG, material.TD, ClickStatuses.EtiquetaNaoImpressa, ct); }
            catch (Exception uex) { _logger.LogError(uex, "Failed to update status to not printed for TD {TD}", material.TD); }
            return false;
        }
    }

    private async Task UpdateStatusAsync(string idMsg, string td, string status, CancellationToken ct)
    {
        using var conn = _cf.Create();
        const string sql = "UPDATE dbo.ClickMaterial SET STATUS = @status WHERE ID_MSG = @id AND TD = @td";
        await conn.ExecuteAsync(sql, new { status, id = idMsg, td });
    }

    private async Task<(bool enabled, string? ip, int port, int copies, string? companyName)> ResolvePrinterAsync(string? target, string? partNumber, int requestedCopies, CancellationToken ct)
    {
        // 1. Check PN exception first – overrides TARGET-based routing
        try
        {
            if (!string.IsNullOrWhiteSpace(partNumber))
            {
                using var conn = _cf.Create();
                const string pnSql = "SELECT TOP 1 TARGET, Copies, Enabled FROM dbo.PrinterPnException WHERE PartNumber = @partNumber";
                var pnCfg = await conn.QueryFirstOrDefaultAsync(pnSql, new { partNumber });
                if (pnCfg != null)
                {
                    bool pnEnabled = pnCfg.Enabled is bool pb && pb;
                    int pnCopies = requestedCopies > 0 ? requestedCopies : (pnCfg.Copies is int pc ? pc : 1);
                    string? pnTarget = pnCfg.TARGET as string;

                    // Resolve printer details from the referenced TARGET in PrinterConfig
                    if (!string.IsNullOrWhiteSpace(pnTarget))
                    {
                        using var conn2 = _cf.Create();
                        const string cfgSql = "SELECT TOP 1 CompanyName, PrinterIp, Port FROM dbo.PrinterConfig WHERE TARGET = @pnTarget";
                        var printerCfg = await conn2.QueryFirstOrDefaultAsync(cfgSql, new { pnTarget });
                        if (printerCfg != null)
                        {
                            string? pnIp = printerCfg.PrinterIp as string;
                            int pnPort = printerCfg.Port is int pp ? pp : 9100;
                            string? pnCompanyName = printerCfg.CompanyName as string;
                            _logger.LogInformation("PN exception matched for PartNumber {PN}. Routing to TARGET {Target} ({Ip}:{Port})", partNumber, pnTarget, pnIp, pnPort);
                            return (pnEnabled, pnIp, pnPort, pnCopies, pnCompanyName);
                        }
                        _logger.LogWarning("PN exception for PartNumber {PN} references TARGET {Target} which has no PrinterConfig entry.", partNumber, pnTarget);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed resolving PN exception for PartNumber {PN}. Falling back to TARGET resolution.", partNumber);
        }

        // 2. Fallback to TARGET-based resolution
        try
        {
            if (!string.IsNullOrWhiteSpace(target))
            {
                using var conn = _cf.Create();
                const string sql = "SELECT TOP 1 CompanyName, PrinterIp, Port, Copies, Enabled FROM dbo.PrinterConfig WHERE TARGET = @target";
                var cfg = await conn.QueryFirstOrDefaultAsync(sql, new { target });
                if (cfg != null)
                {
                    bool enabled = cfg.Enabled is bool b && b;
                    string? ip = cfg.PrinterIp as string;
                    int port = cfg.Port is int p ? p : 9100;
                    int copies = requestedCopies > 0 ? requestedCopies : (cfg.Copies is int c ? c : 1);
                    string? name = cfg.CompanyName as string;
                    return (enabled, ip, port, copies, name);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed resolving printer for TARGET {Target}. Falling back to global options.", target);
        }
        var fallbackCopies = requestedCopies > 0 ? requestedCopies : Math.Max(1, _options.Copies);
        return (_options.Enabled, _options.PrinterIp, _options.Port, fallbackCopies, null);
    }

    private async Task<string> BuildZplAsync(ClickHeader header, ClickMaterial m, int copies, string? companyName, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_options.TemplatePath) && File.Exists(_options.TemplatePath))
        {
            var tpl = await File.ReadAllTextAsync(_options.TemplatePath!, ct);
            // If template contains ^DF (Define Format) and ^FN fields, use format recall flow
            if (tpl.Contains("^DF", StringComparison.OrdinalIgnoreCase) && tpl.Contains("^FN", StringComparison.OrdinalIgnoreCase))
            {
                return BuildUsingFormatRecall(tpl, header, m, copies, companyName);
            }
            // Token-based template fallback
            return ApplyTemplate(tpl, header, m, copies, companyName);
        }
        return BuildZplDefault(header, m, copies, companyName);
    }

    private static string BuildUsingFormatRecall(string tpl, ClickHeader header, ClickMaterial m, int copies, string? companyName)
    {
        // Parse format name from ^DF...^FS (e.g., ^DFR:Etiqueta.ZPL^FS)
        var match = Regex.Match(tpl, "\\^DF([^\\^]+)\\^FS", RegexOptions.IgnoreCase);
        var formatName = match.Success ? match.Groups[1].Value.Trim() : "R:Etiqueta.ZPL";

        // Build variable assignments with ^FNn^FD...^FS as per provided mapping
        string date = header.DT_RICHIESTA?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? string.Empty;
        string time = header.DT_RICHIESTA?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

        var sb = new StringBuilder();
        // First, send the format definition (as-is) so printer stores it
        sb.AppendLine(tpl.TrimEnd());
        // Then, recall the format and pass values
        sb.AppendLine("^XA");
        sb.Append("^XF").Append(formatName).AppendLine("^FS");
        sb.AppendLine($"^PQ{copies}");
        sb.AppendLine($"^FN1^FD{Safe(m.DISEGNO)}^FS");
        sb.AppendLine($"^FN2^FD{Safe(header.TARGET)}^FS");
        sb.AppendLine($"^FN3^FD{Safe(companyName)}^FS");
        sb.AppendLine($"^FN4^FD{Safe(m.TD)}^FS");
        sb.AppendLine($"^FN5^FD{Safe(m.PDU)}^FS");
        sb.AppendLine($"^FN6^FD{Safe(m.MDR)}^FS");
        sb.AppendLine($"^FN7^FD{(m.QTA?.ToString("N0", CultureInfo.InvariantCulture) ?? string.Empty)}^FS");
        sb.AppendLine($"^FN8^FD{date}^FS");
        sb.AppendLine($"^FN9^FD{time}^FS");
        sb.AppendLine("^XZ");
        return sb.ToString();
    }

    private static string ApplyTemplate(string tpl, ClickHeader header, ClickMaterial m, int copies, string? companyName)
    {
        string date = header.DT_RICHIESTA?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? string.Empty;
        string time = header.DT_RICHIESTA?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

        return tpl
            .Replace("{{COPIES}}", copies.ToString())
            .Replace("{{COMPANY}}", Safe(companyName))
            .Replace("{{DISEGNO}}", Safe(m.DISEGNO))
            .Replace("{{TARGET}}", Safe(header.TARGET))
            .Replace("{{PDU}}", Safe(m.PDU))
            .Replace("{{MDR}}", Safe(m.MDR))
            .Replace("{{QTA}}", m.QTA?.ToString("N0", CultureInfo.InvariantCulture) ?? string.Empty)
            .Replace("{{DATE}}", date)
            .Replace("{{TIME}}", time)
            .Replace("{{TD}}", Safe(m.TD));
    }

    private static string Safe(string? s) => (s ?? string.Empty).Replace("^", string.Empty).Replace("~", string.Empty);

    private static string BuildZplDefault(ClickHeader header, ClickMaterial m, int copies, string? companyName)
    {
        var date = header.DT_RICHIESTA?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? string.Empty;
        var time = header.DT_RICHIESTA?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("^XA");
        sb.AppendLine("^PR5");
        sb.AppendLine($"^PQ{copies}");
        sb.AppendLine("^CF0,36");
        sb.AppendLine($"^FO50,20^FD{Safe(companyName)}^FS");
        sb.AppendLine("^CF0,40");
        sb.AppendLine("^FO50,60^FDPN:^FS");
        sb.AppendLine($"^FO200,60^FD{Safe(m.DISEGNO)}^FS");
        if (!string.IsNullOrWhiteSpace(m.DISEGNO))
        {
            sb.AppendLine("^BY2,2,60");
            sb.AppendLine($"^FO200,100^BCN,60,Y,N,N^FD{Safe(m.DISEGNO)}^FS");
        }
        sb.AppendLine("^CF0,28");
        sb.AppendLine("^FO50,180^FDFabricante:^FS");
        sb.AppendLine($"^FO200,180^FD{Safe(header.TARGET)}^FS");
        sb.AppendLine($"^FO50,220^FDPDU:^FS^FO200,220^FD{Safe(m.PDU)}^FS");
        sb.AppendLine($"^FO600,220^FDMDR:^FS^FO740,220^FD{Safe(m.MDR)}^FS");
        sb.AppendLine($"^FO950,220^FDQTD:^FS^FO1050,220^FD{(m.QTA?.ToString("N0", CultureInfo.InvariantCulture) ?? "")}^FS");
        sb.AppendLine($"^FO50,260^FDData:^FS^FO200,260^FD{date}^FS");
        sb.AppendLine($"^FO600,260^FDHora:^FS^FO740,260^FD{time}^FS");
        sb.AppendLine($"^FO50,300^FDTD:^FS^FO200,300^FD{Safe(m.TD)}^FS");
        if (!string.IsNullOrWhiteSpace(m.TD))
        {
            sb.AppendLine("^BY2,2,80");
            sb.AppendLine($"^FO200,340^BCN,80,Y,N,N^FD{Safe(m.TD)}^FS");
        }
        sb.AppendLine("^XZ");
        return sb.ToString();
    }

    private async Task SendRawAsync(string host, int port, string zpl, CancellationToken ct)
    {
        int maxAttempts = Math.Max(1, _options.MaxAttempts);
        int connectTimeoutMs = Math.Max(500, _options.ConnectTimeoutMs);
        int retryDelayMs = Math.Max(0, _options.RetryDelayMs);
        Exception? lastError = null;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(connectTimeoutMs);
            try
            {
                await client.ConnectAsync(host, port, cts.Token);
                await using var stream = client.GetStream();
                var bytes = Encoding.ASCII.GetBytes(zpl);
                await stream.WriteAsync(bytes, 0, bytes.Length, ct);
                await stream.FlushAsync(ct);
                return; // success
            }
            catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException || ex is IOException)
            {
                lastError = ex;
                if (attempt < maxAttempts)
                {
                    try { await Task.Delay(retryDelayMs, ct); } catch { }
                }
            }
        }
        throw lastError!;
    }
}
