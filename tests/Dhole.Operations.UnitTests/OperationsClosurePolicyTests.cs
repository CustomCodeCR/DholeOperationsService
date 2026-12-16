using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsClosurePolicyTests
{
    [TestMethod]
    public void AttestationRequiresExactlyTheDepartmentChecklist()
    {
        var operational = OperationsClosurePolicy.RequiredChecks("OPERATIONAL");
        var financial = OperationsClosurePolicy.RequiredChecks("FINANCIAL");
        Assert.IsTrue(OperationsClosurePolicy.ValidAttestation("OPERATIONAL", operational, "Verified evidence reference"));
        Assert.IsFalse(OperationsClosurePolicy.ValidAttestation("OPERATIONAL", financial, "Verified evidence reference"));
        Assert.IsFalse(OperationsClosurePolicy.ValidAttestation("FINANCIAL", financial[..3], "Verified evidence reference"));
        Assert.IsFalse(OperationsClosurePolicy.ValidAttestation("FINANCIAL", financial, ""));
    }

    [TestMethod]
    public void FinalizationRequiresDifferentActorsAndTheSameEvidenceRevision()
    {
        var actor = Guid.NewGuid();
        var prior = new OperationsClosureApproval { Kind = "OPERATIONAL", ApprovedBy = actor, ApprovedAtCaseVersion = 5, Fingerprint = "a" };
        Assert.IsTrue(OperationsClosurePolicy.CanFinalize(prior, "FINANCIAL", Guid.NewGuid(), 5, "a"));
        Assert.IsFalse(OperationsClosurePolicy.CanFinalize(prior, "FINANCIAL", actor, 5, "a"));
        Assert.IsFalse(OperationsClosurePolicy.CanFinalize(prior, "FINANCIAL", Guid.NewGuid(), 6, "a"));
        Assert.IsFalse(OperationsClosurePolicy.CanFinalize(prior, "FINANCIAL", Guid.NewGuid(), 5, "b"));
        Assert.IsFalse(OperationsClosurePolicy.CanFinalize(prior, "OPERATIONAL", Guid.NewGuid(), 5, "a"));
    }

    [TestMethod]
    public void FinancialLeadershipCannotBeAssignedAsAnOperationalRole()
    {
        Assert.IsTrue(OperationsTeamResponsibility.IsValid("FINANCE_HEAD", "FINANZAS"));
        Assert.IsFalse(OperationsTeamResponsibility.IsValid("FINANCE_HEAD", "APERTURAS"));
        Assert.IsFalse(OperationsTeamResponsibility.Available("FINANCE_HEAD", true));
        var scopes = OperationsTeamCatalogEndpoints.RoleProfiles("FINANZAS")["FINANCE_HEAD"];
        CollectionAssert.Contains(scopes, "operations.closure.financial.approve");
        CollectionAssert.DoesNotContain(scopes, "operations.closure.operational.approve");
    }
}
