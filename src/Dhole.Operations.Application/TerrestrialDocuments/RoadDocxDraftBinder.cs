using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace Dhole.Operations.Application.TerrestrialDocuments;

public sealed record RoadTransportPrintData(
    string IssueDate, string LoadingDate, string LoadingPlace, string UnloadingPlace,
    string ExitCustoms, string EntryCustoms, string CargoOrigin, string Destination,
    string Driver, string Passport, string Seal, string TrailerPlate, string TractorPlate,
    string DriverLicense, string DriverNationality, string Carrier, string CarrierCode,
    string FinalDeliveryPlace = "");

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

    // The sanitized source retains each original paragraph and run's formatting.
    // Never normalize fonts, point sizes, emphasis, tabs, spacing, or alignment.
    // Fill an empty text slot, or use the exact paragraph-mark formatting if the
    // sanitizer removed the empty run. Do not touch neighboring static text.
    private static XElement ValueRun(XElement paragraph)
    {
        var runs = paragraph.Elements(W + "r").ToArray();
        var run = runs.FirstOrDefault(r => r.Elements(W + "t").Any(t => t.Value.Length == 0))
            ?? runs.FirstOrDefault(r => !r.Descendants(W + "t").Any(t => !string.IsNullOrWhiteSpace(t.Value))
                && !r.Elements().Any(e => e.Name == W + "drawing" || e.Name == W + "pict" || e.Name == W + "br"));
        if (run is not null) return run;
        run = new XElement(W + "r");
        var style = paragraph.Element(W + "pPr")?.Element(W + "rPr");
        if (style is not null) run.Add(new XElement(style));
        paragraph.Add(run);
        return run;
    }

    private static void PutText(XElement run, string value)
    {
        var target = run.Elements(W + "t").FirstOrDefault(t => t.Value.Length == 0);
        if (target is null)
        {
            target = new XElement(W + "t");
            // Retain existing tab stops and their original order; insert the
            // field before trailing placeholders rather than removing them.
            var tab = run.Elements(W + "tab").FirstOrDefault();
            if (tab is not null) tab.AddBeforeSelf(target);
            else run.Add(target);
        }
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

    private static void SetParagraph(XElement paragraph, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (!string.IsNullOrWhiteSpace(Text(paragraph)))
            throw new InvalidOperationException("ROAD_TEMPLATE_SLOT_CONTAINS_STATIC_TEXT");
        PutText(ValueRun(paragraph), value);
    }

    private static void SetCell(XElement cell, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        var target = Paragraphs(cell).FirstOrDefault(p => string.IsNullOrWhiteSpace(Text(p)))
            ?? throw new InvalidOperationException("ROAD_TEMPLATE_SLOT_NOT_FOUND");
        SetParagraph(target, value);
    }

    private static void Set(XElement[] rows, int row, int cell, string value) => SetCell(Cells(rows[row])[cell], value);

    // Static heading text must keep its original individual runs, including
    // character spacing and emphasis. Reuse a blank run after the heading.
    private static void AppendReference(XElement paragraph, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return;
        var last = paragraph.Elements(W + "r").Last(r => r.Elements(W + "t").Any(t => !string.IsNullOrWhiteSpace(t.Value)));
        var run = last.ElementsAfterSelf(W + "r").FirstOrDefault(r => !r.Descendants(W + "t").Any(t => !string.IsNullOrWhiteSpace(t.Value)));
        if (run is null)
        {
            run = new XElement(W + "r");
            var style = last.Element(W + "rPr");
            if (style is not null) run.Add(new XElement(style));
            last.AddAfterSelf(run);
        }
        // Word trims trailing whitespace unless explicitly preserved.
        var label = last.Elements(W + "t").Last();
        label.SetAttributeValue(XNamespace.Xml + "space", "preserve");
        PutText(run, reference.Trim());
    }

    private static void SetManifestWeight(XElement cell, string weight)
    {
        var paragraph = Paragraphs(cell).Single(p => Text(p).Trim() == "KGS");
        var suffix = paragraph.Elements(W + "r").First(r => r.Elements(W + "t").Any(t => t.Value.Trim() == "KGS"));
        // Preserve the existing KGS label, and inherit its original run style.
        var run = suffix.ElementsBeforeSelf(W + "r").LastOrDefault(r => !r.Descendants(W + "t").Any(t => !string.IsNullOrWhiteSpace(t.Value)));
        if (run is null)
        {
            run = new XElement(W + "r");
            if (suffix.Element(W + "rPr") is { } style) run.Add(new XElement(style));
            suffix.AddBeforeSelf(run);
        }
        PutText(run, weight + " ");
    }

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
                    // Only standalone red copy labels are draft labels. The
                    // legal wording mentioning ORIGINAL is not a copy label.
                    foreach (var paragraph in document.Descendants(W + "p"))
                    {
                        var nodes = paragraph.Elements(W + "r").SelectMany(r => r.Elements(W + "t")).ToArray();
                        if (string.Concat(nodes.Select(n => n.Value)).Trim() != "ORIGINAL") continue;
                        var node = nodes.SingleOrDefault(n => n.Value.Trim() == "ORIGINAL");
                        if (node is null) continue;
                        node.Value = "BORRADOR";
                        // The manifest's longer draft label would wrap at the
                        // original 24pt in its fixed-width box. Only this
                        // generated label uses 20pt; keep its color and weight.
                        if (!cartaPorte)
                        {
                            var run = node.Parent!;
                            var properties = run.Element(W + "rPr");
                            if (properties is null) { properties = new XElement(W + "rPr"); run.AddFirst(properties); }
                            foreach (var name in new[] { "sz", "szCs" }) properties.Elements(W + name).Remove();
                            properties.Add(new XElement(W + "sz", new XAttribute(W + "val", "40")),
                                new XElement(W + "szCs", new XAttribute(W + "val", "40")));
                        }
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
            Set(Rows(tables[0]), 0, 2, c.CpNumber);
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
                SetParagraph(counts[i], line is null ? "" : Count(line.Packages));
                SetParagraph(descriptions[i], line?.Description ?? "");
                SetParagraph(weights[i], line is null ? "" : Kg(line.GrossWeightKg));
            }
            SetParagraph(descriptions[6], "");
            SetParagraph(counts[8], Count(c.TotalPackages)); SetParagraph(weights[9], Kg(c.TotalGrossWeightKg));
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
            AppendReference(paragraphs[3], manifest.Number);
            SetParagraph(paragraphs[4], t.CargoOrigin);
            var tables = Tables(document);
            var header = Rows(tables[0]);
            Set(header, 0, 1, t.ExitCustoms); Set(header, 0, 3, t.FinalDeliveryPlace);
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
                SetCell(cells[3], cargo.CpNumber);
                SetCell(cells[4], string.Join("\n", cargo.Lines.Select(l => l.Description)));
                SetCell(cells[5], Kg(cargo.TotalGrossWeightKg)); SetCell(cells[6], Count(cargo.TotalPackages));
                templateRow.AddBeforeSelf(row);
            }
            templateRow.Remove();
            var totals = Rows(tables[2]);
            SetManifestWeight(Cells(totals[0])[1], Kg(manifest.TotalGrossWeightKg));
            Set(totals, 0, 2, Count(manifest.TotalPackages) + " PIEZAS");
        });
    }

    private static void SetParty(XElement cell, RoadPartyPrintData party)
    {
        var paragraphs = Paragraphs(cell);
        SetParagraph(paragraphs[0], party.Name);
        var details = new[] { party.TaxId, party.Address, party.Contact }
            .Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        if (details.Length == 0) return;
        if (paragraphs.Length > 1)
        {
            // Use existing detail slots, which may have different font sizes
            // from the name. Only add line breaks for real extra content.
            for (var i = 0; i < Math.Min(details.Length, paragraphs.Length - 1); i++)
                SetParagraph(paragraphs[i + 1], i == paragraphs.Length - 2
                    ? string.Join("\n", details.Skip(i)) : details[i]);
        }
        else
        {
            var run = ValueRun(paragraphs[0]);
            var style = paragraphs[0].Element(W + "pPr")?.Element(W + "rPr");
            if (style is not null && run.Element(W + "rPr") is null) run.AddFirst(new XElement(style));
            run.Add(new XElement(W + "br"));
            PutText(run, string.Join("\n", details));
        }
    }
}
