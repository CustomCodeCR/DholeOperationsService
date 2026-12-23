using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Relational;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsRelationalModelsPostgresTests
{
    [TestMethod]
    public async Task EveryRelationalModelHasRealIdentityAndRelationship()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var models = db.Model.GetEntityTypes().Where(e => e.ClrType.Namespace == typeof(RelationalCaseCargoDetails).Namespace).ToArray();
        Assert.HasCount(52, models);
        Assert.IsTrue(models.All(e => e.FindPrimaryKey() is not null && e.GetSchema() == "operations" && e.GetTableName() is not null && e.GetForeignKeys().Count() == 1));
        await db.Set<RelationalCaseLegacyOriginDetails>().Take(1).ToListAsync();
        await db.Set<RelationalCaseLegacyOriginEquipment>().Take(1).ToListAsync();
        await db.Set<RelationalCaseLegacyOriginShippers>().Take(1).ToListAsync();
        await db.Set<RelationalCaseCargoDetails>().Take(1).ToListAsync();
        await db.Set<RelationalCaseCargoLines>().Take(1).ToListAsync();
        await db.Set<RelationalStageDestinationHeaders>().Take(1).ToListAsync();
        await db.Set<RelationalStageDestinationScopes>().Take(1).ToListAsync();
        await db.Set<RelationalStageDestinationUnits>().Take(1).ToListAsync();
        await db.Set<RelationalStageDestinationTaxes>().Take(1).ToListAsync();
        await db.Set<RelationalStageDestinationLabels>().Take(1).ToListAsync();
        await db.Set<RelationalLegDestinationDetails>().Take(1).ToListAsync();
        await db.Set<RelationalLegDestinationFields>().Take(1).ToListAsync();
        await db.Set<RelationalCaseEquipmentWeightHeaders>().Take(1).ToListAsync();
        await db.Set<RelationalCaseEquipmentUnitWeights>().Take(1).ToListAsync();
        await db.Set<RelationalHouseBillDraftDetails>().Take(1).ToListAsync();
        await db.Set<RelationalRoadDraftDetails>().Take(1).ToListAsync();
        await db.Set<RelationalRoadDraftCargoLines>().Take(1).ToListAsync();
        await db.Set<RelationalRoadDraftReview>().Take(1).ToListAsync();
        await db.Set<RelationalRoadDraftOcrSources>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftDetails>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftForm>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftRoute>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftLegacyConditions>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftStrings>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftPoints>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftEquipment>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftEquipmentConditions>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftServices>().Take(1).ToListAsync();
        await db.Set<RelationalManualDraftDocuments>().Take(1).ToListAsync();
        await db.Set<RelationalStageTransitDetails>().Take(1).ToListAsync();
        await db.Set<RelationalStageTransitObservations>().Take(1).ToListAsync();
        await db.Set<RelationalStageTransitOriginReview>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningExtensions>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningEquipmentExtensions>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningEquipmentConditions>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningServices>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningReferences>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningSupportDocuments>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningDetails>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningRoutes>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningParties>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningInvoiceReferences>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningEquipment>().Take(1).ToListAsync();
        await db.Set<RelationalCaseOpeningPoints>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalHeaders>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalRows>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalCost>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalCatalog>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalConfirmedCosts>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalCargo>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalEquipment>().Take(1).ToListAsync();
        await db.Set<RelationalReviewRelationalWeights>().Take(1).ToListAsync();
    }
}
