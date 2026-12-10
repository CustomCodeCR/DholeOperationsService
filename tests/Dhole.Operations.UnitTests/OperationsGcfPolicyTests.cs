using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsGcfPolicyTests
{
    [TestMethod]
    public void RootsAndChildrenFollowTheSpecifiedHierarchy()
    {
        var master = OperationsGcfPolicy.Root(2026, 145);
        Assert.AreEqual("GCF-2026-0145", master);
        Assert.AreEqual("GCF-2026-0145-HN", OperationsGcfPolicy.Country(master, "hn"));
        Assert.AreEqual("GCF-2026-0145-HN-1", OperationsGcfPolicy.Child(master, "HN", 1));
        Assert.AreEqual("GCF-2026-0145-GT-1", OperationsGcfPolicy.Child(master, "GT", 1));
        Assert.AreEqual("GCF-2026-10000", OperationsGcfPolicy.Root(2026, 10000));
    }

    [TestMethod]
    public void AnnualBoundaryUsesCostaRicaTime()
    {
        Assert.AreEqual(2026, OperationsGcfPolicy.IssueYear(new DateTimeOffset(2027, 1, 1, 5, 59, 59, TimeSpan.Zero)));
        Assert.AreEqual(2027, OperationsGcfPolicy.IssueYear(new DateTimeOffset(2027, 1, 1, 6, 0, 0, TimeSpan.Zero)));
        Assert.AreEqual("GCF-2027-0001", OperationsGcfPolicy.Root(2027, 1));
    }

    [TestMethod]
    public void ManualReferenceIsNormalized()
    {
        Assert.AreEqual("GCF-2026-0089", OperationsGcfPolicy.Manual(" gcf-2026-0089 "));
    }
}
