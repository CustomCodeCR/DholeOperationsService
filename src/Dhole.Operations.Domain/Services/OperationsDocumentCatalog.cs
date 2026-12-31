using System.Text.Json;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public sealed record OperationsDocumentType(string Code, string Label, string Category,
    bool Versioned, bool GeneratedBySystem, string Classification, bool Legacy = false);

/// <summary>Canonical document catalog from Catalogo_documentos_Dhole.xlsx, Catálogo.
/// Existing non-catalog variants remain explicit legacy entries; historical IDs never change.
/// Classification for maritime/air transport documents comes from operational rules.
/// </summary>
public static class OperationsDocumentCatalog
{
    public static readonly OperationsDocumentType[] Entries = Load();

    private static OperationsDocumentType[] Load()
    {
        using var source = typeof(OperationsDocumentCatalog).Assembly
            .GetManifestResourceStream("OperationsDocumentCatalog.json")!;
        return JsonSerializer.Deserialize<OperationsDocumentType[]>(source)!;
    }

    private static readonly IReadOnlyDictionary<string, OperationsDocumentType> ByCode =
        Entries.ToDictionary(e => e.Code, StringComparer.Ordinal);

    public static OperationsDocumentType? Find(string? code) =>
        code is not null && ByCode.TryGetValue(code, out var type) ? type : null;

    public static bool IsVersioned(string? code) => Find(code)?.Versioned == true;
    public static bool IsMaster(string? code) => Find(code)?.Classification == "MASTER";
    public static bool IsChild(string? code) => Find(code)?.Classification == "CHILD";

    // Only definitive external transportation documents carry operational identifiers.
    public static string? NumberField(string? code) => code switch
    {
        "MBL" or "SEA_WAYBILL" => "mblNumber",
        "HBL" or "TELEX_RELEASE" or "EXTERNAL_ORIGINAL_HBL" => "hblNumber",
        "MAWB" or "EXTERNAL_ORIGINAL_MAWB" => "mawb",
        "HAWB" or "EXTERNAL_ORIGINAL_HAWB" => "hawb",
        _ => null
    };

    // Documentary requirements rely on received external documents, not origin department.
    public static bool? ChecklistFact(string? code, IEnumerable<OperationsDocument> documents)
    {
        bool Received(params string[] types) => documents.Any(d => d.AccessClass == OperationsDocumentPolicy.Operational &&
            (d.Status is not ("REMOVED" or "ANNULLED")) && types.Contains(d.DocumentTypeCode, StringComparer.Ordinal));
        return code switch
        {
            "DOC_2027_SEA_DRAFT" => Received("RECEIVED_DRAFT_HBL", "DRAFT_HBL"),
            "DOC_2027_SEA_ORIGINAL" => Received("ORIGINAL_BL", "GENERATED_HBL"),
            "DOC_2027_SEA_RELEASE" => Received("SEA_WAYBILL") && Received("TELEX_RELEASE", "EXTERNAL_ORIGINAL_HBL"),
            "DOC_2027_AIR_DRAFT" => Received("RECEIVED_DRAFT_HAWB"),
            "DOC_2027_AIR_ORIGINAL" => Received("EXTERNAL_ORIGINAL_MAWB") && Received("EXTERNAL_ORIGINAL_HAWB"),
            "DOC_2027_ROAD_ORIGINAL" => Received("CARTA_PORTE", "ROAD_WAYBILL", "ROAD_BOL"),
            _ => null // no false completion for manual reviews, releases or ambiguous leg requirements
        };
    }

    public static int NextVersionNumber(OperationsDocument document) =>
        checked(document.Versions.Select(v => v.VersionNumber).DefaultIfEmpty(0).Max() + 1);

    public static void RemoveVersion(OperationsDocument document, OperationsDocumentVersion target, Guid actor, DateTimeOffset now)
    {
        var current = CurrentVersion(document);
        target.RemovedAtUtc = now;
        target.RemovedBy = actor;
        if (current?.Id != target.Id) return;
        var fallback = LatestValidVersion(document);
        document.CurrentVersionId = fallback?.Id;
        document.Status = fallback is null ? "REMOVED" : "PENDING_REVIEW";
    }

    public static OperationsDocumentVersion? CurrentVersion(OperationsDocument document) =>
        document.Status == "REMOVED" ? null : document.CurrentVersionId.HasValue
            ? document.Versions.FirstOrDefault(v => v.Id == document.CurrentVersionId && v.RemovedAtUtc == null)
            : document.Versions.Where(v => v.RemovedAtUtc == null).OrderByDescending(v => v.VersionNumber).FirstOrDefault();

    public static OperationsDocumentVersion? LatestValidVersion(OperationsDocument document) => document.Versions
        .Where(v => v.RemovedAtUtc == null && v.ReviewStatus != "ANNULLED")
        .OrderByDescending(v => v.VersionNumber).FirstOrDefault();
}
