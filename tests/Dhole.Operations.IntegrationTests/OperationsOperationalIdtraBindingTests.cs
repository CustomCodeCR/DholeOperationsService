using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsOperationalIdtraBindingTests
{
    [TestMethod]
    public async Task ConfirmedReplacementArchivesOldLinkAndPreservesBothCases()
    {
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var quote = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var account = Guid.NewGuid();
        var old = new OperationsCase { CompanyId = company, AccountId = account, ModalityCode = "Fcl",
            Idtra = "IDTRA999.13060", SequenceNumber = 13060, SourceQuoteId = quote, SourceQuoteOptionId = quote,
            OpeningDataJson = "{\"preserve\":true}", CustomerStatusNotes = "En tránsito" };
        var target = new OperationsCase { CompanyId = company, AccountId = account, ModalityCode = "Fcl",
            Idtra = "IDTRA999.13078", SequenceNumber = 13078, CustomerStatusNotes = "Recibido" };
        var oldLink = new OperationsCaseQuoteLink { CaseId = old.Id, QuoteId = quote, QuoteOptionId = quote,
            IsPrimary = true, Status = "ACCEPTED", LinkedBy = actor };
        var change = new OperationsCaseQuoteLink { CaseId = target.Id, QuoteId = quote, QuoteOptionId = quote,
            Status = "PENDING_OPERATIONAL", LinkedBy = actor };
        db.Cases.AddRange(old, target);
        db.CaseQuoteLinks.AddRange(oldLink, change);
        await db.SaveChangesAsync();
        await OperationsQuoteReservationReplacement.ConfirmOperationalAsync(db, change, false, CancellationToken.None);
        await db.SaveChangesAsync();
        Assert.IsNull(old.SourceQuoteId);
        Assert.IsNull(old.SourceQuoteOptionId);
        Assert.IsFalse(oldLink.IsPrimary);
        Assert.AreEqual("REPLACED_OPERATIONAL", oldLink.Status);
        Assert.AreEqual("PENDING_LINK", change.Status);
        Assert.AreEqual("En tránsito", old.CustomerStatusNotes);
        Assert.AreEqual("Recibido", target.CustomerStatusNotes);
        Assert.AreEqual("{\"preserve\":true}", old.OpeningDataJson);
        Assert.AreEqual(2, await db.Cases.CountAsync());
        var version = old.Version;
        await OperationsQuoteReservationReplacement.ConfirmOperationalAsync(db, change, false, CancellationToken.None);
        Assert.AreEqual(version, old.Version);
    }
}
