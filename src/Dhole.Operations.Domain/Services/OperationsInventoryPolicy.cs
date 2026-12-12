namespace Dhole.Operations.Domain.Services;
public static class OperationsInventoryPolicy
{
    public const decimal MaximumQuantity = 999999999999999m;
    public static bool Covered(string? country) => country is "CR" or "PA" || OperationsDestinationCommonPolicy.RegionalCountry(country);
    public static bool ValidQuantity(decimal quantity) => quantity>=0 && quantity<=MaximumQuantity && decimal.Round(quantity,3)==quantity;
    public static bool CanMove(decimal balance,string kind,decimal delta) =>
        ValidQuantity(balance) && delta!=0 && delta>=-MaximumQuantity && delta<=MaximumQuantity && ValidQuantity(Math.Abs(delta)) &&
        (kind=="IN" && delta>0 || kind=="OUT" && delta<0 || kind=="ADJUSTMENT") &&
        ValidQuantity(balance+delta);
    public static decimal? Accuracy(decimal registered,decimal physical) =>
        !ValidQuantity(registered) || !ValidQuantity(physical) ? null :
        Math.Max(registered,physical)==0 ? 100 : 100*(1-Math.Abs(registered-physical)/Math.Max(registered,physical));
}
