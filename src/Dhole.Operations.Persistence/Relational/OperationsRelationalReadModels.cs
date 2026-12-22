using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;
internal static partial class OperationsRelationalReadMapping
{
    internal static void Configure(ModelBuilder model)
    {
        ConfigureCargo(model);
        ConfigureDestination(model);
        ConfigureDraft(model);
        ConfigureTransit(model);
        ConfigureOpening(model);
        ConfigureLegacyOrigin(model);
        ConfigureReview(model);
    }
}
