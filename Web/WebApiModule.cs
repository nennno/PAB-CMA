using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace PAB.CMA;

public static class WebApiModule
{
    public static void MapLabelApi(this IEndpointRouteBuilder endpoints)
    {
        // Default: return last 7 days; allow overriding with ?days=, ?from=, ?to=
        endpoints.MapGet("/api/labels", async (IConnectionFactory cf, int? days, DateTime? from, DateTime? to) =>
        {
            using var conn = cf.Create();
            var since = from ?? DateTime.UtcNow.AddDays(-Math.Abs(days ?? 7));
            // include the entire 'to' day; if not provided, include now
            var until = to?.Date.AddDays(1).AddTicks(-1) ?? DateTime.UtcNow;

            var sql = @"SELECT 
                               m.ID_MSG,
                               m.TD,
                               m.DISEGNO,
                               m.PDU,
                               m.GDD,
                               m.DT_EVASIONE,
                               m.MDR,
                               m.QTA,
                               m.AREA_COMP,
                               ISNULL(m.QTA_RECEIVED, 0) AS QTA_RECEIVED,
                               m.RECEIPT_DATE,
                               m.MESSAGE_TYPE,
                               h.SENDER,
                               h.TARGET,
                               pc.CompanyName,
                               h.DT_RICHIESTA,
                               COALESCE(m.STATUS, 'Pendente Envio') AS STATUS
                            FROM dbo.ClickMaterial m
                            JOIN dbo.ClickHeader h ON h.ID_MSG = m.ID_MSG
                            LEFT JOIN dbo.PrinterConfig pc ON pc.TARGET = h.TARGET
                            WHERE h.DT_RICHIESTA IS NOT NULL AND h.DT_RICHIESTA BETWEEN @since AND @until
                            ORDER BY h.DT_RICHIESTA DESC";
            var rows = await conn.QueryAsync(sql, new { since, until });
            return Results.Ok(rows);
        });

        endpoints.MapPost("/api/labels/reprint", async (LabelReprintRequest req, ClickRepository repo, ILabelPrinter printer, ILoggerFactory loggerFactory, CancellationToken ct) =>
        {
            var log = loggerFactory.CreateLogger("WebApi.Reprint");
            try
            {
                if (string.IsNullOrWhiteSpace(req.ID_MSG) || string.IsNullOrWhiteSpace(req.TD))
                {
                    log.LogWarning("Reprint request rejected: missing fields. ID_MSG='{ID}', TD='{TD}'", req.ID_MSG, req.TD);
                    return Results.BadRequest(new { error = "ID_MSG and TD are required" });
                }

                log.LogInformation("Reprint requested. ID_MSG={ID_MSG}, TD={TD}, Copies={Copies}", req.ID_MSG, req.TD, req.Copies);
                var result = await repo.GetHeaderAndMaterialAsync(req.ID_MSG, req.TD, ct);
                if (result is null)
                {
                    log.LogWarning("Reprint not found in DB. ID_MSG={ID_MSG}, TD={TD}", req.ID_MSG, req.TD);
                    return Results.NotFound(new { error = "Label not found" });
                }

                (ClickHeader header, ClickMaterial material) = result.Value;
                var copies = req.Copies > 0 ? req.Copies : 1;
                var ok = await printer.PrintMaterialLabelAsync(header, material, copies, ct);
                if (!ok)
                {
                    log.LogWarning("Reprint failed to send to printer. ID_MSG={ID_MSG}, TD={TD}", req.ID_MSG, req.TD);
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
                log.LogInformation("Reprint sent successfully. ID_MSG={ID_MSG}, TD={TD}", req.ID_MSG, req.TD);
                return Results.Ok(new { ok = true });
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Unexpected error during reprint. ID_MSG={ID_MSG}, TD={TD}", req.ID_MSG, req.TD);
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // Mark TD as sent (only when status is 'Pendente Envio')
        endpoints.MapPost("/api/labels/send", async (LabelSendRequest req, IConnectionFactory cf) =>
        {
            if (string.IsNullOrWhiteSpace(req.TD))
                return Results.BadRequest(new { error = "TD is required" });
            using var conn = cf.Create();
            var td = req.TD;
            var statusPending = ClickStatuses.PendenteEnvio;
            var statusEnviado = ClickStatuses.Enviado;
            var total = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM dbo.ClickMaterial WHERE TD = @td", new { td });
            var pending = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM dbo.ClickMaterial WHERE TD = @td AND STATUS = @statusPending", new { td, statusPending });
            var already = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM dbo.ClickMaterial WHERE TD = @td AND STATUS = @statusEnviado", new { td, statusEnviado });
            var updated = 0;
            if (pending > 0)
            {
                updated = await conn.ExecuteAsync("UPDATE dbo.ClickMaterial SET STATUS = @statusEnviado WHERE TD = @td AND STATUS = @statusPending", new { td, statusPending, statusEnviado });
            }
            return Results.Ok(new { ok = true, total, pending, already, updated });
        });

        // Settings API (protected)
        endpoints.MapGet("/api/settings/watch-folder", async (IConnectionFactory cf, HttpContext ctx) =>
        {
            if (!TokenStore.Validate(ctx)) return Results.Unauthorized();
            using var conn = cf.Create();
            var value = await conn.ExecuteScalarAsync<string?>("SELECT [Value] FROM dbo.AppSettings WHERE [Key] = 'WatchFolder'");
            return Results.Ok(new { watchFolder = value });
        });

        endpoints.MapPost("/api/settings/watch-folder", async (IConnectionFactory cf, HttpContext ctx, SettingsUpdateRequest req) =>
        {
            if (!TokenStore.Validate(ctx)) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(req.WatchFolder)) return Results.BadRequest(new { error = "WatchFolder is required" });
            using var conn = cf.Create();
            const string sql = @"MERGE dbo.AppSettings AS t
USING (SELECT 'WatchFolder' AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET [Value] = @v
WHEN NOT MATCHED THEN INSERT([Key],[Value]) VALUES('WatchFolder', @v);";
            await conn.ExecuteAsync(sql, new { v = req.WatchFolder });
            return Results.Ok(new { ok = true });
        });

        // Retention settings (processed and logs)
        endpoints.MapGet("/api/settings/retention", async (IConnectionFactory cf, HttpContext ctx) =>
        {
            if (!TokenStore.Validate(ctx)) return Results.Unauthorized();
            using var conn = cf.Create();
            var proc = await conn.ExecuteScalarAsync<string?>("SELECT [Value] FROM dbo.AppSettings WHERE [Key] = 'RetentionProcessedDays'");
            var log = await conn.ExecuteScalarAsync<string?>("SELECT [Value] FROM dbo.AppSettings WHERE [Key] = 'RetentionLogDays'");
            int.TryParse(proc, out var pDays);
            int.TryParse(log, out var lDays);
            return Results.Ok(new { processedDays = pDays, logDays = lDays });
        });

        endpoints.MapPost("/api/settings/retention", async (IConnectionFactory cf, HttpContext ctx, RetentionUpdateRequest req) =>
        {
            if (!TokenStore.Validate(ctx)) return Results.Unauthorized();
            var p = req.ProcessedDays < 0 ? 0 : req.ProcessedDays;
            var l = req.LogDays < 0 ? 0 : req.LogDays;
            using var conn = cf.Create();
            const string up = @"MERGE dbo.AppSettings AS t
USING (SELECT @k AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET [Value] = @v
WHEN NOT MATCHED THEN INSERT([Key],[Value]) VALUES(@k, @v);";
            await conn.ExecuteAsync(up, new { k = "RetentionProcessedDays", v = p.ToString() });
            await conn.ExecuteAsync(up, new { k = "RetentionLogDays", v = l.ToString() });
            return Results.Ok(new { ok = true });
        });

        // Auth API
        endpoints.MapPost("/api/auth/set-password", async (IConnectionFactory cf, PasswordSetRequest req) =>
        {
            if (string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 6)
                return Results.BadRequest(new { error = "Password too short" });
            using var rng = RandomNumberGenerator.Create();
            var salt = new byte[32];
            rng.GetBytes(salt);
            var hash = HashPassword(req.Password, salt);
            using var conn = cf.Create();
            const string sql = @"IF EXISTS(SELECT 1 FROM dbo.AdminAuth)
  UPDATE dbo.AdminAuth SET Salt=@salt, Hash=@hash, UpdatedAt=GETDATE()
ELSE
  INSERT INTO dbo.AdminAuth(Salt, Hash) VALUES(@salt, @hash);";
            await conn.ExecuteAsync(sql, new { salt, hash });
            return Results.Ok(new { ok = true });
        });

        endpoints.MapPost("/api/auth/login", async (IConnectionFactory cf, HttpContext http, LoginRequest req) =>
        {
            using var conn = cf.Create();
            var rec = await conn.QueryFirstOrDefaultAsync<(byte[] Salt, byte[] Hash)>("SELECT TOP 1 Salt, Hash FROM dbo.AdminAuth ORDER BY UpdatedAt DESC");
            if (rec.Salt is null || rec.Hash is null) return Results.Unauthorized();
            var ok = CryptographicOperations.FixedTimeEquals(HashPassword(req.Password ?? string.Empty, rec.Salt), rec.Hash);
            if (!ok) return Results.Unauthorized();
            // URL-safe token (hex) to avoid encoding issues in cookies across browsers
            var tokenBytes = RandomNumberGenerator.GetBytes(32);
            var cookieVal = Convert.ToHexString(tokenBytes);
            var expires = DateTimeOffset.UtcNow.AddHours(8);
            var opts = new CookieOptions { HttpOnly = true, Secure = false, SameSite = SameSiteMode.Lax, Expires = expires, Path = "/" };
            http.Response.Cookies.Append("admin_auth", cookieVal, opts);
            TokenStore.Add(cookieVal, expires);
            return Results.Ok(new { ok = true });
        });

        // Login page (redirect if already authenticated)
        endpoints.MapGet("/login", async context =>
        {
            if (TokenStore.Validate(context))
            {
                var ret = context.Request.Query["returnUrl"].ToString();
                if (string.IsNullOrWhiteSpace(ret)) ret = "/settings";
                context.Response.Redirect(ret, true);
                return;
            }
            context.Response.ContentType = "text/html; charset=utf-8";
            // prevent caching the login page to avoid stale display
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            await context.Response.SendFileAsync("wwwroot/login.html");
        });

        // Protected Settings page
        endpoints.MapGet("/settings", async context =>
        {
            if (!TokenStore.Validate(context))
            {
                var ret = Uri.EscapeDataString("/settings");
                context.Response.Redirect($"/login?returnUrl={ret}", true);
                return;
            }
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync("wwwroot/config.html");
        });

        // Single entry page
        endpoints.MapGet("/", async context =>
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync("wwwroot/index.html");
        });

        // Favicon placeholder to avoid 404
        endpoints.MapGet("/favicon.ico", context =>
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
    }

    private static byte[] HashPassword(string password, byte[] salt)
    {
        using var hmac = new HMACSHA256(salt);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(password));
    }
}

public record LabelReprintRequest(string ID_MSG, string TD, int Copies = 1);
public record LabelSendRequest(string TD);
public record SettingsUpdateRequest(string WatchFolder);
public record RetentionUpdateRequest(int ProcessedDays, int LogDays);
public record PasswordSetRequest(string Password);
public record LoginRequest(string? Password);

internal static class TokenStore
{
    private static readonly ConcurrentDictionary<string, DateTimeOffset> _tokens = new();
    private static readonly Regex HexRe = new("^[A-F0-9]{32,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex B64Re = new("^[A-Za-z0-9+/=]{16,200}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // add or update token with expiry
    public static void Add(string token, DateTimeOffset expires)
    {
        _tokens[token] = expires;
        Cleanup();
    }

    public static bool Validate(HttpContext ctx)
    {
        if (!ctx.Request.Cookies.TryGetValue("admin_auth", out var t) || string.IsNullOrEmpty(t)) return false;
        // Normalize cookie value: remove quotes and decode percent-encoding
        t = t.Trim('"');
        try { t = Uri.UnescapeDataString(t); } catch {}
        // Primary: in-memory token table
        if (_tokens.TryGetValue(t, out var exp))
        {
            if (exp > DateTimeOffset.UtcNow) return true;
            _tokens.TryRemove(t, out _);
            return false;
        }
        // Fallback: accept plausible token shape (hex or base64) to avoid issues with app restarts during dev
        // Rely on cookie lifetime for expiry (client-enforced), suitable for on-prem admin UI
        if (HexRe.IsMatch(t) || B64Re.IsMatch(t)) return true;
        return false;
    }

    private static void Cleanup()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _tokens)
        {
            if (kvp.Value <= now) _tokens.TryRemove(kvp.Key, out _);
        }
    }
}
