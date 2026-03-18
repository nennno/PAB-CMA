using System.Xml.Linq;
using System.Globalization;

namespace PAB.CMA;

public class ClickHeader
{
    public string ID_MSG { get; set; } = null!;
    public string? SENDER { get; set; }
    public string? TARGET { get; set; }
    public DateTime? DT_RICHIESTA { get; set; }
}

public class ClickMaterial
{
    public string ID_MSG { get; set; } = null!;
    public string TD { get; set; } = null!;
    public string? DISEGNO { get; set; }
    public string? PDU { get; set; }
    public string? GDD { get; set; }
    public DateTime? DT_EVASIONE { get; set; }
    public string? MDR { get; set; }
    public int? QTA { get; set; }
    public string? AREA_COMP { get; set; }
    public int? QTA_RECEIVED { get; set; }
    public DateTime? RECEIPT_DATE { get; set; }
    public string? MESSAGE_TYPE { get; set; }
    public string? STATUS { get; set; }
}

public static class ClickStatuses
{
    public const string PendenteEnvio = "Pendente Envio";
    public const string Enviado = "Enviado";
    public const string RecebidoJeep = "Recebido JEEP";
    public const string EtiquetaNaoImpressa = "Etiqueta não impressa";
}

public class ClickXmlParser
{
    public (ClickHeader header, List<ClickMaterial> materials) Parse(string xmlContent)
    {
        var doc = XDocument.Parse(xmlContent, LoadOptions.PreserveWhitespace);
        var root = doc.Root ?? throw new InvalidOperationException("XML root is null");
        if (root.Name.LocalName != "CLICK2SUPCMP")
            throw new InvalidOperationException("Unexpected root element: " + root.Name);

        var header = new ClickHeader
        {
            ID_MSG = GetAttr(root, "ID_MSG") ?? throw new InvalidOperationException("ID_MSG is required"),
            SENDER = GetAttr(root, "SENDER").NullIfEmpty(),
            TARGET = GetAttr(root, "TARGET").NullIfEmpty(),
            DT_RICHIESTA = ParseDate(GetAttr(root, "DT_RICHIESTA"))
        };

        var materials = new List<ClickMaterial>();
        foreach (var m in root.Elements("MATERIAL"))
        {
            var mat = new ClickMaterial
            {
                ID_MSG = header.ID_MSG,
                TD = GetAttr(m, "TD") ?? throw new InvalidOperationException("TD is required"),
                DISEGNO = GetAttr(m, "DISEGNO").NullIfEmpty(),
                PDU = GetAttr(m, "PDU").NullIfEmpty(),
                GDD = GetAttr(m, "GDD").NullIfEmpty(),
                DT_EVASIONE = ParseDate(GetAttr(m, "DT_EVASIONE")),
                MDR = GetAttr(m, "MDR").NullIfEmpty(),
                QTA = ParseInt(GetAttr(m, "QTA")),
                AREA_COMP = GetAttr(m, "AREA_COMP").NullIfEmpty(),
                QTA_RECEIVED = ParseInt(GetAttr(m, "QTA_RECEIVED")),
                RECEIPT_DATE = ParseDate(GetAttr(m, "RECEIPT_DATE")),
                MESSAGE_TYPE = GetAttr(m, "MESSAGE_TYPE").NullIfEmpty(),
                // STATUS will be set by ingestion workflow on arrival
            };
            materials.Add(mat);
        }

        return (header, materials);
    }

    private static string? GetAttr(XElement el, string name) => (string?)el.Attribute(name);

    internal static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        // try various formats, assuming local timezone-less dates are UTC or local? We'll parse as DateTime
        var formats = new[]
        {
            "yyyy-MM-dd","yyyyMMdd","dd/MM/yyyy","yyyy-MM-ddTHH:mm:ss","yyyy-MM-dd HH:mm:ss","dd/MM/yyyy HH:mm:ss"
        };
        if (DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return dt;
        return null; // If invalid, treat as null to be fault-tolerant
    }

    internal static int? ParseInt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
        return null;
    }
}

internal static class StringExtensions
{
    public static string? NullIfEmpty(this string? s)
        => string.IsNullOrWhiteSpace(s) ? null : s;
}
