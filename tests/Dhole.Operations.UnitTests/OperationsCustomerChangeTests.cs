using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCustomerChangeTests
{
    private static OperationsCase Create(Guid account, Guid? division)
    {
        var op = new OperationsCase { AccountId = account, ExecutiveUserId = Guid.NewGuid(),
            Idtra = "999.13067-test", Status = "ACTIVE", Version = 5, ModalityCode = "FCL",
            SourceQuoteId = Guid.NewGuid(), SourceQuoteOptionId = Guid.NewGuid(), TrackingNumber = "TEST",
            OpeningDataJson = new JsonObject { ["crmDivisionId"] = division?.ToString("D"),
                ["clientName"] = "Original", ["crmDivisionName"] = "Original división", ["pol"] = "Puerto",
                ["contactIds"] = new JsonArray(JsonValue.Create(Guid.NewGuid().ToString())) }.ToJsonString() };
        op.Stages.Add(new OperationsCaseStage { TeamId = Guid.NewGuid(), DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS" });
        return op;
    }

    [TestMethod]
    public void Independent_permissions_are_required_for_each_changed_identity()
    {
        var a = Guid.NewGuid(); var d = Guid.NewGuid(); var b = Guid.NewGuid(); var e = Guid.NewGuid();
        var op = Create(a, d);
        Assert.IsNull(OperationsCustomerChangePolicy.Validate(op, a, e, "Motivo", 5, false, true));
        Assert.IsNull(OperationsCustomerChangePolicy.Validate(op, b, e, "Motivo", 5, true, true));
        Assert.AreEqual("FORBIDDEN", OperationsCustomerChangePolicy.Validate(op, b, e, "Motivo", 5, true, false));
        Assert.AreEqual("FORBIDDEN", OperationsCustomerChangePolicy.Validate(op, a, e, "Motivo", 5, true, false));
        Assert.AreEqual("FORBIDDEN", OperationsCustomerChangePolicy.Validate(op, b, d, "Motivo", 5, false, true));
        var general = Create(a, null);
        Assert.IsNull(OperationsCustomerChangePolicy.Validate(general, b, null, "Motivo", 5, true, false));
        Assert.AreEqual("OPERATIONS_CASE_VERSION_CONFLICT", OperationsCustomerChangePolicy.Validate(op, b, e, "Motivo", 4, true, true));
        Assert.AreEqual("OPERATIONS_CUSTOMER_CHANGE_REASON_REQUIRED", OperationsCustomerChangePolicy.Validate(op, b, e, " ", 5, true, true));
        op.Status = "COMPLETED";
        Assert.AreEqual("OPERATIONS_CASE_CLOSED", OperationsCustomerChangePolicy.Validate(op, b, e, "Motivo", 5, true, true));
    }

    [TestMethod]
    public void Apply_preserves_operational_data_quote_and_assigned_seller()
    {
        var oldAccount = Guid.NewGuid(); var oldDivision = Guid.NewGuid();
        var op = Create(oldAccount, oldDivision);
        var seller = op.ExecutiveUserId; var quote = op.SourceQuoteId; var option = op.SourceQuoteOptionId;
        var team = op.Stages[0].TeamId; var id = op.Id; var number = op.Idtra;
        var target = Guid.NewGuid();
        OperationsCustomerChangePolicy.Apply(op, target, "Nueva", null, null, new HashSet<Guid>());
        Assert.AreEqual(target, op.AccountId);
        Assert.AreEqual(id, op.Id); Assert.AreEqual(number, op.Idtra);
        Assert.AreEqual(seller, op.ExecutiveUserId); Assert.AreEqual(quote, op.SourceQuoteId);
        Assert.AreEqual(option, op.SourceQuoteOptionId); Assert.AreEqual(team, op.Stages[0].TeamId);
        Assert.AreEqual("ACTIVE", op.Status); Assert.AreEqual("TEST", op.TrackingNumber);
        var updated = OperationsCargoMeasurements.Parse(op.OpeningDataJson);
        Assert.AreEqual("Puerto", updated["pol"]?.ToString());
        Assert.AreEqual("Nueva", updated["clientName"]?.ToString());
        Assert.AreEqual(0, ((JsonArray)updated["contactIds"]!).Count);
        Assert.AreEqual(oldDivision.ToString("D"), updated["customerChangeBaseline"]?["divisionId"]?.ToString());
        var ordinary = new JsonObject { ["crmDivisionId"] = Guid.NewGuid().ToString(), ["clientName"] = "Forged" };
        OperationsCustomerChangePolicy.PreserveIdentity(ordinary, updated);
        Assert.AreEqual("Nueva", ordinary["clientName"]?.ToString());
        Assert.IsNull(ordinary["crmDivisionId"]);
    }
}
