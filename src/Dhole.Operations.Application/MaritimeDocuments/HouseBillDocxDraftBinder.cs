using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace Dhole.Operations.Application.MaritimeDocuments;

// Pinned sanitized layout derived from the supplied one-container draft.
// No external BL number, historical barcode, issue date or original stamp can enter this draft.
public static class HouseBillDocxDraftBinder
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string TemplateSha256 = "b180c1c1a283eb92d54679a5c4f75684b015eddd90e175016d684459f6d1c06d";
    private const int LinesPerPage = 2;
    private const int CargoRowHeight = 5;
    private static readonly CultureInfo DocumentCulture = CultureInfo.GetCultureInfo("es-ES");
    private static string Number(decimal? n) => n?.ToString("N2", DocumentCulture) ?? "PENDING";
    private static string VolumeNumber(decimal? n) => n?.ToString("#,0.00#", DocumentCulture) ?? "PENDING";
    private static string Number(long? n) => n?.ToString("N0", DocumentCulture) ?? "PENDING";
    private static string Present(string? s) => string.IsNullOrWhiteSpace(s) ? "PENDING" : s.Trim();
    private static string Combine(params string?[] values) =>
        string.Join("\n", values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()));

    // Conservative, explicit layout bounds. Never silently truncate an address,
    // goods description, container identifier, or measurement.
    private static string[] Wrap(string? value, int width, int height)
    {
        var result = new List<string>();
        foreach (var paragraph in Present(value).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.Length > width) throw new InvalidOperationException("HBL_LAYOUT_FIELD_TOO_LONG");
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    result.Add(line);
                    line = "";
                }
                line = line.Length == 0 ? word : line + " " + word;
            }
            result.Add(line);
        }
        if (result.Count > height) throw new InvalidOperationException("HBL_LAYOUT_FIELD_TOO_LONG");
        return result.ToArray();
    }

    private static string Fit(string? value, int width, int height = 1) =>
        string.Join("\n", Wrap(value, width, height));

    private static string Party(HouseBillParty? party) => Fit(
        Combine(party?.Name, party?.TaxId is { Length: > 0 } tax ? "TAX: " + tax : null,
            party?.Address, party?.Phone, party?.Email), 57, 5);

    private static string CargoColumn(HouseBillCargoLine[] rows, Func<HouseBillCargoLine, string> value, int width, string? total = null)
    {
        if (rows.Length == 0 && total is null) return "PENDING";
        var lines = new List<string>();
        foreach (var row in rows)
        {
            var wrapped = Wrap(value(row), width, CargoRowHeight);
            lines.AddRange(wrapped);
            lines.AddRange(Enumerable.Repeat("", CargoRowHeight - wrapped.Length));
        }
        if (total is not null)
        {
            if (rows.Length == 0) lines.Add("PENDING");
            lines.AddRange(Wrap(total, width, 3));
        }
        return string.Join("\n", lines).TrimEnd('\n');
    }

    private static (string Freight, string Prepaid, string Collect) DocumentCharges(HouseBillDraft draft, int pageIndex)
    {
        if (pageIndex > 0) return ("SEE PAGE 1", "", "");
        string Money(HouseBillChargeAmount? charge) => charge is null ? "PENDING" :
            charge.Currency + " " + Number(charge.Amount);
        var rows = new List<string> { "FLETE INTERNACIONAL " +
            (draft.InternationalFreight.HasValue ? draft.Currency + " " + Number(draft.InternationalFreight) : "PENDING") };
        if (draft.IncludeExw) rows.Add("CARGOS EXW " + Money(draft.OriginCharges));
        if (draft.IncludeThc) rows.Add("CARGOS THC/D " + Money(draft.ThcCharges));
        if (draft.PanamaCostaRica) rows.Add("FLETE INTERNACIONAL TERRESTRE PTY - CRC " + Money(draft.LandFreight));
        var lines = new List<string>();
        var prepaid = new List<string>();
        var collect = new List<string>();
        foreach (var row in rows)
        {
            var wrapped = Wrap(row, 32, 3);
            for (var i = 0; i < wrapped.Length; i++)
            {
                lines.Add(wrapped[i]);
                prepaid.Add(i == 0 && draft.FreightPayment == "Prepaid" ? "X" : "");
                collect.Add(i == 0 && draft.FreightPayment == "Collect" ? "X" : "");
            }
        }
        if (lines.Count > 8) throw new InvalidOperationException("HBL_LAYOUT_FIELD_TOO_LONG");
        return (string.Join("\n", lines), string.Join("\n", prepaid).TrimEnd('\n'),
            string.Join("\n", collect).TrimEnd('\n'));
    }

    public static byte[] Render(byte[] original, HouseBillDraft draft, string caseReference)
    {
        if (!Convert.ToHexString(SHA256.HashData(original)).Equals(TemplateSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("HBL_TEMPLATE_INVALID");
        if (HouseBillDraftRules.ValidateDraft(draft).Count != 0)
            throw new InvalidOperationException("HBL_DRAFT_INVALID");
        var all = (draft.Lines ?? []).ToArray();
        var pages = Math.Max(1, (all.Length + LinesPerPage - 1) / LinesPerPage);
        var totals = HouseBillDraftRules.Totals(draft);

        using var memory = new MemoryStream();
        memory.Write(original);
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = archive.GetEntry("word/document.xml") ?? throw new InvalidOperationException("HBL_TEMPLATE_INVALID");
            XDocument xml;
            using (var stream = entry.Open()) xml = XDocument.Load(stream);
            var body = xml.Root?.Element(W + "body") ?? throw new InvalidOperationException("HBL_TEMPLATE_INVALID");
            var originalPage = body.Elements(W + "p").Single();
            var section = body.Element(W + "sectPr") ?? throw new InvalidOperationException("HBL_TEMPLATE_INVALID");
            originalPage.Remove();
            for (var pageIndex = 0; pageIndex < pages; pageIndex++)
            {
                var page = new XElement(originalPage);
                if (pageIndex > 0)
                {
                    var properties = page.Element(W + "pPr");
                    if (properties is null)
                    {
                        properties = new XElement(W + "pPr");
                        page.AddFirst(properties);
                    }
                    properties.AddFirst(new XElement(W + "pageBreakBefore"));
                    foreach (var shape in page.Descendants().Where(e => e.Name.LocalName is "docPr" or "cNvPr"))
                        if (uint.TryParse((string?)shape.Attribute("id"), out var id))
                            shape.SetAttributeValue("id", id + (uint)pageIndex * 1000);
                }

                var rows = all.Skip(pageIndex * LinesPerPage).Take(LinesPerPage).ToArray();
                var charges = DocumentCharges(draft, pageIndex);
                var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["shipper"] = Party(draft.Shipper),
                    ["consignee"] = Party(draft.Consignee),
                    ["notify"] = Party(draft.NotifyParty),
                    ["booking"] = Fit(draft.BookingNumber, 22, 2),
                    ["bill"] = Fit(Combine(draft.BillNumber ?? "PENDING", $"{pageIndex + 1}/{pages}"), 32, 2),
                    ["export"] = Fit(draft.ExportReferences, 45),
                    ["forwarder"] = Fit(draft.ForwardingAgent, 55, 4),
                    ["origin"] = Fit(draft.OriginCountry, 27),
                    ["deliveryAgent"] = Fit(draft.DeliveryAgent, 55, 5),
                    ["payable"] = Fit(draft.FreightPayableAt, 28),
                    ["movement"] = Fit(draft.MovementType, 28),
                    ["carriage"] = Fit(draft.InitialCarriage, 27),
                    ["receipt"] = Fit(draft.PlaceOfReceipt, 31),
                    ["vessel"] = Fit(string.Join(" / ", new[] { draft.Vessel, draft.Voyage }.Where(v => !string.IsNullOrWhiteSpace(v))), 27),
                    ["pol"] = Fit(draft.PortOfLoading, 31),
                    ["pod"] = Fit(draft.PortOfDischarge, 27),
                    ["delivery"] = Fit(draft.PlaceOfDelivery, 31),
                    ["marks"] = CargoColumn(rows, r => Combine(r.ContainerNumber, r.SealNumber is { Length: > 0 } seal ? "Seal: " + seal : null, r.Marks), 22),
                    ["packages"] = CargoColumn(rows, r => Combine(Number((long?)r.Packages), r.EquipmentType is { Length: > 0 } || r.ContainerNumber is { Length: > 0 } ? Present(r.PackageType) : r.PackageType), 13),
                    ["description"] = CargoColumn(rows, r => Combine(r.EquipmentType is { Length: > 0 } equipment ? "1x" + equipment : null, r.Description), 37),
                    ["weight"] = CargoColumn(rows, r => Number(r.GrossWeightKg) + " KGS", 13,
                        (pages > 1 ? "TOTAL (ALL)" : "TOTAL") + "\n" + Number(totals.GrossWeightKg) + " KGS"),
                    ["volume"] = CargoColumn(rows, r => VolumeNumber(r.MeasurementCbm) + " CBM", 19,
                        (pages > 1 ? "TOTAL (ALL)" : "TOTAL") + "\n" + VolumeNumber(totals.MeasurementCbm) + " CBM"),
                    ["total"] = Fit(Number(totals.Packages) + (pages > 1 ? " (ALL)" : ""), 22),
                    ["collect"] = charges.Collect,
                    ["prepaid"] = charges.Prepaid,
                    ["freight"] = charges.Freight,
                    ["date"] = "NOT ISSUED"
                };
                foreach (var (key, value) in fields)
                {
                    var marker = "[[" + key + "]]";
                    var targets = page.Descendants(W + "t").Where(t => t.Value.Contains(marker, StringComparison.Ordinal)).ToArray();
                    if (targets.Length != 1) throw new InvalidOperationException("HBL_TEMPLATE_INVALID");
                    var t = targets[0];
                    var values = t.Value.Replace(marker, value, StringComparison.Ordinal).Split('\n');
                    t.Value = values[0];
                    XNode previous = t;
                    foreach (var line in values.Skip(1))
                    {
                        var br = new XElement(W + "br");
                        var next = new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), line);
                        previous.AddAfterSelf(br, next);
                        previous = next;
                    }
                }
                if (page.Descendants(W + "t").Any(t => t.Value.Contains("[[", StringComparison.Ordinal)))
                    throw new InvalidOperationException("HBL_TEMPLATE_INVALID");
                section.AddBeforeSelf(page);
            }
            entry.Delete();
            using var output = archive.CreateEntry("word/document.xml").Open();
            xml.Save(output);
        }
        return memory.ToArray();
    }
}
