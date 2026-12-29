using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

public static class OperationsCargoDetail
{
    public const decimal DefaultAirFactor = 6000m;
    public record Measurement(decimal Value, string Unit, bool IsTotal = false);
    public record Dimensions(decimal? Length, decimal? Width, decimal? Height, string? Unit);
    public record Line(Guid Id, Guid? EquipmentId, string? CabysCode, string? CabysDescription,
        string? CommercialDescription, Guid? PackageTypeId, string? PackageCode, string? PackageName,
        int Quantity, Measurement? Gross, Measurement? Net, Measurement? Volume, Dimensions? Size, bool? Stackable);
    public record CalculatedLine(Line Line, decimal? GrossUnitKg, decimal? GrossKg, decimal? NetUnitKg, decimal? NetKg,
        decimal? VolumeUnitCbm, decimal? VolumeCbm)
    {
        public decimal? GrossLb => GrossKg / 0.45359237m;
        public decimal? NetLb => NetKg / 0.45359237m;
        public decimal? GrossUnitLb => GrossUnitKg / 0.45359237m;
        public decimal? NetUnitLb => NetUnitKg / 0.45359237m;
        public decimal? VolumeCft => VolumeCbm / 0.028316846592m;
        public decimal? VolumeUnitCft => VolumeUnitCbm / 0.028316846592m;
    }
    public record Totals(long Packages, decimal? GrossKg, decimal? NetKg, decimal? VolumeCbm,
        long? Stackable, long? NonStackable, IReadOnlyDictionary<string,long> PackagesByType,
        decimal? VolumetricKg, decimal? ChargeableKg, decimal? ChargeableVolumeCbm = null)
    {
        public decimal? GrossLb => GrossKg / 0.45359237m;
        public decimal? NetLb => NetKg / 0.45359237m;
        public decimal? VolumeCft => VolumeCbm / 0.028316846592m;
    }
    public record Equipment(Guid Id, int Position, string? Number, Guid? CatalogId = null, string? Type = null,
        string? Seal = null, string? LoadedDate = null, string? VehiclePlate = null, bool? Imo = null, bool? Overweight = null, JsonObject? Historical = null, string? Size = null, bool CargoReconciled = false, string? TrailerRegistration = null);
    public record EquipmentEdit(Guid Id, Guid? CatalogId, string? Number, string? Seal, string? LoadedDate,
        string? VehiclePlate, bool? Imo, bool? Overweight, Dictionary<string, string>? Measurements = null, string? TrailerRegistration = null);
    public record Detail(string Modality, decimal AirFactor, Line[] Lines, DateTimeOffset? ConfirmedAtUtc = null, Guid? ConfirmedBy = null);

    // Before an IDTRA exists, equipment IDs belong only to a draft. Map those IDs to
    // the newly allocated case slots inside the creation transaction.
    public record InitialInput(Guid[] EquipmentIds, Line[] Lines);
    public record InitialDetail(Guid[] EquipmentIds, Detail Detail);
    public static Detail BindInitial(InitialDetail initial, Guid caseId, string modality, JsonObject opening)
    {
        var mode = Modality(modality,opening);
        var equipment = IsFull(mode) ? EquipmentFor(caseId,opening) : [];
        if (initial.Detail.Modality != mode || initial.Detail.ConfirmedAtUtc.HasValue || initial.Detail.ConfirmedBy.HasValue ||
            initial.EquipmentIds is null || initial.EquipmentIds.Length != equipment.Length ||
            initial.EquipmentIds.Any(x=>x==Guid.Empty) || initial.EquipmentIds.Distinct().Count()!=equipment.Length)
            throw new ArgumentException("Invalid initial cargo equipment mapping.");
        Validate(initial.Detail,initial.EquipmentIds.ToHashSet());
        var mapping=initial.EquipmentIds.Select((id,index)=>(DraftId:id,CaseEquipmentId:equipment[index].Id)).ToDictionary(x=>x.DraftId,x=>x.CaseEquipmentId);
        var bound=initial.Detail with { Lines=initial.Detail.Lines.Select(line=>line.EquipmentId is Guid id
            ? line with { EquipmentId=mapping[id] } : line).ToArray() };
        Validate(bound,equipment.Select(e=>e.Id).ToHashSet());
        return bound;
    }

    public static string Modality(string modality, JsonObject opening) =>
        (opening["shipmentType"]?.ToString() ?? modality).Trim().ToUpperInvariant() switch
        { "AEREO" or "AÉREO" or "AIR" or "AIRCONSOL" => "AIR",
          "LCL" when OperationsOriginTransport.Normalize(opening["transportType"]?.ToString(), "LCL") == "AIR" => "AIR",
          var m => m };
    public static bool IsConsolidated(string modality, JsonObject opening) =>
        (opening["shipmentType"]?.ToString() ?? modality).Trim().ToUpperInvariant() is "LCL" or "LTL" or "AIRCONSOL";

    public static bool IsFull(string modality) => modality is "FCL" or "FTL";

    // LCL and AIR use the same loose cargo line contract. Preserve every identifier,
    // measurement and any confirmation; air chargeable weight is a derived calculation.
    public static Detail? ReclassifyLooseAir(Detail? detail)
    {
        if (detail is null) return null;
        if (detail.Modality is not ("LCL" or "AIR") || detail.Lines.Any(line => line.EquipmentId.HasValue))
            throw new ArgumentException("Cargo is not compatible with air reclassification.");
        var result = detail with { Modality = "AIR" };
        Validate(result, new HashSet<Guid>());
        if (result.ConfirmedAtUtc.HasValue && !CanConfirm(result, new HashSet<Guid>()))
            throw new ArgumentException("Confirmed cargo requires review.");
        return result;
    }

    // Legacy physical equipment is an ordered set of planned slots. Its identifiers
    // do not depend on a container number, which may not be known yet.
    public static Equipment[] EquipmentFor(Guid caseId, JsonObject opening)
    {
        var units = opening["equipmentUnits"] as JsonArray;
        var count = Math.Max(OperationsOriginDetails.ExpectedEquipmentCount(opening) ?? 0, units?.Count ?? 0);
        var planned = (opening["equipment"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .SelectMany(group => int.TryParse(group["quantity"]?.ToString(), out var quantity) && quantity is > 0 and <= 100
                ? Enumerable.Repeat(group, quantity) : Enumerable.Empty<JsonObject>()).ToArray();
        return Enumerable.Range(0,count).Select(i =>
        {
            var unit = units != null && i < units.Count ? units[i] as JsonObject : null;
            var group = i < planned.Length ? planned[i] : null;
            Guid? catalogId = Guid.TryParse(unit?["equipmentCatalogId"]?.ToString() ?? group?["equipmentCatalogId"]?.ToString(), out var catalog) ? catalog : null;
            var id = Guid.TryParse(unit?["equipmentId"]?.ToString(), out var persistentId) && persistentId != Guid.Empty
                ? persistentId : LegacyEquipmentId(caseId,i);
            bool? Flag(string name) => bool.TryParse(unit?[name]?.ToString(), out var flag) ? flag : null;
            return new Equipment(id,i,unit?["containerNumber"]?.ToString(),catalogId,
                unit?["equipmentType"]?.ToString() ?? group?["equipmentType"]?.ToString(),unit?["sealNumber"]?.ToString(),
                unit?["equipmentLoadedDate"]?.ToString() ??
                    (count == 1 && unit?.ContainsKey("equipmentLoadedDate") != true ? opening["actualLoadingDate"]?.ToString() : null),
                unit?["vehiclePlate"]?.ToString(),Flag("dangerousGoods"),Flag("overweight"),
                unit?["cargoHistorical"] as JsonObject ?? (unit is null ? null : new JsonObject(unit
                    .Where(x => EquipmentCargoFields.Contains(x.Key)).Select(x => KeyValuePair.Create(x.Key, x.Value?.DeepClone())))),
                unit?["equipmentSize"]?.ToString() ?? group?["equipmentSize"]?.ToString(), unit?["cargoHistorical"] is JsonObject,
                unit?["trailerRegistration"]?.ToString() ?? (count == 1 && unit?.ContainsKey("trailerRegistration") != true &&
                    !string.Equals(opening["trailerPlate"]?.ToString(), unit?["containerNumber"]?.ToString(), StringComparison.OrdinalIgnoreCase)
                    ? opening["trailerPlate"]?.ToString() : null));
        }).ToArray();
    }

    private static Guid LegacyEquipmentId(Guid caseId, int position) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{caseId:D}:cargo-equipment:{position}")).AsSpan(0,16));

    // Existing ordered legacy slots receive their original IDs on first explicit equipment edit.
    // Once saved, IDs travel with physical units rather than their array position.
    public static bool HasStableEquipment(JsonObject opening) =>
        opening["equipmentUnits"] is JsonArray rows && rows.Count > 0 &&
        rows.All(r => Guid.TryParse(r?["equipmentId"]?.ToString(), out var id) && id != Guid.Empty);

    public static void SetEquipmentConditions(JsonObject opening, EquipmentEdit[] units)
    {
        void Aggregate(string field, IEnumerable<bool?> values)
        {
            var flags = values.ToArray();
            if (flags.All(f => f is null)) return; // retain an undistributed historical value
            if (!opening.ContainsKey(field + "Historical") && opening[field] is not null)
                opening[field + "Historical"] = opening[field]?.DeepClone();
            opening[field] = flags.Any(f => f == true) ? JsonValue.Create(true) :
                flags.All(f => f == false) ? JsonValue.Create(false) : null;
        }
        Aggregate("isImo",units.Select(u=>u.Imo));
        Aggregate("overweight",units.Select(u=>u.Overweight));
    }

    internal static readonly string[] EquipmentCargoFields =
        ["weightValue", "weightUnit", "volumeValue", "volumeUnit", "packageCount", "packageType", "cargoDescription"];

    public static bool ArchiveEquipmentCargo(Guid caseId, JsonObject opening, IEnumerable<Line> lines)
    {
        if (opening["equipmentUnits"] is not JsonArray units) return false;
        var ids = lines.Select(l => l.EquipmentId).ToHashSet();
        var changed = false;
        foreach (var equipment in EquipmentFor(caseId, opening))
        {
            if (!ids.Contains(equipment.Id) || equipment.Position >= units.Count ||
                units[equipment.Position] is not JsonObject unit || unit["cargoHistorical"] is JsonObject)
                continue;
            unit["cargoHistorical"] = equipment.Historical?.DeepClone() ?? new JsonObject();
            foreach (var field in EquipmentCargoFields) unit.Remove(field);
            changed = true;
        }
        return changed;
    }

    public record PhysicalTotals(long? Packages, decimal? GrossKg, decimal? VolumeCbm)
    {
        public decimal? GrossLb => GrossKg / 0.45359237m;
        public decimal? VolumeCft => VolumeCbm / 0.028316846592m;
    }

    public static PhysicalTotals EquipmentAmounts(Equipment equipment, CalculatedLine[] rows, string modality, decimal airFactor)
    {
        if (rows.Length > 0)
        {
            var totals = Sum(rows, modality, airFactor);
            return new(totals.Packages, totals.GrossKg, totals.VolumeCbm);
        }
        if (equipment.CargoReconciled) return new(0, null, null);
        var history = equipment.Historical;
        decimal? Legacy(string key, string unitKey, bool volume)
        {
            if (!decimal.TryParse(history?[key]?.ToString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) || value is < 0 or > 1_000_000_000_000m ||
                history?[unitKey]?.ToString() is not { } unit) return null;
            try { return value * Factor(unit, volume); }
            catch (ArgumentException) { return null; }
        }
        return new(long.TryParse(history?["packageCount"]?.ToString(), out var count) && count is >= 0 and <= 100_000_000 ? count : null,
            Legacy("weightValue", "weightUnit", false), Legacy("volumeValue", "volumeUnit", true));
    }

    public static PhysicalTotals CombineEquipment(IEnumerable<PhysicalTotals> amounts)
    {
        var groups = amounts.ToArray();
        return new(groups.Length > 0 && groups.All(x => x.Packages.HasValue) ? groups.Sum(x => x.Packages) : null,
            groups.Length > 0 && groups.All(x => x.GrossKg.HasValue) ? groups.Sum(x => x.GrossKg) : null,
            groups.Length > 0 && groups.All(x => x.VolumeCbm.HasValue) ? groups.Sum(x => x.VolumeCbm) : null);
    }

    public static JsonObject OperationalFacts(Guid caseId, string openingJson, string? cargoJson, string? caseModality = null)
    {
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(openingJson));
        var detail = Read(cargoJson);
        var modality = detail?.Modality ?? Modality(caseModality ?? "", opening);
        if (string.IsNullOrWhiteSpace(opening["shipmentType"]?.ToString()))
            opening["shipmentType"] = modality;
        var full = IsFull(modality);
        var equipment = EquipmentFor(caseId, opening);
        if (modality == "FTL" && (equipment.Any(e => !string.IsNullOrWhiteSpace(e.LoadedDate)) ||
            (opening["equipmentUnits"] as JsonArray)?.Any(u => u is JsonObject unit && unit.ContainsKey("equipmentLoadedDate")) == true))
            opening["actualLoadingDate"] = equipment.All(e => !string.IsNullOrWhiteSpace(e.LoadedDate))
                ? equipment.Select(e => e.LoadedDate).Max(StringComparer.Ordinal) : null;
        if (!full && detail is not { Lines.Length: > 0, ConfirmedAtUtc: not null }) return opening;
        var factor = detail?.AirFactor ?? DefaultAirFactor;
        CalculatedLine[] rows;
        try { rows = detail is null ? [] : Validate(detail, equipment.Select(e => e.Id).ToHashSet(), IsConsolidated(modality, opening)); }
        catch (ArgumentException) { return opening; }
        string Description(IEnumerable<CalculatedLine> group) =>
            string.Join("; ", group.Select(r => r.Line.CommercialDescription).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct());
        PhysicalTotals physical;
        if (full)
        {
            var amounts = new List<PhysicalTotals>();
            var descriptions = new List<string?>();
            var units = opening["equipmentUnits"] as JsonArray;
            var grouped = rows.ToLookup(r => r.Line.EquipmentId);
            foreach (var e in equipment)
            {
                var group = grouped[e.Id].ToArray();
                var total = EquipmentAmounts(e, group, modality, factor);
                amounts.Add(total);
                var description = group.Length > 0 ? Description(group) :
                    e.CargoReconciled ? null : e.Historical?["cargoDescription"]?.ToString();
                descriptions.Add(description);
                if (units is null || e.Position >= units.Count || units[e.Position] is not JsonObject unit ||
                    group.Length == 0 && !e.CargoReconciled) continue;
                unit["weightValue"] = total.GrossKg; unit["weightUnit"] = total.GrossKg.HasValue ? "KG" : null;
                unit["volumeValue"] = total.VolumeCbm; unit["volumeUnit"] = total.VolumeCbm.HasValue ? "CBM" : null;
                unit["packageCount"] = total.Packages; unit["cargoDescription"] = description;
                unit["packageType"] = group.Length > 0 && group.Select(r => r.Line.PackageName).Distinct().Count() == 1
                    ? group[0].Line.PackageName : null;
            }
            if (detail is null && !amounts.Any(x => x.Packages.HasValue || x.GrossKg.HasValue || x.VolumeCbm.HasValue))
                return opening;
            physical = CombineEquipment(amounts);
            opening["cargoDescription"] = string.Join("; ", descriptions.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct());
        }
        else
        {
            var totals = OperationsCargoOverrides.Read(opening).Apply(Sum(rows, modality, factor), modality, factor);
            physical = new(totals.Packages, totals.GrossKg, totals.VolumeCbm);
            opening["cargoDescription"] = Description(rows);
        }
        opening["packageCount"] = physical.Packages;
        opening["actualWeightKg"] = physical.GrossKg;
        opening["actualWeightValue"] = physical.GrossKg; opening["actualWeightUnit"] = physical.GrossKg.HasValue ? "KG" : null;
        opening["volumeCbm"] = physical.VolumeCbm; opening["volumeValue"] = physical.VolumeCbm;
        opening["volumeUnit"] = physical.VolumeCbm.HasValue ? "CBM" : null;
        return opening;
    }

    private static decimal Factor(string unit, bool volume) => (volume,unit) switch
    {
        (false,"KG") => 1m, (false,"LB") => 0.45359237m,
        (true,"CBM") => 1m, (true,"CFT") => 0.028316846592m,
        _ => throw new ArgumentException("Invalid cargo measurement unit.")
    };
    private static (decimal? Unit, decimal? Total) Convert(Measurement? m, int quantity, bool volume)
    {
        if (m is null) return (null,null);
        if (m.Value < 0 || m.Value > 1_000_000_000_000m) throw new ArgumentException("Invalid cargo measurement.");
        var normalized = m.Value * Factor(m.Unit,volume);
        return m.IsTotal ? (normalized / quantity,normalized) : (normalized,normalized * quantity);
    }

    public static CalculatedLine[] Validate(Detail detail, IReadOnlySet<Guid> equipmentIds, bool consolidated = false)
    {
        if (detail.Modality is not ("FCL" or "FTL" or "LCL" or "LTL" or "AIR") ||
            detail.AirFactor <= 0 || detail.AirFactor > 1_000_000m || detail.Lines is null ||
            detail.Lines.Length > 2000 || detail.Lines.Any(l => l is null || l.Id == Guid.Empty) ||
            detail.Lines.Select(l => l.Id).Distinct().Count() != detail.Lines.Length)
            throw new ArgumentException("Invalid cargo detail.");
        return detail.Lines.Select(line =>
        {
            var full = IsFull(detail.Modality);
            if (line.Quantity <= 0 || line.Quantity > 1_000_000 ||
                (full ? line.EquipmentId is not Guid id || !equipmentIds.Contains(id) : line.EquipmentId.HasValue) ||
                (full && line.Stackable.HasValue) ||
                line.CommercialDescription?.Length > 4000 || line.PackageTypeId == Guid.Empty ||
                (line.CabysCode != null && (line.CabysCode.Length != 13 || !line.CabysCode.All(c => c is >= '0' and <= '9'))))
                throw new ArgumentException("Invalid cargo line.");
            var gross = Convert(line.Gross,line.Quantity,false);
            var net = Convert(line.Net,line.Quantity,false);
            if (gross.Total.HasValue && net.Total > gross.Total) throw new ArgumentException("Net weight exceeds gross weight.");
            var volume = Convert(line.Volume,line.Quantity,true);
            if (line.Size is { } s)
            {
                if (new[]{s.Length,s.Width,s.Height}.Any(x => x is <= 0 or > 1_000_000m))
                    throw new ArgumentException("Invalid cargo dimensions.");
                decimal? factor = s.Unit switch { null or "" => null, "M" => 1m, "CM" => .01m, "MM" => .001m, "IN" => .0254m, "FT" => .3048m,
                    _ => throw new ArgumentException("Invalid dimension unit.") };
                // An explicit line volume takes precedence over its dimensions.
                if (line.Volume is null && s.Length is decimal length && s.Width is decimal width && s.Height is decimal height && factor is decimal f)
                {
                    var cbm = length * f * (width * f) * (height * f);
                    if (cbm * line.Quantity > 1_000_000_000_000m) throw new ArgumentException("Cargo volume exceeds allowed precision.");
                    volume = (cbm, cbm * line.Quantity);
                }
            }
            return new CalculatedLine(line,gross.Unit,gross.Total,net.Unit,net.Total,volume.Unit,volume.Total);
        }).ToArray();
    }

    internal static decimal? MaxKnown(decimal? a, decimal? b) =>
        a.HasValue && b.HasValue ? Math.Max(a.Value, b.Value) : a ?? b;

    public static Totals Sum(IEnumerable<CalculatedLine> source, string modality, decimal airFactor)
    {
        var rows = source.ToArray();
        decimal? SumKnown(Func<CalculatedLine, decimal?> select) =>
            rows.Length == 0 || rows.Any(x => select(x) is null) ? null : rows.Sum(select);
        var gross = SumKnown(x => x.GrossKg);
        var cbm = SumKnown(x => x.VolumeCbm);
        decimal? volumetric = modality == "AIR" && cbm.HasValue ? cbm.Value * 1_000_000m / airFactor : null;
        var reserved = modality is "LCL" or "LTL" ? SumKnown(row =>
        {
            if (row.Line.Size is not { Height: decimal height, Unit: string unit }) return row.VolumeCbm;
            var cm = height * (unit switch { "M" => 100m, "CM" => 1m, "MM" => .1m, "IN" => 2.54m, "FT" => 30.48m, _ => 0m });
            return cm > 0 && (row.Line.Stackable == false || cm >= 177.8m)
                ? row.VolumeCbm * Math.Max(cm, 266m) / cm : row.VolumeCbm;
        }) : null;
        return new(rows.Sum(x => (long)x.Line.Quantity),gross,SumKnown(x => x.NetKg),cbm,
            rows.Length > 0 && rows.All(x => x.Line.Stackable.HasValue) ? rows.Where(x => x.Line.Stackable == true).Sum(x => (long)x.Line.Quantity) : null,
            rows.Length > 0 && rows.All(x => x.Line.Stackable.HasValue) ? rows.Where(x => x.Line.Stackable == false).Sum(x => (long)x.Line.Quantity) : null,
            rows.Where(x => x.Line.PackageCode is not null).GroupBy(x => x.Line.PackageCode!).ToDictionary(g => g.Key,g => g.Sum(x => (long)x.Line.Quantity)),
            volumetric,volumetric.HasValue && gross.HasValue ? Math.Max(volumetric.Value,gross.Value) : null, reserved);
    }

    public static bool PreservesEquipment(Detail? detail, JsonObject before, JsonObject after)
    {
        if (detail is null || detail.Lines.Length == 0 || !IsFull(detail.Modality)) return true;
        if (!JsonNode.DeepEquals(before["equipment"],after["equipment"])) return false;
        var oldUnits=before["equipmentUnits"] as JsonArray;
        var newUnits=after["equipmentUnits"] as JsonArray;
        if (oldUnits is null) return true;
        if (newUnits is null || newUnits.Count != oldUnits.Count) return false;
        // A known physical number may be corrected, but cannot move to a
        // different planned slot without explicitly moving its cargo lines.
        for (int i=0;i<oldUnits.Count;i++)
        {
            var number=(oldUnits[i] as JsonObject)?["containerNumber"]?.ToString();
            if (string.IsNullOrWhiteSpace(number)) continue;
            for (int j=0;j<newUnits.Count;j++)
                if (i!=j && string.Equals(number,(newUnits[j] as JsonObject)?["containerNumber"]?.ToString(),StringComparison.OrdinalIgnoreCase))
                    return false;
        }
        return true;
    }

    // Confirmation concerns operational facts, never the presence of dimensional measurements.
    public static string[] ConfirmationIssues(Detail detail, IReadOnlySet<Guid> equipmentIds, bool consolidated = false)
    {
        var calculated = Validate(detail,equipmentIds,consolidated);
        var issues = new List<string>();
        if (calculated.Length == 0) issues.Add("CARGO_LINES_REQUIRED");
        if (IsFull(detail.Modality) && equipmentIds.Any(id => !calculated.Any(row => row.Line.EquipmentId == id)))
            issues.Add("CARGO_EQUIPMENT_LINES_REQUIRED");
        foreach (var row in calculated)
        {
            if (!row.Line.PackageTypeId.HasValue) issues.Add("CARGO_PACKAGE_TYPE_REQUIRED");
            if (string.IsNullOrWhiteSpace(row.Line.CommercialDescription)) issues.Add("CARGO_DESCRIPTION_REQUIRED");
            if (!row.GrossKg.HasValue) issues.Add("CARGO_GROSS_REQUIRED");
            if (!row.VolumeCbm.HasValue) issues.Add("CARGO_VOLUME_REQUIRED");
            if (!IsFull(detail.Modality) && !row.Line.Stackable.HasValue) issues.Add("CARGO_STACKABILITY_REQUIRED");
        }
        return issues.Distinct().ToArray();
    }

    public static bool CanConfirm(Detail detail, IReadOnlySet<Guid> equipmentIds) =>
        ConfirmationIssues(detail,equipmentIds).Length == 0;

    public static Detail? Read(string? json) => json is null ? null : JsonSerializer.Deserialize<Detail>(json);
}
