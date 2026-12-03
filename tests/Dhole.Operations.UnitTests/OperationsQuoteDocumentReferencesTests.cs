using Dhole.Operations.Domain.Services;
using Xunit;

namespace Dhole.Operations.UnitTests;

public sealed class OperationsQuoteDocumentReferencesTests
{
    [Fact]
    public void ReadsOnlyDistinctValidAcceptedStorageIds()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        var json = $$"""{"documentStorageIds":["{{id}}","{{id}}","invalid","00000000-0000-0000-0000-000000000000",5],"rateId":"{{other}}"}""";
        Assert.Equal(new[] { id }, OperationsQuoteDocumentReferences.Read(json));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("{}")]
    [InlineData("{\"documentStorageIds\":{}}")]
    public void LegacyOrInvalidSnapshotsReturnNoReferences(string? json) =>
        Assert.Empty(OperationsQuoteDocumentReferences.Read(json));
}
