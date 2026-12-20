using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

public static class OperationsCargoDetail
{
    public const decimal DefaultAirFactor = 6000m;
    public record Measurement(decimal Value, string Unit, bool IsTotal = false);
    public record Dimensions(decimal Length, decimal Width, decimal Height, string Unit);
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
        decimal? VolumetricKg, decimal? ChargeableKg)
    {
        public decimal? GrossLb => GrossKg / 0.45359237m;
        public decimal? NetLb => NetKg / 0.45359237m;
        public decimal? VolumeCft => VolumeCbm / 0.028316846592m;
    }
    public record Equipment(Guid Id, int Position, string? Number);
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
        (opening["shipmentType"]?.ToString() ?? modality).ToUpperInvariant() switch
        { "AEREO" or "AÉREO" or "AIR" or "AIRCONSOL" => "AIR", var m => m };
    public static bool IsFull(string modality) => modality is "FCL" or "FTL";

    // Legacy physical equipment is an ordered set of planned slots. Its identifiers
    // do not depend on a container number, which may not be known yet.
    public static Equipment[] EquipmentFor(Guid caseId, JsonObject opening)
    {
        var units = opening["equipmentUnits"] as JsonArray;
        var count = OperationsOriginDetails.ExpectedEquipmentCount(opening) ?? units?.Count ?? 0;
        return Enumerable.Range(0,count).Select(i => new Equipment(
            new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{caseId:D}:cargo-equipment:{i}")).AsSpan(0,16)),
            i, units != null && i < units.Count ? (units[i] as JsonObject)?["containerNumber"]?.ToString() : null)).ToArray();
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

    public static CalculatedLine[] Validate(Detail detail, IReadOnlySet<Guid> equipmentIds)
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
                (full && (line.Size is not null || line.Stackable.HasValue)) ||
                (!full && line.Volume is not null) ||
                line.CommercialDescription?.Length > 4000 || line.PackageTypeId == Guid.Empty ||
                (line.CabysCode != null && (line.CabysCode.Length != 13 || !line.CabysCode.All(c => c is >= '0' and <= '9'))))
                throw new ArgumentException("Invalid cargo line.");
            var gross = Convert(line.Gross,line.Quantity,false);
            var net = Convert(line.Net,line.Quantity,false);
            if (gross.Total.HasValue && net.Total > gross.Total) throw new ArgumentException("Net weight exceeds gross weight.");
            var volume = Convert(line.Volume,line.Quantity,true);
            if (line.Size is { } s)
            {
                if (new[]{s.Length,s.Width,s.Height}.Any(x => x <= 0 || x > 1_000_000m))
                    throw new ArgumentException("Invalid cargo dimensions.");
                var factor = s.Unit switch { "M" => 1m, "CM" => .01m, "MM" => .001m, "IN" => .0254m, "FT" => .3048m,
                    _ => throw new ArgumentException("Invalid dimension unit.") };
                var cbm = s.Length * factor * (s.Width * factor) * (s.Height * factor);
                if (cbm * line.Quantity > 1_000_000_000_000m) throw new ArgumentException("Cargo volume exceeds allowed precision.");
                volume = (cbm, cbm * line.Quantity);
            }
            return new CalculatedLine(line,gross.Unit,gross.Total,net.Unit,net.Total,volume.Unit,volume.Total);
        }).ToArray();
    }

    public static Totals Sum(IEnumerable<CalculatedLine> source, string modality, decimal airFactor)
    {
        var rows = source.ToArray();
        decimal? SumKnown(Func<CalculatedLine, decimal?> select) =>
            rows.Length == 0 || rows.Any(x => select(x) is null) ? null : rows.Sum(select);
        var gross = SumKnown(x => x.GrossKg);
        var cbm = SumKnown(x => x.VolumeCbm);
        decimal? volumetric = modality == "AIR" && cbm.HasValue ? cbm.Value * 1_000_000m / airFactor : null;
        return new(rows.Sum(x => (long)x.Line.Quantity),gross,SumKnown(x => x.NetKg),cbm,
            rows.Length > 0 && rows.All(x => x.Line.Stackable.HasValue) ? rows.Where(x => x.Line.Stackable == true).Sum(x => (long)x.Line.Quantity) : null,
            rows.Length > 0 && rows.All(x => x.Line.Stackable.HasValue) ? rows.Where(x => x.Line.Stackable == false).Sum(x => (long)x.Line.Quantity) : null,
            rows.Where(x => x.Line.PackageCode is not null).GroupBy(x => x.Line.PackageCode!).ToDictionary(g => g.Key,g => g.Sum(x => (long)x.Line.Quantity)),
            volumetric,volumetric.HasValue && gross.HasValue ? Math.Max(volumetric.Value,gross.Value) : null);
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

    public static bool CanConfirm(Detail detail, IReadOnlySet<Guid> equipmentIds)
    {
        var calculated = Validate(detail,equipmentIds);
        return calculated.Length > 0 &&
            (!IsFull(detail.Modality) || equipmentIds.All(id => calculated.Any(row => row.Line.EquipmentId == id))) &&
            calculated.All(row => row.Line.PackageTypeId.HasValue &&
                !string.IsNullOrWhiteSpace(row.Line.CommercialDescription) &&
                row.GrossKg.HasValue && row.NetKg.HasValue && row.VolumeCbm.HasValue &&
                (IsFull(detail.Modality) || (row.Line.Size != null && row.Line.Stackable.HasValue)));
    }

    public static Detail? Read(string? json) => json is null ? null : JsonSerializer.Deserialize<Detail>(json);
}
