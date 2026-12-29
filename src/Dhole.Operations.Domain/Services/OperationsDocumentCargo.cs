using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Document preparation only. Never constitutes an issued transport/customs document.</summary>
public static class OperationsDocumentCargo
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "MANIFEST_MASTER", "MANIFEST_COUNTRY", "MANIFEST_CHILD", "CARTA_PORTE", "BL",
        "HBL", "MAWB", "HAWB", "PACKING_LIST", "PRE_ALERT", "CARGO_DECLARATION"
    };
    public static bool IsMaster(string kind) => kind is "MANIFEST_MASTER" or "MANIFEST_COUNTRY";
    public record Equipment(Guid Id, int Position, string? Number, string? Seal, string? Type, string? CatalogCode, string? VehiclePlate);
    public record Amounts(long? Packages, decimal? GrossKg, decimal? NetKg, decimal? VolumeCbm,
        decimal? VolumetricKg, decimal? ChargeableKg)
    {
        public decimal? GrossLb => GrossKg / 0.45359237m;
        public decimal? NetLb => NetKg / 0.45359237m;
        public decimal? VolumeCft => VolumeCbm / 0.028316846592m;
    }
    public record Shipment(Guid CaseId, string Idtra, string? Country, string Modality, bool Confirmed, decimal? AirFactor,
        Equipment[] Equipment, OperationsCargoDetail.CalculatedLine[] Lines, Amounts Totals,
        decimal? EstimatedGrossKg, string? LegacyDescription, OperationsCargoDetail.Measurement? LegacyWeight,
        OperationsCargoDetail.Measurement? LegacyVolume, string[] Blockers);
    public record Group(string? Key, Amounts Totals, int Lines);
    public record Projection(string Kind, Guid? ConsolidationId, string? Country, Shipment[] Shipments,
        Amounts Totals, Group[] ByCountry, Group[] ByEquipment, Group[] ByPackage, Group[] ByCommodity, string[] Blockers);
    public record Envelope(int SchemaVersion, Guid UserId, DateTimeOffset CreatedAtUtc, int Version,
        string? TemplateVersion, string? TemplateSha256, Projection Cargo);
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string Hash(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    public static string Fingerprint(Projection cargo) => Hash(JsonSerializer.Serialize(cargo, Json));
    public static Envelope Capture(Projection cargo, Guid actor, DateTimeOffset at, int version,
        string? templateVersion = null, string? templateSha256 = null)
    {
        if (actor == Guid.Empty || version < 1 || (templateVersion is null) != (templateSha256 is null) ||
            templateVersion is not null && (string.IsNullOrWhiteSpace(templateVersion) || templateVersion.Length > 160 ||
                templateSha256 is not { Length: 64 } || !templateSha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("Invalid snapshot identity.");
        return new(1, actor, at, version, templateVersion, templateSha256, cargo);
    }

    // Future official renderers must supply their own template-specific mandatory-field validator.
    // The immutable data cannot be labelled as issued solely because physical cargo is confirmed.
    public static Envelope CaptureForIssuance(Projection cargo, Guid actor, DateTimeOffset at, int documentVersion,
        string templateVersion, string templateSha256, Func<Projection, IReadOnlyList<string>> validateOfficialFields)
    {
        if (string.IsNullOrWhiteSpace(templateVersion) || cargo.Blockers.Length != 0 ||
            validateOfficialFields(cargo).Count != 0)
            throw new InvalidOperationException("OPERATIONS_DOCUMENT_ISSUANCE_BLOCKED");
        return Capture(cargo, actor, at, documentVersion, templateVersion, templateSha256);
    }

    private static Amounts From(OperationsCargoDetail.Totals t) =>
        new(t.Packages, t.GrossKg, t.NetKg, t.VolumeCbm, t.VolumetricKg, t.ChargeableKg);
    private static Amounts Combine(IEnumerable<Amounts> values)
    {
        var all = values.ToArray();
        decimal? Known(Func<Amounts, decimal?> get) => all.Length > 0 && all.All(a => get(a).HasValue) ? all.Sum(get) : null;
        return new(all.Length > 0 && all.All(a => a.Packages.HasValue) ? all.Sum(a => a.Packages) : null,
            Known(a => a.GrossKg), Known(a => a.NetKg), Known(a => a.VolumeCbm),
            Known(a => a.VolumetricKg), Known(a => a.ChargeableKg));
    }
    private static string? Text(JsonNode? n) => n is JsonValue ? n.ToString().Trim() is { Length: > 0 } s ? s : null : null;
    public static Guid? Consolidation(OperationsCase c)
    {
        var d = OperationsCargoMeasurements.Parse(c.OpeningDataJson);
        Guid? Read(string key) => Guid.TryParse(Text(d[key]), out var id) && id != Guid.Empty ? id : null;
        var a = Read("consolidationId"); var b = Read("sharedItineraryId");
        if (a.HasValue && b.HasValue && a != b) throw new ArgumentException("Ambiguous consolidation.");
        return a ?? b;
    }
    private static OperationsCargoDetail.Measurement? LegacyMeasurement(JsonObject data, string valueKey, string unitKey, string[] allowed) =>
        OperationsCargoMeasurements.Positive(data[valueKey]) is decimal amount && Text(data[unitKey]) is string unit &&
            allowed.Contains(unit, StringComparer.Ordinal) ? new(amount, unit, true) : null;

    private static Shipment Read(OperationsCase c)
    {
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(c.OpeningDataJson));
        var modality = OperationsCargoDetail.Modality(c.ModalityCode, opening);
        var units = opening["equipmentUnits"] as JsonArray;
        var planned = OperationsOriginDetails.ExpectedEquipmentCount(opening).HasValue && opening["equipment"] is JsonArray groups
            ? groups.OfType<JsonObject>().SelectMany(g => Enumerable.Repeat(g, (int)decimal.Parse(g["quantity"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture))).ToArray()
            : [];
        var equipment = OperationsCargoDetail.IsFull(modality) ? OperationsCargoDetail.EquipmentFor(c.Id, opening).Select(e =>
        {
            var u = units is not null && e.Position < units.Count ? units[e.Position] as JsonObject : null;
            var group = e.Position < planned.Length ? planned[e.Position] : null;
            return new Equipment(e.Id, e.Position, e.Number, Text(u?["sealNumber"]),
                e.Type, Text(u?["equipmentCatalogCode"]) ?? Text(group?["equipmentCatalogCode"]), e.TrailerRegistration ?? e.VehiclePlate);
        }).ToArray() : [];
        var detail = OperationsCargoDetail.Read(c.CargoDetailJson);
        var facts = OperationsCargoDetail.OperationalFacts(c.Id, c.OpeningDataJson, c.CargoDetailJson, modality);
        var blockers = new List<string>();
        if (string.IsNullOrWhiteSpace(c.DestinationCountryCode)) blockers.Add("COUNTRY_REQUIRED");
        if (detail is null || detail.Lines.Length == 0)
        {
            var packages = OperationsCargoMeasurements.Positive(facts["packageCount"]);
            long? count = packages.HasValue && decimal.Truncate(packages.Value) == packages ? (long)packages.Value : null;
            blockers.Add("DETAILED_CARGO_REQUIRED");
            return new(c.Id, c.Idtra, c.DestinationCountryCode, modality, false, null, equipment, [],
                new(count, OperationsCargoMeasurements.Positive(facts["actualWeightKg"]), null,
                    OperationsCargoMeasurements.Positive(facts["volumeCbm"]), null, null),
                OperationsCargoMeasurements.Positive(opening["estimatedWeightKg"]), Text(opening["cargoDescription"]),
                LegacyMeasurement(opening, "actualWeightValue", "actualWeightUnit", ["KG", "LB"]),
                LegacyMeasurement(opening, "volumeValue", "volumeUnit", ["CBM", "CFT"]), blockers.ToArray());
        }
        if (detail.Modality != modality) throw new ArgumentException("Cargo modality mismatch.");
        var ids = equipment.Select(e => e.Id).ToHashSet();
        var lines = OperationsCargoDetail.Validate(detail, ids);
        var confirmed = detail.ConfirmedAtUtc.HasValue && detail.ConfirmedBy.HasValue &&
            OperationsCargoDetail.CanConfirm(detail, ids);
        if (!confirmed) blockers.Add("CONFIRMED_CARGO_REQUIRED");
        if (lines.Any(l => l.GrossKg is null or <= 0 || l.VolumeCbm is null or <= 0 ||
            string.IsNullOrWhiteSpace(l.Line.CommercialDescription) || l.Line.PackageTypeId is null))
            blockers.Add("MANDATORY_CARGO_FIELDS");
        if (OperationsCargoDetail.IsFull(modality) && (equipment.Length == 0 || equipment.Any(e => string.IsNullOrWhiteSpace(e.Number) && string.IsNullOrWhiteSpace(e.VehiclePlate))))
            blockers.Add("EQUIPMENT_NUMBER_REQUIRED");
        var totals = From(OperationsCargoDetail.Sum(lines, modality, detail.AirFactor));
        if (OperationsCargoDetail.IsFull(modality))
            totals = totals with { Packages = long.TryParse(facts["packageCount"]?.ToString(), out var packages) ? packages : null,
                GrossKg = facts["actualWeightKg"]?.GetValue<decimal?>(), VolumeCbm = facts["volumeCbm"]?.GetValue<decimal?>() };
        return new(c.Id, c.Idtra, c.DestinationCountryCode, modality, confirmed,
            modality == "AIR" ? detail.AirFactor : null, equipment, lines,
            totals, null, null, null, null, blockers.ToArray());
    }

    public static Projection Build(string kind, Guid? consolidationId, string? country, IEnumerable<OperationsCase> source)
    {
        if (!Kinds.Contains(kind) || IsMaster(kind) && consolidationId is null ||
            kind == "MANIFEST_COUNTRY" && string.IsNullOrWhiteSpace(country))
            throw new ArgumentException("Invalid documentary scope.");
        var cases = source.OrderBy(c => c.Id).ToArray();
        if (cases.Select(c => c.Id).Distinct().Count() != cases.Length || cases.Select(c => c.CompanyId).Distinct().Count() > 1 ||
            !IsMaster(kind) && cases.Length != 1 || IsMaster(kind) && cases.Any(c => Consolidation(c) != consolidationId) ||
            kind == "MANIFEST_COUNTRY" && cases.Any(c => c.DestinationCountryCode != country))
            throw new ArgumentException("Invalid or duplicate child shipments.");
        var shipments = cases.Select(Read).ToArray();
        var blockers = shipments.SelectMany(s => s.Blockers.Select(b => $"{s.Idtra}:{b}")).ToList();
        if (shipments.Length == 0) blockers.Add("NO_LINKED_CARGO");
        if (kind is "MAWB" or "HAWB" && shipments.Any(s => s.Modality != "AIR") ||
            kind is "BL" or "HBL" && shipments.Any(s => s.Modality is not ("FCL" or "LCL")) ||
            kind == "CARTA_PORTE" && shipments.Any(s => s.Modality is not ("FTL" or "LTL" or "FCL")))
            blockers.Add("DOCUMENT_MODALITY_MISMATCH");
        var rows = shipments.SelectMany(s => s.Lines.Select(l => (Shipment: s, Line: l))).ToArray();
        Group[] GroupRows(Func<(Shipment Shipment, OperationsCargoDetail.CalculatedLine Line), string?> key) =>
            rows.GroupBy(key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new Group(g.Key,
                Combine(g.GroupBy(x => x.Shipment.CaseId).Select(a => From(OperationsCargoDetail.Sum(
                    a.Select(x => x.Line), a.First().Shipment.Modality, a.First().Shipment.AirFactor ?? 6000m)))), g.Count())).ToArray();
        // Chargeable weight is additive per shipment; mixed-modal aggregates remain unknown.
        // Groups containing only part of a shipment do not allocate chargeable weight.
        Group[] WithoutAllocatedAir(Group[] gs) => gs.Select(g => g with { Totals = g.Totals with { ChargeableKg = null } }).ToArray();
        return new(kind, consolidationId, country, shipments, Combine(shipments.Select(s => s.Totals)),
            shipments.GroupBy(s => s.Country).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new Group(g.Key, Combine(g.Select(s => s.Totals)), g.Sum(s => s.Lines.Length))).ToArray(),
            WithoutAllocatedAir(GroupRows(x => x.Line.Line.EquipmentId?.ToString("D"))),
            WithoutAllocatedAir(GroupRows(x => x.Line.Line.PackageTypeId?.ToString("D") ?? x.Line.Line.PackageCode)),
            WithoutAllocatedAir(GroupRows(x => JsonSerializer.Serialize(new { x.Line.Line.CabysCode, x.Line.Line.CommercialDescription }, Json))),
            blockers.Distinct().Order(StringComparer.Ordinal).ToArray());
    }
}
