using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;
internal static partial class OperationsRelationalReadMapping
{
    internal static void Configure(ModelBuilder model)
    {
        ConfigureCargo(model);
        ConfigureDestination(model);
        ConfigureDraft(model);
        ConfigureManualForm(model);
        ConfigureTransit(model);
        ConfigureOpening(model);
        ConfigureOpeningExtensions(model);
        ConfigureLegacyOrigin(model);
        ConfigureReview(model);
    }
}
