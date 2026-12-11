using System.Security.Cryptography;

namespace Dhole.Operations.Application.TerrestrialDocuments;

public enum RoadDocumentIssuer { Own, Panama }
public enum RoadFreightPayment { Collect, Prepaid }
public enum RoadManifestLevel { Master, Country, Cargo }

public sealed record RoadCargoLine(int Packages, string Description, decimal GrossWeightKg);
public sealed record RoadSupportingDocuments(bool CommercialInvoiceVerified, bool PackingListVerified, bool LoadingOrderVerified)
{
    public bool Complete => CommercialInvoiceVerified && PackingListVerified && LoadingOrderVerified;
}
public sealed record RoadCargo(
    Guid CaseId, string Gcf, string DestinationCountry, RoadDocumentIssuer Issuer,
    string? ExternalOrManualCp, RoadFreightPayment? Payment, string Currency,
    decimal? InternationalFreight, decimal? Insurance,
    RoadSupportingDocuments Documents, IReadOnlyList<RoadCargoLine> Lines)
{
    public string CpNumber => Issuer == RoadDocumentIssuer.Own && string.IsNullOrWhiteSpace(ExternalOrManualCp)
        ? Gcf : ExternalOrManualCp?.Trim() ?? string.Empty;
    public int TotalPackages => Lines.Sum(x => x.Packages);
    public decimal TotalGrossWeightKg => Lines.Sum(x => x.GrossWeightKg);
    public decimal TotalFreightAndInsurance => (InternationalFreight ?? 0) + (Insurance ?? 0);
}

public sealed record RoadManifest(string Number, RoadManifestLevel Level, string? Country, IReadOnlyList<RoadCargo> Cargos)
{
    public int TotalPackages => Cargos.Sum(x => x.TotalPackages);
    public decimal TotalGrossWeightKg => Cargos.Sum(x => x.TotalGrossWeightKg);
}

public static class RoadDocumentRules
{
    // References must come from the authoritative GCF registry; never allocate here.
    public static IReadOnlyList<string> Validate(RoadCargo cargo)
    {
        var errors = new List<string>();
        if (cargo.CaseId == Guid.Empty || string.IsNullOrWhiteSpace(cargo.Gcf)) errors.Add("GCF_REQUIRED");
        if (!IsCountry(cargo.DestinationCountry)) errors.Add("DESTINATION_COUNTRY_REQUIRED");
        if (!Enum.IsDefined(cargo.Issuer) || string.IsNullOrWhiteSpace(cargo.CpNumber)) errors.Add("CP_NUMBER_REQUIRED");
        if (cargo.Payment is null || !Enum.IsDefined(cargo.Payment.Value)) errors.Add("FREIGHT_PAYMENT_REQUIRED");
        if (cargo.Currency is null || cargo.Currency.Length != 3 || !cargo.Currency.All(c => c is >= 'A' and <= 'Z')) errors.Add("CURRENCY_REQUIRED");
        if (cargo.InternationalFreight is null or < 0 || cargo.Insurance is < 0) errors.Add("INVALID_FREIGHT_OR_INSURANCE");
        if (!cargo.Documents.Complete) errors.Add("SUPPORTING_DOCUMENTS_REQUIRED");
        if (cargo.Lines.Count == 0 || cargo.Lines.Any(l => l.Packages <= 0 || string.IsNullOrWhiteSpace(l.Description) || l.GrossWeightKg <= 0 || decimal.Round(l.GrossWeightKg, 3) != l.GrossWeightKg))
            errors.Add("INVALID_CARGO_LINES");
        return errors;
    }

    // Preview validation is deliberately separate from issuance readiness.
    // A missing reference, payment, amount or approval is not a fabricated value.
    // The renderer must visibly identify the result as a non-official draft.
    public static IReadOnlyList<string> ValidatePreview(RoadCargo cargo)
    {
        var errors = new List<string>();
        if (cargo.CaseId == Guid.Empty) errors.Add("CASE_REQUIRED");
        if (!Enum.IsDefined(cargo.Issuer)) errors.Add("INVALID_ISSUER");
        if (cargo.Payment.HasValue && !Enum.IsDefined(cargo.Payment.Value)) errors.Add("INVALID_FREIGHT_PAYMENT");
        if (cargo.Currency is null || cargo.Currency.Length != 3 || !cargo.Currency.All(c => c is >= 'A' and <= 'Z'))
            errors.Add("CURRENCY_REQUIRED");
        if (cargo.InternationalFreight is < 0 or > 1000000000m || cargo.Insurance is < 0 or > 1000000000m ||
            (cargo.InternationalFreight.HasValue && decimal.Round(cargo.InternationalFreight.Value, 2) != cargo.InternationalFreight.Value) ||
            (cargo.Insurance.HasValue && decimal.Round(cargo.Insurance.Value, 2) != cargo.Insurance.Value))
            errors.Add("INVALID_FREIGHT_OR_INSURANCE");
        if (cargo.Lines is null || cargo.Lines.Count > 200 || cargo.Lines.Any(l => l is null ||
            l.Packages is <= 0 or > 10000000 || string.IsNullOrWhiteSpace(l.Description) || l.Description.Length > 1000 ||
            l.GrossWeightKg is <= 0 or > 1000000000m || decimal.Round(l.GrossWeightKg, 3) != l.GrossWeightKg) ||
            cargo.Lines.Sum(l => (long)l.Packages) > int.MaxValue)
            errors.Add("INVALID_CARGO_LINES");
        return errors;
    }

    public static string PreviewReference(string? reference) =>
        string.IsNullOrWhiteSpace(reference) ? "BORRADOR" : $"BORRADOR - {reference.Trim()}";

    private static bool IsCountry(string? country) =>
        country is { Length: 2 } && country.All(c => c is >= 'A' and <= 'Z');

    // Caller must supply only authorized, currently linked cargos of the chosen itinerary.
    // Country references are read from the registry, not reconstructed or incremented.
    public static IReadOnlyList<RoadManifest> BuildManifests(string masterGcf,
        IReadOnlyDictionary<string, string> countryGcfs, IReadOnlyList<RoadCargo> cargos) =>
        BuildManifestHierarchy(masterGcf, countryGcfs, cargos, false);

    public static IReadOnlyList<RoadManifest> BuildPreviewManifests(string masterGcf,
        IReadOnlyDictionary<string, string> countryGcfs, IReadOnlyList<RoadCargo> cargos) =>
        BuildManifestHierarchy(masterGcf, countryGcfs, cargos, true);

    private static IReadOnlyList<RoadManifest> BuildManifestHierarchy(string masterGcf,
        IReadOnlyDictionary<string, string> countryGcfs, IReadOnlyList<RoadCargo> cargos, bool preview)
    {
        if (string.IsNullOrWhiteSpace(masterGcf) || cargos.Count == 0) throw new ArgumentException("MANIFEST_SCOPE_REQUIRED");
        if (cargos.Select(c => c.CaseId).Distinct().Count() != cargos.Count ||
            cargos.Select(c => c.Gcf).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cargos.Count)
            throw new ArgumentException("DUPLICATE_CARGO");
        if (cargos.Any(c => string.IsNullOrWhiteSpace(c.Gcf) || !IsCountry(c.DestinationCountry) || (preview ? ValidatePreview(c) : Validate(c)).Count != 0)) throw new ArgumentException("CARGO_NOT_READY");
        if (cargos.Sum(c => (long)c.TotalPackages) > int.MaxValue) throw new ArgumentException("MANIFEST_TOTAL_TOO_LARGE");
        if (cargos.Where(c => !string.IsNullOrWhiteSpace(c.CpNumber)).GroupBy(c => (c.Issuer, Number: c.CpNumber.ToUpperInvariant())).Any(g => g.Count() > 1))
            throw new ArgumentException("DUPLICATE_CP_NUMBER");
        var result = new List<RoadManifest> { new(masterGcf, RoadManifestLevel.Master, null, cargos.ToArray()) };
        foreach (var group in cargos.GroupBy(c => c.DestinationCountry).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            if (!countryGcfs.TryGetValue(group.Key, out var countryGcf) || string.IsNullOrWhiteSpace(countryGcf))
                throw new ArgumentException("COUNTRY_GCF_REQUIRED");
            var rows = group.ToArray();
            result.Add(new(countryGcf, RoadManifestLevel.Country, group.Key, rows));
            result.AddRange(rows.Select(c => new RoadManifest(c.Gcf, RoadManifestLevel.Cargo, group.Key, new[] { c })));
        }
        if (result.Select(m => m.Number).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new ArgumentException("DUPLICATE_MANIFEST_REFERENCE");
        return result;
    }
}

public static class RoadDocumentTemplateIdentity
{
    // Fingerprints of the two user-supplied original DOCX files.
    // Templates must be supplied by protected storage; never embed sample customer or driver data in code.
    public const string CartaPorteSha256 = "efaa58d4489df2c82af8d45be5be9febc74757ea2d90ea83e15a0030cd23cf51";
    public const string ManifestSha256 = "be0af6d14bbb9053817f7a8db79ad7985b829bf5799b2f36c7e934bd5fab39d9";
    public static void Verify(ReadOnlySpan<byte> original, bool cartaPorte)
    {
        var expected = cartaPorte ? CartaPorteSha256 : ManifestSha256;
        if (!Convert.ToHexString(SHA256.HashData(original)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ROAD_DOCUMENT_TEMPLATE_MISMATCH");
    }
}
