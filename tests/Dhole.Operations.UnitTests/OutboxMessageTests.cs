using CustomCodeFramework.Messaging.Outbox;
using Dhole.Operations.Persistence.Messaging;

namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OutboxMessageTests
{
    [TestMethod]
    public void OpeningNotificationTargetsOnlyAssignedUserAndHasStableBusinessKey()
    {
        var caseId = Guid.NewGuid();
        var assignment = Guid.NewGuid();
        var user = Guid.NewGuid();
        var first = OperationsOutboxFactory.CreateOpeningAssignedNotification(caseId, "IDTRA123", assignment, user);
        var second = OperationsOutboxFactory.CreateOpeningAssignedNotification(caseId, "IDTRA123", assignment, user);
        Assert.AreEqual("notifications.notification.requested", first.EventName);
        using var a = System.Text.Json.JsonDocument.Parse(first.PayloadJson);
        using var b = System.Text.Json.JsonDocument.Parse(second.PayloadJson);
        var payload = a.RootElement;
        Assert.AreEqual("System", payload.GetProperty("channel").GetString());
        Assert.AreEqual(1, payload.GetProperty("recipients").GetArrayLength());
        Assert.AreEqual(user.ToString("D"), payload.GetProperty("recipients")[0].GetProperty("userId").GetString());
        Assert.AreEqual(payload.GetProperty("idempotencyKey").GetString(), b.RootElement.GetProperty("idempotencyKey").GetString());
        Assert.AreEqual($"/operations/cases/{caseId:D}", payload.GetProperty("payload").GetProperty("route").GetString());
    }

    [TestMethod]
    public void OpeningEmailUsesVerifiedRecipientAndDistinctStableChannelKey()
    {
        var caseId = Guid.NewGuid();
        var assignment = Guid.NewGuid();
        var user = Guid.NewGuid();
        var system = OperationsOutboxFactory.CreateOpeningAssignedNotification(caseId, "IDTRA123", assignment, user);
        var email = OperationsOutboxFactory.CreateOpeningAssignedNotification(caseId, "IDTRA123", assignment, user, "operator@example.test");
        var retry = OperationsOutboxFactory.CreateOpeningAssignedNotification(caseId, "IDTRA123", assignment, user, "operator@example.test");
        using var s = System.Text.Json.JsonDocument.Parse(system.PayloadJson);
        using var e = System.Text.Json.JsonDocument.Parse(email.PayloadJson);
        using var r = System.Text.Json.JsonDocument.Parse(retry.PayloadJson);
        Assert.AreEqual("Email", e.RootElement.GetProperty("channel").GetString());
        Assert.AreEqual("operator@example.test", e.RootElement.GetProperty("recipients")[0].GetProperty("address").GetString());
        Assert.AreEqual(user.ToString("D"), e.RootElement.GetProperty("recipients")[0].GetProperty("userId").GetString());
        Assert.AreNotEqual(s.RootElement.GetProperty("idempotencyKey").GetString(), e.RootElement.GetProperty("idempotencyKey").GetString());
        Assert.AreEqual(e.RootElement.GetProperty("idempotencyKey").GetString(), r.RootElement.GetProperty("idempotencyKey").GetString());
        Assert.ThrowsExactly<ArgumentException>(() => OperationsOutboxFactory.CreateOpeningAssignedNotification(caseId, "IDTRA123", assignment, user, "not-an-email"));
    }

    [TestMethod]
    public void OriginNotificationsHaveDistinctStableKeysAndCorrectRecipient()
    {
        var caseId = Guid.NewGuid();
        var assignment = Guid.NewGuid();
        var user = Guid.NewGuid();
        string Key(string? email)
        {
            var message = OperationsOutboxFactory.CreateOriginAssignedNotification(caseId, "IDTRA123", assignment, user, email);
            using var doc = System.Text.Json.JsonDocument.Parse(message.PayloadJson);
            var root = doc.RootElement;
            Assert.AreEqual(email is null ? "System" : "Email", root.GetProperty("channel").GetString());
            Assert.AreEqual(user.ToString("D"), root.GetProperty("recipients")[0].GetProperty("userId").GetString());
            Assert.AreEqual(email, root.GetProperty("recipients")[0].GetProperty("address").GetString());
            return root.GetProperty("idempotencyKey").GetString()!;
        }
        Assert.AreEqual(Key(null), Key(null));
        Assert.AreEqual(Key("operator@example.test"), Key("operator@example.test"));
        Assert.AreNotEqual(Key(null), Key("operator@example.test"));
    }

    [TestMethod]
    public void MaritimePrealertHasIndependentStableEmailKeyAndRequiresVerifiedAddress()
    {
        var caseId = Guid.NewGuid(); var departure = Guid.NewGuid(); var user = Guid.NewGuid();
        var system = OperationsOutboxFactory.CreateFclPrealert(caseId, "IDTRA123", departure, user, "TRANSITO", "2026-12-09");
        var email = OperationsOutboxFactory.CreateFclPrealertEmail(caseId, "IDTRA123", departure, user, "TRANSITO", "2026-12-09");
        var retry = OperationsOutboxFactory.CreateFclPrealertEmail(caseId, "IDTRA123", departure, user, "TRANSITO", "2026-12-09");
        var s = System.Text.Json.Nodes.JsonNode.Parse(system.PayloadJson)!.AsObject();
        var e = System.Text.Json.Nodes.JsonNode.Parse(email.PayloadJson)!.AsObject();
        var r = System.Text.Json.Nodes.JsonNode.Parse(retry.PayloadJson)!.AsObject();
        Assert.AreEqual("System", s["channel"]!.ToString());
        Assert.AreEqual("Email", e["channel"]!.ToString());
        Assert.AreEqual(s["idempotencyKey"]!.ToString() + ":email", e["idempotencyKey"]!.ToString());
        Assert.AreEqual(e["idempotencyKey"]!.ToString(), r["idempotencyKey"]!.ToString());
        Assert.ThrowsExactly<InvalidOperationException>(() => OperationsOutboxFactory.ResolvePrealertEmail(e, null));
        var resolved = System.Text.Json.Nodes.JsonNode.Parse(OperationsOutboxFactory.ResolvePrealertEmail(e, "operator@example.test"))!;
        Assert.AreEqual("operator@example.test", resolved["recipients"]![0]!["address"]!.ToString());
        Assert.AreEqual(user.ToString("D"), resolved["recipients"]![0]!["userId"]!.ToString());
    }

    [TestMethod]
    public void FactoryValidatesNameAndJson()
    {
        Assert.ThrowsExactly<ArgumentException>(() => OperationsOutboxFactory.Create("", "{}"));
        Assert.Throws<System.Text.Json.JsonException>(() => OperationsOutboxFactory.Create("operations.changed", "{"));
        var message = OperationsOutboxFactory.Create("operations.changed", "{\"id\":123}");
        Assert.AreEqual("operations.changed", message.EventName);
        Assert.AreEqual("operations.changed", message.EventType);
        Assert.AreEqual("DholeOperationsService", message.SourceService);
        Assert.AreNotEqual(Guid.Empty, message.EventId);
        Assert.AreEqual(OutboxMessageStatus.Pending, message.Status);
        Assert.IsNull(message.ProcessedAtUtc);
    }
}
