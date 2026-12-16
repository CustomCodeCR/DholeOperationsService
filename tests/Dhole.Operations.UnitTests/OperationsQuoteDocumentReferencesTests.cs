using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsQuoteDocumentReferencesTests
{
    [TestMethod]
    public void ReadsOnlyDistinctValidAcceptedStorageIds()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        var json = $$"""{"documentStorageIds":["{{id}}","{{id}}","invalid","00000000-0000-0000-0000-000000000000",5],"rateId":"{{other}}"}""";
        CollectionAssert.AreEqual(new[] { id }, OperationsQuoteDocumentReferences.Read(json).ToArray());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("invalid")]
    [DataRow("{}")]
    [DataRow("{\"documentStorageIds\":{}}")]
    public void LegacyOrInvalidSnapshotsReturnNoReferences(string? json) =>
        Assert.IsFalse(OperationsQuoteDocumentReferences.Read(json).Any());
}
