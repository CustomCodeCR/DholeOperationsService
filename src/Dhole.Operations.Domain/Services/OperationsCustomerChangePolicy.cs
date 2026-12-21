namespace Dhole.Operations.Domain.Services;

/// <summary>A customer reassignment requires explicit financial clearance; absence of evidence never means clearance.</summary>
public static class OperationsCustomerChangePolicy
{
    public enum FinancialClearance { Unknown, Allowed, Incompatible }

    public sealed record Identity(Guid AccountId, Guid? DivisionId, Guid? ContactId);
    public sealed record Decision(string? ErrorCode, bool RequiresPricingReview)
    {
        public bool Allowed => ErrorCode is null;
    }

    public static Decision Evaluate(Identity previous, Identity proposed, string? reason,
        long currentVersion, long expectedVersion, bool hasLinkedQuote,
        FinancialClearance financialClearance)
    {
        if (expectedVersion != currentVersion || expectedVersion < 1)
            return new("OPERATIONS_CASE_VERSION_CONFLICT", false);
        if (proposed.AccountId == Guid.Empty || proposed.DivisionId == Guid.Empty || proposed.ContactId == Guid.Empty)
            return new("CRM_CUSTOMER_SELECTION_INVALID", false);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            return new("OPERATIONS_CUSTOMER_CHANGE_REASON_REQUIRED", false);
        if (previous == proposed)
            return new("OPERATIONS_CUSTOMER_CHANGE_NO_CHANGES", false);
        if (financialClearance == FinancialClearance.Incompatible)
            return new("OPERATIONS_CUSTOMER_CHANGE_FINANCIAL_CONFLICT", false);
        if (financialClearance != FinancialClearance.Allowed)
            return new("OPERATIONS_CUSTOMER_CHANGE_FINANCIAL_VALIDATION_UNAVAILABLE", false);

        // Both account and division changes require commercial reconciliation
        // when an accepted or linked quotation exists. A contact-only correction
        // does not alter the commercial customer identity.
        return new(null, hasLinkedQuote &&
            (previous.AccountId != proposed.AccountId || previous.DivisionId != proposed.DivisionId));
    }
}
