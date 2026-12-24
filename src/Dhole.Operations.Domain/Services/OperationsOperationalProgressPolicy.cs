using Common = Dhole.Operations.Domain.Services.OperationsDestinationCommonPolicy;

namespace Dhole.Operations.Domain.Services;

/// <summary>Operational progress is distinct from the workflow stage lifecycle. Only
/// accepted destination facts and existing checklist evidence advance a scope.</summary>
public static class OperationsOperationalProgressPolicy
{
    public static string? Destination(Common.Scope scope, Common.Progress progress,
        IReadOnlyCollection<Common.Check> checks, DateTimeOffset now, bool executed = false)
    {
        if (scope.Kind is not ("FINAL" or "ENTRY_TRANSFER")) return null;
        if (scope.Arrival is not { } arrival || arrival > now) return "DEST_ARRIVAL_COORDINATION";
        if (executed) return scope.Kind == "FINAL" ? "DEST_OPERATION_COMPLETED" : "DEST_READY_TO_TRANSFER";
        bool Done(string code) => checks.Any(c => c.Code == code && c.Complete);
        bool Has(string code) => !string.IsNullOrWhiteSpace(progress.Fields.GetValueOrDefault(code));
        bool Actual(string code) => DateOnly.TryParseExact(progress.Fields.GetValueOrDefault(code), "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date) &&
            date >= Common.LocalDate(arrival, scope.Country) && date <= Common.LocalDate(now, scope.Country);

        string next;
        if (scope.Kind == "ENTRY_TRANSFER" && scope.OutboundTransport is not null &&
            progress.Validated && checks.Count > 0 && checks.All(c => c.Complete))
            next = "DEST_READY_TO_TRANSFER";
        else if (scope.Kind == "FINAL" && scope.Equipment && Done("DES-08") && !Done("DES-09"))
            next = "DEST_EQUIPMENT_RETURN_PENDING";
        else if (scope.Kind == "FINAL" && scope.Delivery && Done("DES-08")) next = "DEST_DELIVERED";
        else if (scope.Kind == "FINAL" && scope.Delivery && Actual("ACTUAL_PICKUP") && !Actual("ACTUAL_DELIVERY"))
            next = "DEST_DELIVERY_ROUTE";
        else if (scope.Kind == "FINAL" && Has("PA_LOCAL_TRANSFER_REFERENCE") && Actual("TRANSFER_ACTUAL"))
            next = "DEST_LOCAL_TRANSFER";
        else if ((scope.Delivery || scope.OutboundTransport is not null) && Done("DES-07") &&
            Done("DES-05") && (!scope.Customs || Done("DES-06")))
            next = scope.Transport is ("MARITIME" or "AIR") && !Actual("ACTUAL_PICKUP")
                ? "DEST_PICKUP_PENDING" : "DEST_DISPATCH_PREPARATION";
        else if (Done("DES-05") && (!scope.Customs || Done("DES-06")) &&
            (!(scope.Discharge || scope.Delivery || scope.Warehouse) || Done("DES-18")))
            next = "DEST_CARGO_RELEASED";
        else if (scope.Customs && (Actual("CUSTOMS_SUBMISSION_DATE") ||
            progress.Fields.GetValueOrDefault("CUSTOMS_STATUS") is "SUBMITTED" or "HOLD" or "RELEASED"))
            next = "DEST_CUSTOMS";
        else if (scope.Warehouse && Actual("ACTUAL_WAREHOUSE_ENTRY") && Has("WAREHOUSE_ENTRY_REFERENCE"))
            next = "DEST_WAREHOUSE";
        else if ((scope.Discharge && !Actual("DISCHARGE_DATE")) || (scope.Deconsolidation && !Actual("ACTUAL_DECONSOLIDATION")))
            next = "DEST_UNLOAD_PENDING";
        else next = "DEST_CARGO_ARRIVED";

        // A routine edit cannot erase an already recorded milestone. A pickup can
        // legitimately follow release (catalog order is not a mandatory sequence).
        var prior = OperationsOperationalStatusCatalog.All.SingleOrDefault(d => d.Code == progress.OperationalStatusCode && d.Stage == "Destino / HUB");
        var candidate = OperationsOperationalStatusCatalog.All.Single(d => d.Code == next);
        if (prior is null || candidate.Order >= prior.Order ||
            prior.Code == "DEST_CARGO_RELEASED" && next == "DEST_PICKUP_PENDING" ||
            prior.Code == "DEST_EQUIPMENT_RETURN_PENDING" && next == "DEST_DELIVERED" && Done("DES-09") ||
            prior.Code == "DEST_READY_TO_TRANSFER" && !progress.Validated) return next;
        return prior.Code;
    }

    public static bool CanRecordFinance(string? previous, string target, string caseStatus) =>
        caseStatus == "CANCELLED" ? false :
        caseStatus == "COMPLETED" ? previous == "FIN_SETTLED" && target == "FIN_ARCHIVED" :
        caseStatus is not ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA") ? false :
        (previous, target) switch
        {
            (null, "FIN_DOCUMENTS_PENDING" or "FIN_SUPPLIER_INVOICES_PENDING" or "FIN_PRESETTLEMENT") => true,
            ("FIN_DOCUMENTS_PENDING", "FIN_SUPPLIER_INVOICES_PENDING" or "FIN_PRESETTLEMENT") => true,
            ("FIN_SUPPLIER_INVOICES_PENDING", "FIN_PRESETTLEMENT") => true,
            ("FIN_PRESETTLEMENT", "FIN_BILLING") => true,
            ("FIN_BILLING", "FIN_PAYMENT_PENDING") => true,
            _ => false
        };
}
