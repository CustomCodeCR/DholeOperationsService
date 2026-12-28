using System.Globalization;
using System.Text.Json;

namespace Dhole.Operations.Domain.Services;

/// <summary>Read independent physical evidence without transferring quote values to Operations.
/// Dimensions are a sorted multiset of unit sizes, not an aggregate or a line-index join.</summary>
public static class OperationsCargoCommercialEvidence
{
    public record Profile(long? Packages, decimal? GrossKg, decimal? VolumeCbm,
        string? Dimensions, string? Stackability, decimal? ChargeableKg, long? OverweightUnits, decimal? ChargeableVolumeCbm = null, decimal? ReservedExtraCbm = null);

    private static string N(decimal n) => n.ToString("0.######", CultureInfo.InvariantCulture);
    private static JsonElement Get(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v) ? v :
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(char.ToUpperInvariant(name[0]) + name[1..], out v) ? v : default;
    private static decimal? Number(JsonElement row, string name) =>
        decimal.TryParse(Get(row,name).ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
    private static bool? Boolean(JsonElement row,string name) => Get(row,name).ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    private record Size(long Count, decimal Length, decimal Width, decimal Height, bool? Stackable);
    private static string? DimensionsOf(Size[] sizes, bool stack)
    {
        if (sizes.Length == 0 || sizes.Any(s => s.Count <= 0 || s.Length <= 0 || s.Width <= 0 || s.Height <= 0 ||
            (stack && !s.Stackable.HasValue))) return null;
        return string.Join("; ", sizes.GroupBy(s => N(s.Length) + "×" + N(s.Width) + "×" + N(s.Height) + " cm" +
                (stack ? s.Stackable == true ? " estibable" : " no estibable" : ""))
            .OrderBy(g => g.Key,StringComparer.Ordinal).Select(g => g.Sum(s => s.Count) + " × " + g.Key));
    }

    public static Profile Quoted(JsonElement cargo)
    {
        var sizes = new List<Size>();
        try
        {
            var json = Get(cargo,"cargoLinesJson");
            if (json.ValueKind == JsonValueKind.String)
            {
                using var doc = JsonDocument.Parse(json.GetString()!);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var row in doc.RootElement.EnumerateArray())
                    {
                        var count = Math.Max(Number(row,"packages") ?? 0,Number(row,"pallets") ?? 0);
                        if (count <= 0 || count > int.MaxValue || decimal.Truncate(count) != count) { sizes.Clear(); break; }
                        sizes.Add(new((long)count,Number(row,"lengthCm") ?? 0,Number(row,"widthCm") ?? 0,
                            Number(row,"heightCm") ?? 0,Boolean(row,"isStackable")));
                    }
            }
        }
        catch (JsonException) { sizes.Clear(); }
        var packages = Number(cargo,"packages");
        var overweight = Number(cargo,"overweightUnits");
        return new(packages is > 0 and <= long.MaxValue ? (long)packages : null,
            Number(cargo,"weightKg") is > 0 and var weight ? weight : null,
            Number(cargo,"volumeCbm") is > 0 and var volume ? volume : null,
            DimensionsOf(sizes.ToArray(),false),DimensionsOf(sizes.ToArray(),true),
            (Number(cargo,"chargeableWeightKg") ?? Number(cargo,"airChargeableWeightKg")) is > 0 and var chargeable ? chargeable : null,
            overweight is >= 0 and <= long.MaxValue ? (long)overweight : null, Number(cargo,"chargeableVolumeCbm"));
    }

    public record DraftLine(long Quantity, decimal GrossKg, decimal LengthCm, decimal WidthCm,
        decimal HeightCm, bool IsStackable, string UnitType, decimal? AirFactor = null,
        decimal? VolumeCbm = null, DraftGoods? Goods = null);

    public static DraftLine[]? ConsolidatedDraft(OperationsCargoDetail.Detail detail, IReadOnlySet<Guid> equipmentIds)
    {
        if (detail.Modality is not ("LCL" or "LTL" or "AIR")) return null;
        var rows = OperationsCargoDetail.Validate(detail, equipmentIds);
        if (rows.Length == 0 || rows.Any(row => row.GrossKg is not > 0 || row.VolumeCbm is not > 0 ||
            row.Line.Stackable is null || string.IsNullOrWhiteSpace(row.Line.PackageCode))) return null;
        return rows.Select(row =>
        {
            var size = row.Line.Size;
            var factor = size?.Unit switch { "M" => 100m, "CM" => 1m, "MM" => .1m, "IN" => 2.54m, "FT" => 30.48m, _ => 0m };
            var kind = row.Line.PackageCode switch { "PALLET" => "Pallet", "BOX" => "Box", "PACKAGE" or "PARCEL" => "Loose", _ => "Other" };
            return new DraftLine(row.Line.Quantity, row.GrossKg!.Value, (size?.Length ?? 0) * factor,
                (size?.Width ?? 0) * factor, (size?.Height ?? 0) * factor, row.Line.Stackable!.Value, kind,
                detail.Modality == "AIR" ? detail.AirFactor : null, row.VolumeCbm, ToDraftGoods(row));
        }).ToArray();
    }

    public record DraftGoods(Guid Id, string? Description, string? CabysCode, Guid? PackageTypeId,
        string? PackageCode, string? PackageName, int Quantity, decimal? GrossKg, decimal? VolumeCbm,
        OperationsCargoDetail.Dimensions? Dimensions, bool? Stackable);
    private static DraftGoods ToDraftGoods(OperationsCargoDetail.CalculatedLine row) =>
        new(row.Line.Id, row.Line.CommercialDescription, row.Line.CabysCode, row.Line.PackageTypeId,
            row.Line.PackageCode, row.Line.PackageName, row.Line.Quantity, row.GrossKg, row.VolumeCbm,
            row.Line.Size, row.Line.Stackable);
    public record DraftEquipment(Guid Id, string? Type, string? Number, string? Seal, bool? Imo, bool? Overweight,
        decimal? GrossKg, decimal? VolumeCbm, DraftGoods[] Goods, Guid? EquipmentTypeId = null, string? Size = null,
        string WeightUnit = "KG", Guid? OperationsCaseId = null);
    public record EquipmentWeightGroup(Guid EquipmentTypeId, decimal[] UnitWeightsKg, DraftEquipment[]? Units = null);

    public static DraftEquipment[] FullEquipmentUnits(OperationsCargoDetail.Detail? detail,
        OperationsCargoDetail.Equipment[] equipment, Guid caseId)
    {
        var lines = detail is null ? [] : OperationsCargoDetail.Validate(detail, equipment.Select(unit => unit.Id).ToHashSet());
        var byEquipment = lines.ToLookup(row => row.Line.EquipmentId);
        return equipment.Select(unit =>
        {
            var goods = byEquipment[unit.Id].ToArray();
            var totals = detail is null ? null : OperationsCargoDetail.Sum(goods, detail.Modality, detail.AirFactor);
            decimal? LegacyKg()
            {
                if (!decimal.TryParse(unit.Historical?["weightValue"]?.ToString(), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var weight) || weight <= 0m) return null;
                return unit.Historical?["weightUnit"]?.ToString().ToUpperInvariant() switch
                {
                    "KG" => weight,
                    "LB" => weight * .45359237m,
                    _ => null
                };
            }
            return new DraftEquipment(unit.Id, unit.Type, unit.Number, unit.Seal, unit.Imo, unit.Overweight,
                totals?.GrossKg ?? LegacyKg(), totals?.VolumeCbm,
                goods.All(row => row.GrossKg is > 0) ? goods.Select(ToDraftGoods).ToArray() : [],
                unit.CatalogId, unit.Size, OperationsCaseId: caseId);
        }).ToArray();
    }

    public static EquipmentWeightGroup[] GroupEquipmentWeights(IEnumerable<DraftEquipment> units) =>
        units.Where(unit => unit.EquipmentTypeId.HasValue).GroupBy(unit => unit.EquipmentTypeId!.Value)
            .Select(group => new EquipmentWeightGroup(group.Key, group.Select(unit => unit.GrossKg ?? 0m).ToArray(),
                group.ToArray())).ToArray();

    public static Profile Actual(OperationsCargoDetail.Detail detail, IReadOnlySet<Guid> equipmentIds, decimal? overweightThreshold, OperationsCargoOverrides? measurements = null, decimal? kgPerCbm = null)
    {
        var rows = OperationsCargoDetail.Validate(detail,equipmentIds);
        var raw = OperationsCargoDetail.Sum(rows, detail.Modality, detail.AirFactor);
        var totals = (measurements ?? new()).Apply(raw, detail.Modality, detail.AirFactor, kgPerCbm);
        var sizes = rows.Select(row =>
        {
            var s = row.Line.Size;
            var factor = s?.Unit switch { "M" => 100m, "CM" => 1m, "MM" => .1m, "IN" => 2.54m, "FT" => 30.48m, _ => 0m };
            return new Size(row.Line.Quantity,(s?.Length ?? 0)*factor,(s?.Width ?? 0)*factor,(s?.Height ?? 0)*factor,row.Line.Stackable);
        }).ToArray();
        long? overweight = null;
        if (OperationsCargoDetail.IsFull(detail.Modality) && overweightThreshold is > 0 && equipmentIds.Count > 0)
        {
            var weights = equipmentIds.Select(id => OperationsCargoDetail.Sum(rows.Where(r => r.Line.EquipmentId == id),detail.Modality,detail.AirFactor).GrossKg).ToArray();
            if (weights.All(w => w.HasValue)) overweight = weights.LongCount(w => w > overweightThreshold);
        }
        return new(rows.Length > 0 ? totals.Packages : null,totals.GrossKg,totals.VolumeCbm,
            DimensionsOf(sizes,false),DimensionsOf(sizes,true),totals.ChargeableKg,overweight,totals.ChargeableVolumeCbm, Math.Max(0m, (raw.ChargeableVolumeCbm - raw.VolumeCbm) ?? 0m));
    }
}
