using System.Security.Claims;
using System.Text.Json;
using Dhole.Operations.Api.Realtime;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsRealtimeHardeningTests
{
    [TestMethod]
    public void ProjectionRetainsOnlyResourceRevisionAndFingerprint()
    {
        var id = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { caseId = id, version = 7, saleAmount = 1000, confidential = "fixture" });
        var result = OperationsRealtimeEnvelope.Parse("operations.case.updated.v1", payload);
        Assert.IsNotNull(result);
        Assert.AreEqual(id, result.CaseId);
        Assert.AreEqual(7L, result.Version);
        var safe = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("saleAmount", safe);
        Assert.DoesNotContain("fixture", safe);
        Assert.AreEqual(64, result.Fingerprint.Length);
        Assert.IsNull(OperationsRealtimeEnvelope.Parse("pricing.fake.v1", payload));
        Assert.IsNull(OperationsRealtimeEnvelope.Parse("operations.case.updated.v1", "[]"));
        Assert.IsNull(OperationsRealtimeEnvelope.Parse("operations.case.updated.v1", "{}"));
        Assert.IsNull(OperationsRealtimeEnvelope.Parse("operations.case.updated.v1", "invalid"));
    }

    [TestMethod]
    public void CargoMutationAndReviewResolutionUseSameAuthorizedCaseProjection()
    {
        var id=Guid.NewGuid();
        foreach (var name in new[]{"operations.case.cargo.changed.v1","operations.discrepancy.detected.v1","operations.case.updated.v1"})
        {
            var payload=JsonSerializer.Serialize(new { caseId=id,version=42 });
            var result=OperationsRealtimeEnvelope.Parse(name,payload);
            Assert.IsNotNull(result);
            Assert.AreEqual(id,result.CaseId);
            Assert.AreEqual(42L,result.Version);
            Assert.AreEqual(result.Fingerprint,OperationsRealtimeEnvelope.Fingerprint(payload));
        }
    }

    [TestMethod]
    public void DuplicateFingerprintAndQuarantineIdentityAreDeterministic()
    {
        var payload = JsonSerializer.Serialize(new { caseId = Guid.NewGuid(), version = 1, fingerprint = new string('A', 64) });
        var fingerprint = OperationsRealtimeEnvelope.Fingerprint(payload);
        Assert.AreEqual(fingerprint, OperationsRealtimeEnvelope.ReceiptFingerprint(payload));
        Assert.AreEqual(fingerprint, OperationsRealtimeEnvelope.ReceiptFingerprint(JsonSerializer.Serialize(new {
            projectionVersion = 1, fingerprint })));
        Assert.AreNotEqual(fingerprint, OperationsRealtimeEnvelope.Fingerprint(payload + " "));
        var first = OperationsRealtimeEnvelope.QuarantineId("stream-a", "1-0");
        Assert.AreEqual(first, OperationsRealtimeEnvelope.QuarantineId("stream-a", "1-0"));
        Assert.AreNotEqual(first, OperationsRealtimeEnvelope.QuarantineId("stream-b", "1-0"));
        Assert.AreNotEqual(first, OperationsRealtimeEnvelope.QuarantineId("stream-a", "2-0"));
    }

    [TestMethod]
    public void TeamEventsAreProjectedWithoutInventingACase()
    {
        var team = Guid.NewGuid();
        var p = OperationsRealtimeEnvelope.Parse("operations.team.permissions.changed.v1", JsonSerializer.Serialize(new { teamId = team }));
        Assert.IsNotNull(p);
        Assert.AreEqual(team, p.TeamId);
        Assert.IsNull(p.CaseId);
    }

    [TestMethod]
    public void FrameworkAndLegacyWireEnvelopesShareIdentityAndRejectConflicts()
    {
        var id = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { caseId = Guid.NewGuid(), Version = 4 });
        var fields = new Dictionary<string, string> {
            ["message_type"] = "operations.case.updated.v1", ["payload_json"] = payload,
            ["header:source_service"] = "DholeOperationsService", ["header:event_id"] = id.ToString("D"),
            ["header:message_id"] = id.ToString("D")
        };
        string Read(string name) => fields.GetValueOrDefault(name, "");
        var wire = OperationsRealtimeEnvelope.ParseWire(Read);
        Assert.IsNotNull(wire);
        Assert.AreEqual(id, wire.Id);
        Assert.AreEqual(4L, OperationsRealtimeEnvelope.Parse(wire.Type, wire.Payload)!.Version);
        fields["id"] = Guid.NewGuid().ToString();
        Assert.IsNull(OperationsRealtimeEnvelope.ParseWire(Read));
        fields["id"] = id.ToString();
        fields["type"] = "operations.case.updated.v1";
        fields["data"] = payload;
        Assert.AreEqual(wire, OperationsRealtimeEnvelope.ParseWire(Read));
        fields["sourceService"] = "DholePricingService";
        Assert.IsNull(OperationsRealtimeEnvelope.ParseWire(Read));
        Assert.IsTrue(OperationsRealtimeEnvelope.IsSeparateBusinessEvent("pricing.operations-review.resolved.v1"));
        Assert.IsTrue(OperationsRealtimeEnvelope.IsSeparateBusinessEvent("pricing.operations-review.revision-saved.v1"));
        Assert.IsTrue(OperationsRealtimeEnvelope.IsSeparateBusinessEvent("pricing.operations-review.recovery-requested.v1"));
        Assert.IsFalse(OperationsRealtimeEnvelope.IsSeparateBusinessEvent("pricing.fake.v1"));
    }

    [TestMethod]
    public void RegistryNeverRemovesReplacementSubscriptionUsingOldSnapshot()
    {
        var registry = new OperationsRealtimeSubscriptions();
        var user = new ClaimsPrincipal(new ClaimsIdentity());
        var id = Guid.NewGuid();
        Assert.IsTrue(registry.TryJoin("c1", id, user));
        Assert.IsTrue(registry.TryJoin("c2", id, user));
        var original = registry.ForCase(id).Single(x => x.ConnectionId == "c1");
        Assert.IsTrue(registry.TryJoin("c1", id, user));
        Assert.IsFalse(registry.IsCurrent(original));
        Assert.IsFalse(registry.Remove(original));
        registry.Disconnect("c1");
        Assert.AreEqual("c2", registry.ForCase(id).Single().ConnectionId);
        registry.Leave("c2", id);
        Assert.IsEmpty(registry.All());
    }

    [TestMethod]
    public void RegistryBoundsCaseSubscriptionsPerConnection()
    {
        var registry = new OperationsRealtimeSubscriptions();
        var user = new ClaimsPrincipal(new ClaimsIdentity());
        for (var i = 0; i < 32; i++) Assert.IsTrue(registry.TryJoin("c1", Guid.NewGuid(), user));
        Assert.IsFalse(registry.TryJoin("c1", Guid.NewGuid(), user));
        Assert.IsFalse(registry.TryJoin("c2", Guid.Empty, user));
        Assert.IsTrue(registry.TryJoin("c2", Guid.NewGuid(), user));
        registry.Disconnect("c1");
        Assert.HasCount(1, registry.All());
    }
}
