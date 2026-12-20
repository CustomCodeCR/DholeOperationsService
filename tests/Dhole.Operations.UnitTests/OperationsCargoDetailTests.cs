using Dhole.Operations.Domain.Services;
using static Dhole.Operations.Domain.Services.OperationsCargoDetail;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCargoDetailTests
{
    private static Line NewLine(Guid? equipment=null) => new(Guid.NewGuid(),equipment,null,null,"Carga",null,"BOX","Caja",
        3,new(350,"KG"),new(300,"KG"),null,new(120,100,150,"CM"),true);

    [TestMethod]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void CalculatesDimensionsAndWeights(string mode)
    {
        var rows=Validate(new(mode,6000,[NewLine()]),new HashSet<Guid>());
        var sum=Sum(rows,mode,6000);
        Assert.AreEqual(5.4m,sum.VolumeCbm);
        Assert.AreEqual(1050m,sum.GrossKg);
        Assert.AreEqual(900m,sum.NetKg);
        Assert.AreEqual(3L,sum.Packages);
        Assert.AreEqual(3L,sum.Stackable);
        if(mode=="AIR") { Assert.AreEqual(900m,sum.VolumetricKg); Assert.AreEqual(1050m,sum.ChargeableKg); }
    }

    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    public void MovesStableLineWithoutDuplication(string mode)
    {
        var a=Guid.NewGuid(); var b=Guid.NewGuid(); var ids=new HashSet<Guid>{a,b};
        var line=NewLine(a) with { Size=null,Stackable=null,Volume=new(10,"CBM",true),Gross=new(100,"LB",true),Net=null };
        var moved=line with { EquipmentId=b };
        var rows=Validate(new(mode,6000,[moved]),ids);
        Assert.AreEqual(line.Id,rows[0].Line.Id);
        Assert.AreEqual(45.359237m,Sum(rows,mode,6000).GrossKg);
        Assert.AreEqual(10m,Sum(rows,mode,6000).VolumeCbm);
        Assert.AreEqual(0L,Sum(rows.Where(x=>x.Line.EquipmentId==a),mode,6000).Packages);
        Assert.ThrowsExactly<ArgumentException>(()=>Validate(new(mode,6000,[line,moved]),ids));
    }

    [TestMethod]
    public void AirUsesVolumeWhenHigherAndPreservesUnknownNet()
    {
        var line=NewLine() with { Gross=new(100,"KG"),Net=null };
        var totals=Sum(Validate(new("AIR",6000,[line]),new HashSet<Guid>()),"AIR",6000);
        Assert.AreEqual(900m,totals.ChargeableKg);
        Assert.IsNull(totals.NetKg);
        Assert.ThrowsExactly<ArgumentException>(()=>Validate(new("AIR",6000,[line with { Net=new(200,"KG") }]),new HashSet<Guid>()));
    }
    [TestMethod]
    public void ConfirmationRequiresCompleteLinesAndAllEquipment()
    {
        var a=Guid.NewGuid(); var b=Guid.NewGuid(); var ids=new HashSet<Guid>{a,b};
        var line=NewLine(a) with { PackageTypeId=Guid.NewGuid(), Size=null,Stackable=null,Volume=new(10,"CBM",true) };
        Assert.IsFalse(CanConfirm(new("FCL",6000,[line]),ids));
        var second=line with { Id=Guid.NewGuid(),EquipmentId=b };
        Assert.IsTrue(CanConfirm(new("FCL",6000,[line,second]),ids));
        Assert.IsFalse(CanConfirm(new("FCL",6000,[line,second with { Net=null }]),ids));
        var air=NewLine() with { PackageTypeId=Guid.NewGuid() };
        Assert.IsTrue(CanConfirm(new("AIR",6000,[air]),new HashSet<Guid>()));
        Assert.IsFalse(CanConfirm(new("AIR",6000,[air with { Stackable=null }]),new HashSet<Guid>()));
    }
}
