using Dhole.Operations.Domain.Services;
using static Dhole.Operations.Domain.Services.OperationsCustomerChangePolicy;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCustomerChangePolicyTests
{
    private static readonly Identity Before = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    [TestMethod]
    [DataRow(FinancialClearance.Unknown, "OPERATIONS_CUSTOMER_CHANGE_FINANCIAL_VALIDATION_UNAVAILABLE")]
    [DataRow(FinancialClearance.Incompatible, "OPERATIONS_CUSTOMER_CHANGE_FINANCIAL_CONFLICT")]
    public void FinancialClearanceFailsClosed(FinancialClearance clearance, string error)
    {
        var result = Evaluate(Before, Before with { DivisionId = Guid.NewGuid() }, "Corrección", 5, 5, true, clearance);
        Assert.IsFalse(result.Allowed);
        Assert.AreEqual(error, result.ErrorCode);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ChangingDivisionPreservesAccountAndRequiresReviewOnlyForLinkedQuote(bool linked)
    {
        var next = Before with { DivisionId = Guid.NewGuid() };
        var result = Evaluate(Before, next, "Corrección", 5, 5, linked, FinancialClearance.Allowed);
        Assert.IsTrue(result.Allowed);
        Assert.AreEqual(linked, result.RequiresPricingReview);
        Assert.AreEqual(Before.AccountId, next.AccountId);
    }

    [TestMethod]
    public void ChangingAccountRequiresReviewForLinkedQuote()
    {
        var result = Evaluate(Before, new(Guid.NewGuid(), null, null), "Corrección", 5, 5, true, FinancialClearance.Allowed);
        Assert.IsTrue(result.Allowed);
        Assert.IsTrue(result.RequiresPricingReview);
    }

    [TestMethod]
    public void RejectsStaleVersionEvenWithFinancialClearance()
    {
        var result = Evaluate(Before, Before with { DivisionId = null }, "Corrección", 6, 5, true, FinancialClearance.Allowed);
        Assert.AreEqual("OPERATIONS_CASE_VERSION_CONFLICT", result.ErrorCode);
    }

    [TestMethod]
    public void RejectsNoChangeAndMissingReason()
    {
        Assert.AreEqual("OPERATIONS_CUSTOMER_CHANGE_NO_CHANGES",
            Evaluate(Before, Before, "Corrección", 5, 5, true, FinancialClearance.Allowed).ErrorCode);
        Assert.AreEqual("OPERATIONS_CUSTOMER_CHANGE_REASON_REQUIRED",
            Evaluate(Before, Before with { DivisionId = null }, " ", 5, 5, true, FinancialClearance.Allowed).ErrorCode);
    }
}
