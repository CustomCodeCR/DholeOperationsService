using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Application.MaritimeDocuments;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class HouseBillOperationalProjectionTests
{
    [TestMethod]
    public async Task OperationalFieldsAndIndividualEquipmentDriveDraft()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddHttpClient().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var opening = """
            {"pol":"NINGBO, CHINA","poe":"CALDERA, COSTA RICA","pod":"SAN JOSE, COSTA RICA",
             "incoterm":"FOB","bookingNumber":"EXTERNAL-BOOKING","hblNumber":"EXTERNAL-HBL",
             "clientPoReference":"PO-TEST","invoiceReference":"INVOICE-TEST",
             "equipment":[{"quantity":1,"equipmentType":"40NOR"},{"quantity":1,"equipmentName":"40 HC"}],
             "equipmentUnits":[
               {"containerNumber":"TEST1","sealNumber":"S1","packageCount":66,"packageType":"Cajas","weightValue":16471,"weightUnit":"KG","volumeValue":62,"volumeUnit":"CBM"},
               {"containerNumber":"TEST2","sealNumber":"S2","packageCount":89,"packageType":"Pallets","weightValue":16763,"weightUnit":"KG","volumeValue":57.408,"volumeUnit":"CBM"}]}
            """;
        var draft = await HouseBillOperationalProjection.ReadAsync(opening, "CN", "CR", "FCL", true,
            "IDTRA123", "GCF-2026-0145", http, CancellationToken.None);
        Assert.AreEqual("IDTRA123", draft.BookingNumber);
        Assert.AreEqual("GCF-2026-0145", draft.BillNumber);
        Assert.AreEqual("PO-TEST", draft.ExportReferences);
        Assert.AreEqual("NINGBO, CHINA", draft.OriginCountry);
        Assert.AreEqual("CALDERA, COSTA RICA", draft.PortOfDischarge);
        Assert.AreEqual("SAN JOSE, COSTA RICA", draft.PlaceOfDelivery);
        Assert.AreEqual(draft.PlaceOfDelivery, draft.FreightPayableAt);
        Assert.AreEqual("Collect", draft.FreightPayment);
        Assert.AreEqual("CY-SD", draft.MovementType);
        Assert.AreEqual("40NOR", draft.Lines![0].EquipmentType);
        Assert.AreEqual("40HC", draft.Lines[1].EquipmentType);
        Assert.AreEqual("Cajas", draft.Lines[0].PackageType);
        Assert.AreEqual("Pallets", draft.Lines[1].PackageType);
        Assert.AreEqual(new HouseBillTotals(155, 33234m, 119.408m), HouseBillDraftRules.Totals(draft));
    }

    [TestMethod]
    public async Task MissingDeclaredEquipmentPreventsPartialTotals()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddHttpClient().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var opening = """
            {"invoiceReference":"INV-TEST","incoterm":"CIF","pol":"ORIGIN","poe":"PORT","pod":"DEST",
             "equipment":[{"quantity":2,"equipmentType":"40NOR"}],
             "equipmentUnits":[{"containerNumber":"TEST1","packageCount":66,"weightValue":16471,"weightUnit":"KG","volumeValue":62,"volumeUnit":"CBM"}]}
            """;
        var draft = await HouseBillOperationalProjection.ReadAsync(opening, "CN", "CR", "FCL", true,
            "IDTRA123", null, http, CancellationToken.None);
        Assert.AreEqual("INV-TEST", draft.ExportReferences);
        Assert.IsNull(draft.BillNumber);
        Assert.AreEqual("Prepaid", draft.FreightPayment);
        Assert.AreEqual("ORIGIN", draft.FreightPayableAt);
        Assert.HasCount(2, draft.Lines!);
        Assert.IsNull(draft.Lines![0].PackageType);
        CollectionAssert.Contains(HouseBillDraftRules.ReadinessBlockers(draft, true).ToArray(), "PACKAGE_TYPE_REQUIRED");
        Assert.AreEqual(new HouseBillTotals(null, null, null), HouseBillDraftRules.Totals(draft));
    }
    [TestMethod]
    public void FreightComesFromAcceptedQuoteSaleSubtotalsOnly()
    {
        var json = """{"costLines":[{"rateDetailId":"A","costDetailType":"Freight","currencyCode":"USD","quantity":2,"unitSale":850,"unitCost":500},{"rateDetailId":"B","costDetailType":"Freight","currencyCode":"USD","commercialSaleSubtotal":300},{"rateDetailId":"C","costDetailType":"Documentation","currencyCode":"USD","commercialSaleSubtotal":99}]}""";
        var freight = Dhole.Operations.Persistence.OperationsCommercialSnapshotReader.InternationalFreight(json);
        Assert.IsNotNull(freight);
        Assert.AreEqual("USD", freight.Value.Currency);
        Assert.AreEqual(2000m, freight.Value.Amount);
        Assert.IsNull(Dhole.Operations.Persistence.OperationsCommercialSnapshotReader.InternationalFreight(json.Replace("\"currencyCode\":\"USD\",\"commercialSaleSubtotal\":300", "\"currencyCode\":\"EUR\",\"commercialSaleSubtotal\":300")));
    }

    [TestMethod]
    public void HistoricalCurrencyBusinessValueIsUsedForHblFreight()
    {
        var json = """{"costLines":[{"rateDetailId":"A","costDetailType":"Freight","currencyCode":"CUR-2026-000001","currencyName":"USD","commercialSaleSubtotal":1750.125},{"rateDetailId":"B","costDetailType":"Freight","currencyCode":"USD","currencyName":"USD","commercialSaleSubtotal":99.125}]}""";
        var result = Dhole.Operations.Persistence.OperationsCommercialSnapshotReader.InternationalFreight(json);
        Assert.AreEqual(("USD", 1849.25m), result!.Value);
        Assert.IsNull(Dhole.Operations.Persistence.OperationsCommercialSnapshotReader.InternationalFreight(json.Replace("\"currencyCode\":\"USD\",\"currencyName\":\"USD\"", "\"currencyCode\":\"EUR\",\"currencyName\":\"USD\"")));
    }
}
