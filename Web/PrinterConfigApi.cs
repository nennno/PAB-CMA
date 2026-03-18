using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace PAB.CMA;

public static class PrinterConfigApi
{
    public static void MapPrinterConfigApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/printers", async (IConnectionFactory cf) =>
        {
            using var conn = cf.Create();
            var rows = await conn.QueryAsync<PrinterConfig>("SELECT TARGET, CompanyName, PrinterIp, Port, Copies, Enabled FROM dbo.PrinterConfig ORDER BY TARGET");
            return Results.Ok(rows);
        });

        endpoints.MapPost("/api/printers", async (PrinterConfig cfg, IConnectionFactory cf) =>
        {
            using var conn = cf.Create();
            const string sql = @"MERGE dbo.PrinterConfig AS t
USING (SELECT @TARGET TARGET) s ON t.TARGET = s.TARGET
WHEN MATCHED THEN UPDATE SET CompanyName=@CompanyName, PrinterIp=@PrinterIp, Port=@Port, Copies=@Copies, Enabled=@Enabled
WHEN NOT MATCHED THEN INSERT (TARGET, CompanyName, PrinterIp, Port, Copies, Enabled) VALUES(@TARGET, @CompanyName, @PrinterIp, @Port, @Copies, @Enabled);";
            await conn.ExecuteAsync(sql, cfg);
            return Results.Ok(new { ok = true });
        });

        endpoints.MapDelete("/api/printers/{target}", async (string target, IConnectionFactory cf) =>
        {
            using var conn = cf.Create();
            await conn.ExecuteAsync("DELETE FROM dbo.PrinterConfig WHERE TARGET = @target", new { target });
            return Results.Ok(new { ok = true });
        });

        // --- PN Exception endpoints ---

        endpoints.MapGet("/api/printer-pn-exceptions", async (IConnectionFactory cf) =>
        {
            using var conn = cf.Create();
            var rows = await conn.QueryAsync(
                @"SELECT e.PartNumber, e.TARGET, e.Copies, e.Enabled,
                         p.CompanyName, p.PrinterIp, p.Port
                  FROM dbo.PrinterPnException e
                  LEFT JOIN dbo.PrinterConfig p ON p.TARGET = e.TARGET
                  ORDER BY e.PartNumber");
            return Results.Ok(rows);
        });

        endpoints.MapPost("/api/printer-pn-exceptions", async (PrinterPnException cfg, IConnectionFactory cf) =>
        {
            using var conn = cf.Create();
            const string sql = @"MERGE dbo.PrinterPnException AS t
USING (SELECT @PartNumber PartNumber) s ON t.PartNumber = s.PartNumber
WHEN MATCHED THEN UPDATE SET TARGET=@TARGET, Copies=@Copies, Enabled=@Enabled
WHEN NOT MATCHED THEN INSERT (PartNumber, TARGET, Copies, Enabled) VALUES(@PartNumber, @TARGET, @Copies, @Enabled);";
            await conn.ExecuteAsync(sql, cfg);
            return Results.Ok(new { ok = true });
        });

        endpoints.MapDelete("/api/printer-pn-exceptions/{partNumber}", async (string partNumber, IConnectionFactory cf) =>
        {
            using var conn = cf.Create();
            await conn.ExecuteAsync("DELETE FROM dbo.PrinterPnException WHERE PartNumber = @partNumber", new { partNumber });
            return Results.Ok(new { ok = true });
        });
    }
}
