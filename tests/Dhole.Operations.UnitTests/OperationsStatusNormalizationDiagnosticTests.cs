using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsStatusNormalizationDiagnosticTests
{
    [TestMethod]
    [DataRow("Pre-Alerta","checklist",0)]
    [DataRow("Carga en Pto. Entrada","arrival-evidence",1)]
    [DataRow("Colocación CRC","ambiguous-operational",2)]
    [DataRow("Esperando Factura","ambiguous-financial",2)]
    [DataRow("Disputa","incident",0)]
    [DataRow("Finalizado","final-stage-evidence",1)]
    [DataRow("COMPLETED","internal-lifecycle",0)]
    [DataRow(null,"missing-evidence",0)]
    public void Historical_equivalences_require_review(string? raw,string category,int count)
    {
        var finding=OperationsStatusNormalizationDiagnostic.Classify(raw);
        Assert.AreEqual(raw,finding.RawCode);
        Assert.AreEqual(category,finding.Classification);
        Assert.IsTrue(finding.RequiresReview);
        Assert.AreEqual(count,finding.CandidateCodes.Length);
        foreach (var code in finding.CandidateCodes)
            Assert.IsTrue(OperationsOperationalStatusCatalog.All.Any(d=>d.Code==code));
    }

    [TestMethod]
    public void Existing_official_code_is_not_transformed()
    {
        var finding=OperationsStatusNormalizationDiagnostic.Classify("FIN_BILLING");
        Assert.AreEqual("official-code-evidence-not-verified",finding.Classification);
        Assert.AreEqual("FIN_BILLING",finding.CandidateCodes.Single());
    }

    [TestMethod]
    public void Filter_catalog_is_official_ordered_and_responsibility_aware()
    {
        Assert.AreEqual(33, OperationsOperationalStatusCatalog.FilterOptions(true,[],true).Length);
        var team=OperationsOperationalStatusCatalog.FilterOptions(false,["Destino / HUB"],false);
        Assert.AreEqual(15,team.Length);
        Assert.AreEqual("DEST_ARRIVAL_COORDINATION",team.First().Code);
        Assert.AreEqual("CANCELLED",team.Last().Code);
        Assert.IsFalse(team.Any(x=>x.Stage=="Finanzas" || x.Stage=="Origen"));
    }
}
