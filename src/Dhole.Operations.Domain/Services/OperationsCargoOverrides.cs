using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

public sealed record OperationsCargoOverrides(decimal? PhysicalVolumeCbm = null, decimal? ChargeableVolumeCbm = null,
    decimal? PhysicalWeightKg = null, decimal? ChargeableWeightKg = null)
{
    public const string Key = "cargoMeasurementOverrides";
    public static bool Applies(string mode) => mode is "LCL" or "LTL" or "AIR";
    public bool IsValid() => new[] { PhysicalVolumeCbm, ChargeableVolumeCbm, PhysicalWeightKg, ChargeableWeightKg }
        .All(value => value is null or (> 0 and <= 1_000_000_000m));

    public static OperationsCargoOverrides Read(JsonObject opening)
    {
        try
        {
            var value = opening[Key] is JsonObject node ? node.Deserialize<OperationsCargoOverrides>() : null;
            return value is not null && value.IsValid() ? value : new();
        }
        catch (JsonException) { return new(); }
    }

    public static void RecalculateLegacyOpening(JsonObject before, JsonObject after, string modality, string? cargoDetail)
    {
        if (!Applies(modality) || OperationsCargoDetail.Read(cargoDetail) is { Lines.Length: > 0 } ||
            after[Key] is null) return;
        var old = Read(before);
        var current = Read(after);
        var physicalChanged = new[] { "volumeCbm", "actualWeightKg", "weightKg", "packageCount",
            "lengthCm", "widthCm", "heightCm", "stackable" }.Any(key => !JsonNode.DeepEquals(before[key], after[key]));
        var updated = current.RecalculateOnPhysicalChange(old, physicalChanged);
        if (updated != current) after[Key] = JsonSerializer.SerializeToNode(updated);
    }

    public OperationsCargoOverrides RecalculateOnPhysicalChange(OperationsCargoOverrides previous, bool cargoChanged)
    {
        if (!cargoChanged && PhysicalVolumeCbm == previous.PhysicalVolumeCbm &&
            PhysicalWeightKg == previous.PhysicalWeightKg) return this;
        return this with
        {
            ChargeableVolumeCbm = ChargeableVolumeCbm == previous.ChargeableVolumeCbm ? null : ChargeableVolumeCbm,
            ChargeableWeightKg = ChargeableWeightKg == previous.ChargeableWeightKg ? null : ChargeableWeightKg
        };
    }

    public OperationsCargoDetail.Totals Apply(OperationsCargoDetail.Totals totals, string mode,
        decimal airFactor, decimal? kgPerCbm = null)
    {
        if (!Applies(mode)) return totals;
        var physicalVolume = totals.Packages > 0 ? totals.VolumeCbm : PhysicalVolumeCbm ?? totals.VolumeCbm;
        var physicalWeight = totals.Packages > 0 ? totals.GrossKg : PhysicalWeightKg ?? totals.GrossKg;
        var volumetric = mode == "AIR" ? physicalVolume * 1_000_000m / airFactor : null;
        var billableWeight = ChargeableWeightKg ?? (mode != "AIR" ? physicalWeight :
            volumetric.HasValue && physicalWeight.HasValue ? Math.Max(volumetric.Value, physicalWeight.Value) : null);
        var billableVolume = ChargeableVolumeCbm ?? (mode == "AIR" ? physicalVolume :
            OperationsCargoDetail.MaxKnown(physicalVolume + Math.Max(0m, (totals.ChargeableVolumeCbm - totals.VolumeCbm) ?? 0m),
                billableWeight / (kgPerCbm is > 0 ? kgPerCbm.Value : mode == "LTL" ? 330m : 500m)));
        return totals with { VolumeCbm = physicalVolume, GrossKg = physicalWeight,
            VolumetricKg = volumetric, ChargeableKg = billableWeight, ChargeableVolumeCbm = billableVolume };
    }
}
