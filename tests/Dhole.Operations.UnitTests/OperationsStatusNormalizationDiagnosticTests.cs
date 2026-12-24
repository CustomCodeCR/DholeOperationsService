using Dhole.Operations.Domain.Services;
using Xunit;

public sealed class OperationsStatusNormalizationDiagnosticTests
{
    [Theory]
    [InlineData("Pre-Alerta","checklist",0)]
    [InlineData("Carga en Pto. Entrada","arrival-evidence",1)]
    [InlineData("Colocación CRC","ambiguous-operational",2)]
    [InlineData("Esperando Factura","ambiguous-financial",2)]
    [InlineData("Disputa","incident",0)]
    [InlineData("Finalizado","final-stage-evidence",1)]
    [InlineData("COMPLETED","internal-lifecycle",0)]
    [InlineData(null,"missing-evidence",0)]
    public void Historical_equivalences_require_review(string? raw,string category,int count)
    {
        var finding=OperationsStatusNormalizationDiagnostic.Classify(raw);
        Assert.Equal(raw,finding.RawCode);
        Assert.Equal(category,finding.Classification);
        Assert.True(finding.RequiresReview);
        Assert.Equal(count,finding.CandidateCodes.Length);
        Assert.All(finding.CandidateCodes,code=>Assert.Contains(OperationsOperationalStatusCatalog.All,d=>d.Code==code));
    }

    [Fact]
    public void Existing_official_code_is_not_transformed()
    {
        var finding=OperationsStatusNormalizationDiagnostic.Classify("FIN_BILLING");
        Assert.Equal("official-code-evidence-not-verified",finding.Classification);
        Assert.Equal("FIN_BILLING",Assert.Single(finding.CandidateCodes));
    }
}
