using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence.Messaging;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsAnalyticsCaseEventTests
{
    private static OperationsCase Case() => new()
    {
        CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), Idtra = "IDTRA123",
        ModalityCode = "FCL", OpeningDataJson = "{\"secret\":\"excluded\"}",
        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1), UpdatedAtUtc = DateTimeOffset.UtcNow
    };

    [TestMethod]
    public void StableEventIdentityAndAllowlistedPayload()
    {
        var item = Case();
        var first = OperationsAnalyticsCaseEvent.Create(item);
        var retry = OperationsAnalyticsCaseEvent.Create(item);
        Assert.AreEqual(first.EventId, retry.EventId);
        Assert.AreEqual(first.PayloadJson, retry.PayloadJson);
        using var json = JsonDocument.Parse(first.PayloadJson);
        var envelope = json.RootElement;
        var snapshot = envelope.GetProperty("snapshot");
        Assert.AreEqual(first.EventId, envelope.GetProperty("eventId").GetGuid());
        Assert.AreEqual("operations.analytics.case.snapshot.v1", envelope.GetProperty("eventName").GetString());
        Assert.AreEqual(item.CompanyId, snapshot.GetProperty("companyId").GetGuid());
        Assert.AreEqual(item.Id, snapshot.GetProperty("caseId").GetGuid());
        Assert.AreEqual(1L, snapshot.GetProperty("aggregateVersion").GetInt64());
        Assert.IsFalse(snapshot.TryGetProperty("openingDataJson",out _));
        Assert.IsFalse(snapshot.TryGetProperty("executiveUserId",out _));
        Assert.IsFalse(first.PayloadJson.Contains("secret"));
        Assert.AreEqual(13, snapshot.EnumerateObject().Count());
        item.Version++;
        Assert.AreNotEqual(first.EventId, OperationsAnalyticsCaseEvent.Create(item).EventId);
        item.Version--;
        item.CompanyId = Guid.NewGuid();
        Assert.AreNotEqual(first.EventId, OperationsAnalyticsCaseEvent.Create(item).EventId);
    }

    [TestMethod]
    public void RejectsMissingOwnerIdentityAndInvalidVersion()
    {
        var item = Case();
        item.CompanyId = Guid.Empty;
        Assert.ThrowsExactly<InvalidOperationException>(() => OperationsAnalyticsCaseEvent.Create(item));
        item.CompanyId = Guid.NewGuid();
        item.Version = 0;
        Assert.ThrowsExactly<InvalidOperationException>(() => OperationsAnalyticsCaseEvent.Create(item));
    }
}
