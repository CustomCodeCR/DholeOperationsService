using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsTeamMemberBatchPolicyTests
{
    [TestMethod]
    public void ValidUniqueBatchIsAccepted()
    {
        Assert.IsNull(OperationsTeamMemberBatchPolicy.Validate(
            [Guid.NewGuid(), Guid.NewGuid()], 10m));
    }

    [TestMethod]
    public void EmptyDuplicateAndInvalidMembersAreRejected()
    {
        var userId = Guid.NewGuid();
        Assert.AreEqual("TEAM_BATCH_SIZE_INVALID",
            OperationsTeamMemberBatchPolicy.Validate([], 10m));
        Assert.AreEqual("TEAM_BATCH_SIZE_INVALID",
            OperationsTeamMemberBatchPolicy.Validate(
                Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray(), 10m));
        Assert.AreEqual("TEAM_BATCH_DUPLICATE_USER",
            OperationsTeamMemberBatchPolicy.Validate([userId, userId], 10m));
        Assert.AreEqual("TEAM_BATCH_USER_INVALID",
            OperationsTeamMemberBatchPolicy.Validate([Guid.Empty], 10m));
    }

    [TestMethod]
    public void InvalidCapacityIsRejected()
    {
        Assert.AreEqual("TEAM_BATCH_CAPACITY_INVALID",
            OperationsTeamMemberBatchPolicy.Validate([Guid.NewGuid()], 0m));
        Assert.AreEqual("TEAM_BATCH_CAPACITY_INVALID",
            OperationsTeamMemberBatchPolicy.Validate([Guid.NewGuid()], 10000.01m));
    }
    [TestMethod]
    public void OrganizationalCoverageKeepsRegionalLocalAndPanamaResponsibilitiesSeparate()
    {
        Assert.AreEqual("regional", OperationsTeamMemberBatchPolicy.OrganizationKey("COORDINACION_ORIGEN", OperationsOriginRouting.CentralAmericaTeam));
        foreach (var department in new[] { "DESTINO_GT", "DESTINO_SV", "DESTINO_HN", "DESTINO_NI", "DESTINO_CO", "DESTINO_CW", "DESTINO_CR", "INVENTARIOS" })
            Assert.AreEqual("regional", OperationsTeamMemberBatchPolicy.OrganizationKey(department, "Responsibility"));
        Assert.AreEqual("costaRica", OperationsTeamMemberBatchPolicy.OrganizationKey("COSTA_RICA", "Local"));
        Assert.AreEqual("panama", OperationsTeamMemberBatchPolicy.OrganizationKey("PANAMA", "Local"));
        Assert.AreEqual("documentation", OperationsTeamMemberBatchPolicy.OrganizationKey("APERTURAS", "Opening"));
        Assert.AreEqual("documentation", OperationsTeamMemberBatchPolicy.OrganizationKey("DOCUMENTACION", "Documents"));
        Assert.IsNull(OperationsTeamMemberBatchPolicy.OrganizationKey("COORDINACION_ORIGEN", OperationsOriginRouting.FtlTeam));
        Assert.IsNull(OperationsTeamMemberBatchPolicy.OrganizationKey("UNKNOWN", "Legacy"));
    }

    [TestMethod]
    public void ResponsibilityBatchMustBeExplicitUniqueAndBounded()
    {
        var id = Guid.NewGuid();
        Assert.IsNull(OperationsTeamMemberBatchPolicy.ValidateResponsibilities([id, Guid.NewGuid()], 2));
        Assert.AreEqual("TEAM_RESPONSIBILITY_BATCH_INVALID", OperationsTeamMemberBatchPolicy.ValidateResponsibilities([id, id], 1));
        Assert.AreEqual("TEAM_RESPONSIBILITY_BATCH_INVALID", OperationsTeamMemberBatchPolicy.ValidateResponsibilities([Guid.Empty], 1));
        Assert.AreEqual("TEAM_RESPONSIBILITY_BATCH_SIZE_INVALID", OperationsTeamMemberBatchPolicy.ValidateResponsibilities([], 1));
        Assert.AreEqual("TEAM_RESPONSIBILITY_BATCH_SIZE_INVALID", OperationsTeamMemberBatchPolicy.ValidateResponsibilities(Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray(), 100));
    }

}
