using Dhole.Operations.Domain.Models;
namespace Dhole.Operations.Persistence.Cases;
public static class OperationsPolCorrection
{
    public static Task<string?> ApplyAsync(OperationsDbContext db, OperationsCase operation, OperationsCaseStage origin,
        Guid actor, Guid polId, string code, string label, string country, string terminal, string reason, CancellationToken ct) =>
        Task.FromResult<string?>("OPERATIONS_POL_CORRECTION_NOT_IMPLEMENTED");
}
