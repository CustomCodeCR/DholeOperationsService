using System.Globalization;
using System.Text.RegularExpressions;

namespace Dhole.Operations.Application.TerrestrialDocuments;

public sealed record RoadOcrField(string Key, string Value, string Evidence, int Line, int? Page = null);
public sealed record RoadOcrRow(int Packages, string Description, decimal GrossWeightKg, string Evidence, int Line);

public static class RoadOcrReview
{
    public static readonly string[] EditableFields = [
        "invoiceNumber", "shipper", "consignee", "notifyParty", "shipperAddress", "consigneeAddress",
        "shipperTaxId", "consigneeTaxId", "notifyTaxId", "loadingPlace", "unloadingPlace", "finalDeliveryPlace", "exitCustoms",
        "entryCustoms", "driver", "passport", "driverLicense", "driverNationality", "trailerPlate",
        "tractorPlate", "sealNumber", "carrier", "carrierCode", "loadingDate", "cargoOrigin", "destination"
    ];
    public static readonly string[] EvidenceOnlyFields = ["packages", "grossWeight", "netWeight", "totalAmount", "containerNumber"];
    private static readonly (string Key, string Pattern)[] Labels = [
        ("shipperAddress", @"(?:Direcci[oó]n (?:del )?exportador|Shipper address)"),
        ("consigneeAddress", @"(?:Direcci[oó]n (?:del )?consignatario|Consignee address)"),
        ("shipperTaxId", @"(?:C[eé]dula (?:del )?exportador|Shipper tax ID)"),
        ("consigneeTaxId", @"(?:RUC (?:del )?consignatario|Consignee tax ID)"),
        ("notifyTaxId", @"(?:RUC (?:de )?notify|Notify tax ID)"),
        ("loadingPlace", @"(?:Lugar de carga|Loading place|Place of loading)"),
        ("unloadingPlace", @"(?:Lugar de descarga|Unloading place|Place of unloading)"),
        ("finalDeliveryPlace", @"(?:Destino final de la mercader[ií]a|Destino final de la mercanc[ií]a|Final delivery place)"),
        ("exitCustoms", @"(?:Aduana de salida|Exit customs)"),
        ("entryCustoms", @"(?:Aduana de ingreso|Entry customs)"),
        ("driver", @"(?:Nombre (?:del? )?(?:chofer|conductor)|Chofer|Conductor|Driver)"),
        ("passport", @"(?:Pasaporte(?: No\.?)?|Passport(?: No\.?)?)"),
        ("driverLicense", @"(?:Licencia(?: de conducir)?|Driver license)"),
        ("driverNationality", @"(?:Nacionalidad(?: del conductor)?|Driver nationality)"),
        ("trailerPlate", @"(?:Placa (?:del? )?furg[oó]n|Trailer plate)"),
        ("tractorPlate", @"(?:Placa (?:del? )?cabezal|Tractor plate)"),
        ("carrier", @"(?:Transportista|Carrier)"),
        ("carrierCode", @"(?:C[oó]digo (?:del? )?transportista|Carrier code)"),
        ("loadingDate", @"(?:Fecha de carga|Loading date)"),
        ("cargoOrigin", @"(?:Procedencia de carga|Pa[ií]s de origen|Country of origin)"),
        ("destination", @"(?:Pa[ií]s de destino|Destination country)")
    ];
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    public static bool ValidFields(Dictionary<string, string>? fields) =>
        fields is null || (fields.Count <= EditableFields.Length && fields.All(x =>
            EditableFields.Contains(x.Key, StringComparer.Ordinal) && x.Value is { Length: <= 250 }));

    public static IReadOnlyList<RoadOcrField> AdditionalFields(string text)
    {
        var result = new List<RoadOcrField>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length && result.Count < 100; i++)
        {
            var line = lines[i].Trim();
            if (line.Length is 0 or > 1000) continue;
            foreach (var (key, pattern) in Labels)
            {
                var match = Regex.Match(line, @"^\s*" + pattern + @"\s*[:\-]\s*(?<value>.+?)\s*$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
                if (match.Success && match.Groups["value"].Value is { Length: > 0 and <= 250 } value)
                    result.Add(new(key, value, line, i + 1));
            }
        }
        return result;
    }

    // Accept only explicit tabular rows under a header identifying packages,
    // description and gross kilograms. Never turn document totals or invoice
    // amounts into cargo lines; ambiguous numeric formats require manual entry.
    public static IReadOnlyList<RoadOcrRow> Rows(string text)
    {
        var result = new List<RoadOcrRow>();
        var lines = text.Split('\n');
        int packages = -1, description = -1, weight = -1, columns = 0;
        for (var i = 0; i < lines.Length && result.Count < 200; i++)
        {
            var line = lines[i].Trim();
            if (line.Length is 0 or > 1500) { packages = -1; continue; }
            if (!line.Contains('|') && !line.Contains('\t') && !line.Contains(';')) { packages = -1; continue; }
            var delimiter = line.Contains('|') ? '|' : line.Contains('\t') ? '\t' : ';';
            var cells = line.Trim(delimiter).Split(delimiter).Select(c => c.Trim()).ToArray();
            var p = Array.FindIndex(cells, c => Regex.IsMatch(c, @"^(?:bultos|packages|no\.? of packages|cantidad de bultos)$", RegexOptions.IgnoreCase, Timeout));
            var d = Array.FindIndex(cells, c => Regex.IsMatch(c, @"^(?:descripci[oó]n(?: de mercanc[ií]a)?|description(?: of goods)?)$", RegexOptions.IgnoreCase, Timeout));
            var w = Array.FindIndex(cells, c => Regex.IsMatch(c, @"^(?:peso bruto|gross weight)\s*\(?\s*kgs?\.?\s*\)?$", RegexOptions.IgnoreCase, Timeout));
            if (p >= 0 && d >= 0 && w >= 0) { packages = p; description = d; weight = w; columns = cells.Length; continue; }
            if (packages < 0 || cells.Length != columns) continue;
            if (cells.All(c => Regex.IsMatch(c, @"^[:\- ]+$", RegexOptions.CultureInvariant, Timeout))) continue;
            if (cells.Any(c => Regex.IsMatch(c, @"\b(?:total(?:es|s)?|subtotal|grand total)\b", RegexOptions.IgnoreCase, Timeout))) continue;
            var raw = cells[weight];
            // Plain invariant decimals only: 1.234 and 1,234 can both be ambiguous
            // in bilingual documents. Require explicit decimal point with 1-2 digits,
            // or 3 digits with a KG suffix and user review.
            if (!Regex.IsMatch(raw, @"^\d+(?:\.\d{1,3})?(?:\s*kgs?)?$", RegexOptions.IgnoreCase, Timeout)) continue;
            raw = Regex.Replace(raw, @"\s*kgs?$", "", RegexOptions.IgnoreCase, Timeout);
            if (!int.TryParse(cells[packages], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is <= 0 or > 10000000 ||
                !decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var kg) || kg is <= 0 or > 1000000000m ||
                cells[description].Length is 0 or > 1000) continue;
            result.Add(new(count, cells[description], kg, line, i + 1));
        }
        return result;
    }
}
