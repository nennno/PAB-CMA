using System.Data;
using Dapper;
using Microsoft.Extensions.Options;

namespace PAB.CMA;

public class ClickRepository
{
    private readonly ILogger<ClickRepository> _logger;
    private readonly IClickDbExecutor _executor;

    public ClickRepository(IClickDbExecutor executor, ILogger<ClickRepository> logger)
    {
        _executor = executor;
        _logger = logger;
    }

    public async Task UpsertAsync(ClickHeader header, IEnumerable<ClickMaterial> materials, CancellationToken ct)
    {
        await _executor.ExecuteInTransactionAsync(async (conn, tx) =>
        {
            await UpsertHeaderAsync(conn, tx, header, ct);
            foreach (var m in materials)
            {
                await UpsertMaterialAsync(conn, tx, m, ct);
            }
        }, ct);
    }

    // New: de-duplicate by TD regardless of ID_MSG
    public async Task UpsertByTdAsync(ClickHeader header, IEnumerable<ClickMaterial> materials, CancellationToken ct)
    {
        await _executor.ExecuteInTransactionAsync(async (conn, tx) =>
        {
            // Ensure header row exists for traceability
            await UpsertHeaderAsync(conn, tx, header, ct);

            foreach (var m in materials)
            {
                var exists = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT COUNT(1) FROM dbo.ClickMaterial WHERE TD = @TD", new { m.TD }, tx, cancellationToken: ct)) > 0;

                if (!exists)
                {
                    // Insert new material linked to current header
                    await InsertMaterialAsync(conn, tx, m, ct);
                }
                else
                {
                    var isReturn = string.Equals(m.MESSAGE_TYPE, "2", StringComparison.OrdinalIgnoreCase);
                    if (isReturn)
                    {
                        // Update received info and status to Recebido JEEP
                        const string sql = @"UPDATE dbo.ClickMaterial SET 
DISEGNO=@DISEGNO, PDU=@PDU, GDD=@GDD, DT_EVASIONE=@DT_EVASIONE, MDR=@MDR, QTA=@QTA, AREA_COMP=@AREA_COMP,
QTA_RECEIVED=@QTA_RECEIVED, RECEIPT_DATE=@RECEIPT_DATE, MESSAGE_TYPE=@MESSAGE_TYPE, STATUS=@STATUS
WHERE TD=@TD";
                        await conn.ExecuteAsync(new CommandDefinition(sql, new
                        {
                            m.DISEGNO,
                            m.PDU,
                            m.GDD,
                            m.DT_EVASIONE,
                            m.MDR,
                            m.QTA,
                            m.AREA_COMP,
                            m.QTA_RECEIVED,
                            m.RECEIPT_DATE,
                            m.MESSAGE_TYPE,
                            STATUS = ClickStatuses.RecebidoJeep,
                            m.TD
                        }, tx, cancellationToken: ct));
                    }
                    else
                    {
                        // MESSAGE_TYPE=1 (call). Do not create duplicates; refresh descriptive fields only, keep status as-is
                        const string sql = @"UPDATE dbo.ClickMaterial SET 
DISEGNO=@DISEGNO, PDU=@PDU, GDD=@GDD, DT_EVASIONE=@DT_EVASIONE, MDR=@MDR, QTA=@QTA, AREA_COMP=@AREA_COMP, MESSAGE_TYPE=@MESSAGE_TYPE
WHERE TD=@TD";
                        await conn.ExecuteAsync(new CommandDefinition(sql, new
                        {
                            m.DISEGNO,
                            m.PDU,
                            m.GDD,
                            m.DT_EVASIONE,
                            m.MDR,
                            m.QTA,
                            m.AREA_COMP,
                            m.MESSAGE_TYPE,
                            m.TD
                        }, tx, cancellationToken: ct));
                    }
                }
            }
        }, ct);
    }

    public async Task<(ClickHeader header, ClickMaterial material)?> GetHeaderAndMaterialAsync(string idMsg, string td, CancellationToken ct)
    {
        ClickHeader? header = null;
        ClickMaterial? material = null;

        await _executor.ExecuteInTransactionAsync(async (conn, tx) =>
        {
            const string sqlH = "SELECT ID_MSG, SENDER, TARGET, DT_RICHIESTA FROM dbo.ClickHeader WHERE ID_MSG = @ID_MSG;";
            const string sqlM = @"SELECT ID_MSG, TD, DISEGNO, PDU, GDD, DT_EVASIONE, MDR, QTA, AREA_COMP, QTA_RECEIVED, RECEIPT_DATE, MESSAGE_TYPE, STATUS
                                  FROM dbo.ClickMaterial WHERE ID_MSG = @ID_MSG AND TD = @TD;";
            header = await conn.QueryFirstOrDefaultAsync<ClickHeader>(new CommandDefinition(sqlH, new { ID_MSG = idMsg }, tx, cancellationToken: ct));
            material = await conn.QueryFirstOrDefaultAsync<ClickMaterial>(new CommandDefinition(sqlM, new { ID_MSG = idMsg, TD = td }, tx, cancellationToken: ct));
        }, ct);

        if (header is null || material is null) return null;
        return (header, material);
    }

    private static async Task UpsertHeaderAsync(IDbConnection conn, IDbTransaction tx, ClickHeader header, CancellationToken ct)
    {
        const string sql = @"
MERGE dbo.ClickHeader AS target
USING (SELECT @ID_MSG AS ID_MSG) AS source
ON (target.ID_MSG = source.ID_MSG)
WHEN MATCHED THEN UPDATE SET SENDER = @SENDER, TARGET = @TARGET, DT_RICHIESTA = @DT_RICHIESTA
WHEN NOT MATCHED THEN INSERT (ID_MSG, SENDER, TARGET, DT_RICHIESTA) VALUES (@ID_MSG, @SENDER, @TARGET, @DT_RICHIESTA);";
        await conn.ExecuteAsync(new CommandDefinition(sql, header, tx, cancellationToken: ct));
    }

    private static async Task UpsertMaterialAsync(IDbConnection conn, IDbTransaction tx, ClickMaterial mat, CancellationToken ct)
    {
        const string sql = @"
MERGE dbo.ClickMaterial AS target
USING (SELECT @ID_MSG AS ID_MSG, @TD AS TD) AS source
ON (target.ID_MSG = source.ID_MSG AND target.TD = source.TD)
WHEN MATCHED THEN UPDATE SET DISEGNO=@DISEGNO, PDU=@PDU, GDD=@GDD, DT_EVASIONE=@DT_EVASIONE, MDR=@MDR, QTA=@QTA, AREA_COMP=@AREA_COMP, QTA_RECEIVED=@QTA_RECEIVED, RECEIPT_DATE=@RECEIPT_DATE, MESSAGE_TYPE=@MESSAGE_TYPE, STATUS=@STATUS
WHEN NOT MATCHED THEN INSERT (ID_MSG, TD, DISEGNO, PDU, GDD, DT_EVASIONE, MDR, QTA, AREA_COMP, QTA_RECEIVED, RECEIPT_DATE, MESSAGE_TYPE, STATUS)
VALUES (@ID_MSG, @TD, @DISEGNO, @PDU, @GDD, @DT_EVASIONE, @MDR, @QTA, @AREA_COMP, @QTA_RECEIVED, @RECEIPT_DATE, @MESSAGE_TYPE, @STATUS);";
        await conn.ExecuteAsync(new CommandDefinition(sql, mat, tx, cancellationToken: ct));
    }

    private static async Task InsertMaterialAsync(IDbConnection conn, IDbTransaction tx, ClickMaterial mat, CancellationToken ct)
    {
        const string ins = @"INSERT INTO dbo.ClickMaterial 
(ID_MSG, TD, DISEGNO, PDU, GDD, DT_EVASIONE, MDR, QTA, AREA_COMP, QTA_RECEIVED, RECEIPT_DATE, MESSAGE_TYPE, STATUS)
VALUES (@ID_MSG, @TD, @DISEGNO, @PDU, @GDD, @DT_EVASIONE, @MDR, @QTA, @AREA_COMP, @QTA_RECEIVED, @RECEIPT_DATE, @MESSAGE_TYPE, @STATUS);";
        await conn.ExecuteAsync(new CommandDefinition(ins, mat, tx, cancellationToken: ct));
    }
}

public class DatabaseOptions
{
    public string? ConnectionString { get; set; }
}
