using Dhole.Operations.Api.Realtime;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsRealtimeTicketTests
{
    [TestMethod]
    public void TicketFormatAndLifetimeAreBounded()
    {
        Assert.IsTrue(OperationsRealtimeTicketStore.IsValidTicket(new string('A', 64)));
        Assert.IsFalse(OperationsRealtimeTicketStore.IsValidTicket(new string('a', 64)));
        Assert.IsFalse(OperationsRealtimeTicketStore.IsValidTicket(new string('A', 65)));
        Assert.IsFalse(OperationsRealtimeTicketStore.IsValidTicket(null));
        Assert.AreEqual(60d, OperationsRealtimeTicketStore.Lifetime.TotalSeconds);
    }

    [TestMethod]
    public void LargeAuthorizedJwtFitsTheTicketExchange()
    {
        Assert.IsTrue(OperationsRealtimeTicketStore.IsSupportedToken(new string('x', 12161)));
        Assert.IsFalse(OperationsRealtimeTicketStore.IsSupportedToken(new string('x', 32769)));
        Assert.IsFalse(OperationsRealtimeTicketStore.IsSupportedToken(""));
    }
}
