using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Microsoft.AspNetCore.StaticFiles;
using System.IO;
using Microsoft.Extensions.Hosting.WindowsServices; // for UseWindowsService
using Microsoft.AspNetCore.Hosting; // for UseUrls
using Serilog.Debugging; // SelfLog

namespace PAB.CMA;

public class Program
{
    public static void Main(string[] args)
    {
        try { Directory.SetCurrentDirectory(AppContext.BaseDirectory); } catch { }
        try { Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "logs")); } catch { }

        // Capture Serilog internal errors to a file for diagnostics
        try
        {
            var selfLogPath = Path.Combine(AppContext.BaseDirectory, "logs", "serilog-selflog.txt");
            SelfLog.Enable(msg =>
            {
                try { File.AppendAllText(selfLogPath, msg + Environment.NewLine); } catch { }
            });
        }
        catch { }

        var builder = WebApplication.CreateBuilder(args);

        // Integrate with Windows Service
        builder.Host.UseWindowsService();

        builder.Configuration.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

        // Prefer ASPNETCORE_URLS or appsettings:urls; fallback to 8082
        var urlsFromEnv = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        var urlsFromCfg = builder.Configuration["urls"];
        builder.WebHost.UseUrls(urlsFromEnv ?? urlsFromCfg ?? "http://+:8082");

        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .CreateLogger();
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(Log.Logger, dispose: true);

        // Log a startup diagnostic including base directory and configured file path
        try
        {
            var filePath = builder.Configuration.GetSection("Serilog:WriteTo").GetChildren()
                .FirstOrDefault(c => string.Equals(c["Name"], "File", StringComparison.OrdinalIgnoreCase))?
                .GetSection("Args")["path"];
            Log.Information("Startup diagnostics: BaseDir={BaseDir}, FileSinkPath={FilePath}", AppContext.BaseDirectory, filePath);
        }
        catch { }

        builder.Services.Configure<IngestionOptions>(builder.Configuration.GetSection("Ingestion"));
        builder.Services.Configure<DatabaseOptions>(opt => { opt.ConnectionString = builder.Configuration.GetConnectionString("Default"); });
        builder.Services.Configure<PrintingOptions>(builder.Configuration.GetSection("Printing"));

        builder.Services.AddHostedService<Worker>();
        builder.Services.AddSingleton<FileIngestionService>();
        builder.Services.AddSingleton<ClickXmlParser>();
        builder.Services.AddSingleton<ClickRepository>();
        builder.Services.AddSingleton<FileMover>();
        builder.Services.AddSingleton<ILabelPrinter, ZebraZplLabelPrinter>();

        var connStr = builder.Configuration.GetConnectionString("Default");
        builder.Services.AddSingleton<IConnectionFactory>(_ => new SqlConnectionFactory(connStr!));
        builder.Services.AddSingleton<IClickDbExecutor, DapperClickDbExecutor>();

        // Auto-migrate PrinterPnException table schema if needed
        try
        {
            using var migrationConn = new Microsoft.Data.SqlClient.SqlConnection(connStr);
            migrationConn.Open();
            using var cmd = migrationConn.CreateCommand();
            cmd.CommandText = @"
                IF OBJECT_ID(N'dbo.PrinterPnException', N'U') IS NOT NULL
                AND EXISTS (
                    SELECT 1 FROM sys.columns c
                    WHERE c.object_id = OBJECT_ID(N'dbo.PrinterPnException') AND c.name = N'PrinterIp'
                )
                BEGIN
                    DROP TABLE dbo.PrinterPnException;
                END

                IF OBJECT_ID(N'dbo.PrinterPnException', N'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.PrinterPnException(
                        PartNumber nvarchar(200) NOT NULL PRIMARY KEY,
                        TARGET nvarchar(100) NOT NULL,
                        Copies int NOT NULL DEFAULT(1),
                        Enabled bit NOT NULL DEFAULT(1)
                    );
                END";
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to auto-migrate PrinterPnException table. Ensure db\\01_schema.sql has been executed.");
        }

        var app = builder.Build();

        // Global security headers
        app.Use(async (ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                var h = ctx.Response.Headers;
                if (!h.ContainsKey("X-Content-Type-Options")) h["X-Content-Type-Options"] = "nosniff";
                return Task.CompletedTask;
            });
            await next();
        });

        // Prevent caching of HTML pages and protect direct config.html access
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? string.Empty;
            if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
                ctx.Response.Headers.Pragma = "no-cache";
            }

            // Protect direct access to /config.html (must go through /settings which checks auth)
            if (ctx.Request.Path.Equals("/config.html", StringComparison.OrdinalIgnoreCase))
            {
                if (!TokenStore.Validate(ctx))
                {
                    var ret = Uri.EscapeDataString("/settings");
                    ctx.Response.Redirect($"/login?returnUrl={ret}", true);
                    return;
                }
            }
            await next();
        });

        app.MapLabelApi();
        app.MapPrinterConfigApi();
        app.UseDefaultFiles();

        // Static files with long-lived immutable cache for assets
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = ctx =>
            {
                var reqPath = ctx.Context.Request.Path.Value ?? string.Empty;
                // Add immutable caching only to asset types; HTML is handled above as no-store
                if (reqPath.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
                    reqPath.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                    reqPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                    reqPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                    reqPath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                    reqPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                    reqPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
                    reqPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
                {
                    // 7 days + immutable
                    ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=604800, immutable";
                }
            }
        });

        try { app.Run(); }
        catch (Exception ex) { Log.Fatal(ex, "Host terminated unexpectedly"); }
        finally { Log.CloseAndFlush(); }
    }
}
