using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public static class OperationsCustomerChangePolicy
{
    public const string DivisionScope = "operations.case.change-division";
    public const string AccountScope = "operations.case.change-account";

    public static Guid? Division(JsonObject data) =>
        Guid.TryParse(data["crmDivisionId"]?.ToString(), out var id) && id != Guid.Empty ? id : null;

    public static string? Validate(OperationsCase operation, Guid account, Guid? division,
        string? reason, long expectedVersion, bool canChangeAccount, bool canChangeDivision)
    {
        if (operation.Version != expectedVersion || expectedVersion < 1) return "OPERATIONS_CASE_VERSION_CONFLICT";
        if (operation.Status is "CANCELLED" or "COMPLETED") return "OPERATIONS_CASE_CLOSED";
        if (account == Guid.Empty || division == Guid.Empty) return "CRM_CUSTOMER_SELECTION_INVALID";
        var accountChanged = operation.AccountId != account;
        var divisionChanged = Division(OperationsCargoMeasurements.Parse(operation.OpeningDataJson)) != division;
        if (accountChanged && !canChangeAccount || divisionChanged && !canChangeDivision) return "FORBIDDEN";
        if (!accountChanged && !divisionChanged) return "OPERATIONS_CUSTOMER_CHANGE_NO_CHANGES";
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000) return "OPERATIONS_CUSTOMER_CHANGE_REASON_REQUIRED";
        return null;
    }

    // Only commercial identity and dependent contact references change. Do not
    // change the original seller, accepted snapshot, stages, documents or routes.
    public static void Apply(OperationsCase operation, Guid account, string accountName,
        Guid? division, string? divisionName, IReadOnlySet<Guid> validContacts)
    {
        var data = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        if (operation.SourceQuoteId.HasValue && !data.ContainsKey("customerChangeBaseline"))
            data["customerChangeBaseline"] = new JsonObject {
                ["accountId"] = operation.AccountId.ToString("D"),
                ["accountName"] = data["clientName"]?.DeepClone(),
                ["divisionId"] = Division(data)?.ToString("D"),
                ["divisionName"] = data["crmDivisionName"]?.DeepClone()
            };
        data["clientName"] = accountName;
        data["crmAccountId"] = account.ToString("D");
        if (data.ContainsKey("accountId")) data["accountId"] = account.ToString("D");
        data["crmDivisionId"] = division?.ToString("D");
        data["crmDivisionName"] = divisionName;
        if (data["contactIds"] is JsonArray contacts)
            data["contactIds"] = new JsonArray(contacts.Where(x => Guid.TryParse(x?.ToString(), out var id) &&
                validContacts.Contains(id)).Select(x => x?.DeepClone()).ToArray());
        operation.AccountId = account;
        operation.OpeningDataJson = data.ToJsonString();
    }

    public static void PreserveIdentity(JsonObject incoming, JsonObject previous)
    {
        foreach (var key in new[] { "accountId", "crmAccountId", "clientName", "crmDivisionId",
            "crmDivisionName", "customerChangeBaseline" })
            if (previous.TryGetPropertyValue(key, out var old)) incoming[key] = old?.DeepClone();
            else incoming.Remove(key);
    }
}
