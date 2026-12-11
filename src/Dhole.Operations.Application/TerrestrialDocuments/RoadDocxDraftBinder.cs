using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace Dhole.Operations.Application.TerrestrialDocuments;

public sealed record RoadTransportPrintData(
    string IssueDate, string LoadingDate, string LoadingPlace, string UnloadingPlace,
    string ExitCustoms, string EntryCustoms, string CargoOrigin, string Destination,
    string Driver, string Passport, string Seal, string TrailerPlate, string TractorPlate,
    string DriverLicense, string DriverNationality, string Carrier, string CarrierCode);

public sealed record RoadPartyPrintData(string Name, string Address, string TaxId, string Contact = "");
public sealed record RoadCargoPrintData(RoadCargo Cargo, string InvoiceNumbers,
    RoadPartyPrintData Exporter, RoadPartyPrintData Consignee, RoadPartyPrintData Notify);

// Draft-only binder. The sanitized, pinned template must be passed byte-for-byte.
// Do not change the original layout or claim an official issuance.
public static class RoadDocxDraftBinder
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly CultureInfo Numeric = CultureInfo.InvariantCulture;
    private static string Kg(decimal value) => value.ToString("0.000", Numeric);
    private static string Amount(decimal value) => value.ToString("0.00", Numeric);
    private static string Count(int value) => value.ToString(Numeric);

    private static XElement[] Tables(XDocument document) => document.Root!.Element(W + "body")!.Elements(W + "tbl").ToArray();
    private static XElement[] Rows(XElement table) => table.Elements(W + "tr").ToArray();
    private static XElement[] Cells(XElement row) => row.Elements(W + "tc").ToArray();
    private static XElement[] Paragraphs(XElement element) => element.Elements(W + "p").ToArray();
    private static string Text(XElement p) => string.Concat(p.Descendants(W + "t").Select(t => t.Value));

    private static void SetParagraph(XElement paragraph, string value, string? alignment = null, int size = 20)
    {
        var nodes = paragraph.Descendants(W + "t").ToArray();
        var target = nodes.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Value)) ?? nodes.FirstOrDefault();
        if (target is null)
        {
            var run = paragraph.Elements(W + "r").FirstOrDefault();
            if (run is null)
            {
                run = new XElement(W + "r");
                var style = paragraph.Element(W + "pPr")?.Element(W + "rPr");
                if (style is not null) run.Add(new XElement(style));
                paragraph.Add(run);
            }
            target = new XElement(W + "t");
            run.Add(target);
        }
        foreach (var node in nodes) node.Value = "";
        // Normalize inserted values without changing logos, borders or labels.
        var targetRun = target.Parent!;
        var properties = targetRun.Element(W + "rPr");
        if (properties is null) { properties = new XElement(W + "rPr"); targetRun.AddFirst(properties); }
        foreach (var name in new[] { "rFonts", "b", "bCs", "i", "iCs", "sz", "szCs", "color" })
            properties.Elements(W + name).Remove();
        properties.AddFirst(new XElement(W + "rFonts", new XAttribute(W + "ascii", "Arial"), new XAttribute(W + "hAnsi", "Arial"), new XAttribute(W + "cs", "Arial")));
        properties.Add(new XElement(W + "b", new XAttribute(W + "val", "0")),
            new XElement(W + "i", new XAttribute(W + "val", "0")),
            new XElement(W + "color", new XAttribute(W + "val", "000000")),
            new XElement(W + "sz", new XAttribute(W + "val", size)),
            new XElement(W + "szCs", new XAttribute(W + "val", size)));
        if (alignment is not null)
        {
            var pp = paragraph.Element(W + "pPr");
            if (pp is null) { pp = new XElement(W + "pPr"); paragraph.AddFirst(pp); }
            pp.Elements(W + "jc").Remove();
            pp.Add(new XElement(W + "jc", new XAttribute(W + "val", alignment)));
        }
        paragraph.Descendants(W + "tab").Where(x => x.Parent?.Name == W + "r").Remove();
        paragraph.Descendants(W + "br").Remove();
        target.SetAttributeValue(XNamespace.Xml + "space", "preserve");
        var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        target.Value = lines[0];
        XNode previous = target;
        foreach (var line in lines.Skip(1))
        {
            var br = new XElement(W + "br");
            var next = new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), line);
            previous.AddAfterSelf(br, next);
            previous = next;
        }
    }

    private static void SetCell(XElement cell, string value, string alignment = "left")
    {
        var paragraphs = Paragraphs(cell);
        var target = paragraphs.FirstOrDefault(p => !string.IsNullOrWhiteSpace(Text(p))) ?? paragraphs[0];
        foreach (var paragraph in paragraphs.Where(p => p != target))
            foreach (var node in paragraph.Descendants(W + "t")) node.Value = "";
        SetParagraph(target, value, alignment);
    }

    private static void Set(XElement[] rows, int row, int cell, string value) => SetCell(Cells(rows[row])[cell], value);

    private static byte[] Bind(byte[] original, bool cartaPorte, Action<XDocument> action)
    {
        RoadDocumentTemplateIdentity.Verify(original, cartaPorte);
        using var source = new MemoryStream(original, writable: false);
        using var input = new ZipArchive(source, ZipArchiveMode.Read);
        using var destination = new MemoryStream();
        using (var output = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                var copy = output.CreateEntry(entry.FullName);
                copy.LastWriteTime = entry.LastWriteTime;
                using var from = entry.Open();
                using var to = copy.Open();
                if (entry.FullName == "word/document.xml")
                {
                    var document = XDocument.Load(from, LoadOptions.PreserveWhitespace);
                    action(document);
                    // The blank source form retains its original labels. A generated draft
                    // must not present itself as the official original, even in a header.
                    foreach (var node in document.Descendants(W + "t").Where(n => n.Value.Trim() == "ORIGINAL").ToArray())
                    {
                        node.Value = "BORRADOR";
                        var run = node.Parent!;
                        var props = run.Element(W + "rPr");
                        if (props is null) { props = new XElement(W + "rPr"); run.AddFirst(props); }
                        foreach (var name in new[] { "sz", "szCs" }) props.Elements(W + name).Remove();
                        props.Add(new XElement(W + "sz", new XAttribute(W + "val", "16")),
                            new XElement(W + "szCs", new XAttribute(W + "val", "16")));
                    }
                    document.Save(to, SaveOptions.DisableFormatting);
                }
                else from.CopyTo(to);
            }
        }
        return destination.ToArray();
    }

    public static byte[] CartaPorteDraft(byte[] original, RoadTransportPrintData t, RoadCargoPrintData p)
    {
        var c = p.Cargo;
        if (c.Issuer != RoadDocumentIssuer.Own || RoadDocumentRules.ValidatePreview(c).Count != 0)
            throw new InvalidOperationException("CARTA_PORTE_NOT_READY_OR_EXTERNAL");
        // Preserve the fixed-height original and fail closed for obvious overflow.
        // Visual validation must still confirm text wrapping and alignment.
        if (c.Lines.Count > 6 || c.Lines.Any(l => l.Description.Contains('\n') || l.Description.Contains('\r')))
            throw new InvalidOperationException("CARTA_PORTE_LAYOUT_REQUIRES_REVIEW");
        return Bind(original, true, document =>
        {
            var tables = Tables(document);
            Set(Rows(tables[0]), 0, 2, RoadDocumentRules.PreviewReference(c.CpNumber));
            var rows = Rows(tables[1]);
            Set(rows, 0, 1, t.IssueDate); Set(rows, 0, 3, t.Driver);
            Set(rows, 1, 1, t.LoadingPlace); Set(rows, 1, 3, t.Passport);
            Set(rows, 2, 1, t.ExitCustoms); Set(rows, 2, 3, t.Seal);
            Set(rows, 3, 1, t.EntryCustoms); Set(rows, 3, 3, t.TrailerPlate);
            Set(rows, 4, 3, t.TractorPlate);
            Set(rows, 5, 1, t.CargoOrigin); Set(rows, 5, 3, t.DriverLicense);
            Set(rows, 6, 1, t.UnloadingPlace); Set(rows, 6, 3, t.DriverNationality);
            Set(rows, 7, 1, p.InvoiceNumbers); Set(rows, 7, 3, t.Destination);
            Set(rows, 8, 1, p.Exporter.Name); Set(rows, 8, 3, p.Consignee.Name);
            Set(rows, 9, 1, p.Exporter.Address); Set(rows, 9, 3, p.Consignee.Address);
            Set(rows, 10, 1, p.Exporter.TaxId); Set(rows, 10, 3, p.Consignee.TaxId);
            Set(rows, 11, 1, p.Notify.Name); Set(rows, 11, 3, p.Notify.TaxId);
            Set(rows, 12, 1, t.Carrier); Set(rows, 12, 3, t.CarrierCode);
            var detail = Cells(rows[15]);
            var counts = Paragraphs(detail[0]); var descriptions = Paragraphs(detail[1]); var weights = Paragraphs(detail[2]);
            // Use the existing six merchandise paragraph slots; do not insert line
            // breaks or change table/paragraph geometry to fit additional records.
            for (var i = 0; i < 6; i++)
            {
                var line = i < c.Lines.Count ? c.Lines[i] : null;
                SetParagraph(counts[i], line is null ? "" : Count(line.Packages), "center");
                SetParagraph(descriptions[i], line?.Description ?? "", "left");
                SetParagraph(weights[i], line is null ? "" : Kg(line.GrossWeightKg), "right");
            }
            SetParagraph(descriptions[6], "");
            SetParagraph(counts[8], Count(c.TotalPackages), "center"); SetParagraph(weights[9], Kg(c.TotalGrossWeightKg), "right");
            Set(rows, 16, 1, c.Payment?.ToString().ToUpperInvariant() ?? "");
            Set(rows, 16, 2, c.Currency == "USD" ? "USD$" : c.Currency);
            Set(rows, 16, 4, c.InternationalFreight.HasValue ? Amount(c.InternationalFreight.Value) : "");
            Set(rows, 17, 3, c.Insurance.HasValue ? "SEGURO" : "");
            Set(rows, 17, 4, c.Insurance.HasValue ? Amount(c.Insurance.Value) : "");
            Set(rows, 18, 4, c.InternationalFreight.HasValue ? Amount(c.TotalFreightAndInsurance) : "");
        });
    }

    public static byte[] ManifestDraft(byte[] original, RoadTransportPrintData t, RoadManifest manifest,
        IReadOnlyDictionary<Guid, RoadCargoPrintData> printData)
    {
        if (manifest.Cargos.Count == 0 || manifest.Cargos.Select(c => c.CaseId).Distinct().Count() != manifest.Cargos.Count ||
            manifest.Cargos.Any(c => RoadDocumentRules.ValidatePreview(c).Count != 0))
            throw new InvalidOperationException("MANIFEST_NOT_READY");
        return Bind(original, false, document =>
        {
            var body = document.Root!.Element(W + "body")!;
            var paragraphs = Paragraphs(body);
            SetParagraph(paragraphs[3], "MANIFIESTO DE CARGA No. " + RoadDocumentRules.PreviewReference(manifest.Number), "center", 22);
            SetParagraph(paragraphs[4], t.CargoOrigin);
            var tables = Tables(document);
            var header = Rows(tables[0]);
            Set(header, 0, 1, t.ExitCustoms); Set(header, 0, 3, t.Destination);
            Set(header, 1, 1, t.LoadingPlace); Set(header, 1, 3, t.UnloadingPlace);
            Set(header, 2, 1, t.TrailerPlate); Set(header, 2, 3, t.Carrier);
            Set(header, 3, 1, t.TractorPlate); Set(header, 3, 3, t.CarrierCode);
            Set(header, 4, 1, t.Seal);
            Set(header, 5, 1, t.Driver); Set(header, 5, 3, t.EntryCustoms);
            Set(header, 6, 1, t.Passport); Set(header, 6, 3, t.LoadingDate);
            var templateRow = Rows(tables[1])[1];
            // Copy the original row style verbatim for each cargo. Multiple-page
            // layout and totals positioning need visual verification before issue.
            foreach (var cargo in manifest.Cargos)
            {
                if (!printData.TryGetValue(cargo.CaseId, out var p))
                    throw new InvalidOperationException("MANIFEST_PRINT_DATA_REQUIRED");
                var row = new XElement(templateRow);
                var cells = Cells(row);
                SetParty(cells[0], p.Exporter); SetParty(cells[1], p.Consignee); SetParty(cells[2], p.Notify);
                SetCell(cells[3], cargo.CpNumber, "center");
                SetCell(cells[4], string.Join("\n", cargo.Lines.Select(l => l.Description)));
                SetCell(cells[5], Kg(cargo.TotalGrossWeightKg), "right"); SetCell(cells[6], Count(cargo.TotalPackages), "center");
                templateRow.AddBeforeSelf(row);
            }
            templateRow.Remove();
            var totals = Rows(tables[2]);
            Set(totals, 0, 1, Kg(manifest.TotalGrossWeightKg) + " KGS");
            Set(totals, 0, 2, Count(manifest.TotalPackages) + " PIEZAS");
        });
    }

    private static void SetParty(XElement cell, RoadPartyPrintData party)
    {
        SetCell(cell, string.Join("\n", new[] { party.Name, party.TaxId, party.Address, party.Contact }
            .Where(x => !string.IsNullOrWhiteSpace(x))));
    }
}
