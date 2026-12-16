using System.Globalization;
namespace Dhole.Operations.Domain.Services;

public static class OperationsOriginBookingPolicy
{
    public static bool Applies(string? modality, string? transport)
    {
        var mode = modality?.Trim().ToUpperInvariant();
        var kind = transport?.Trim().ToUpperInvariant();
        return (mode is "FCL" or "LCL") &&
            (string.IsNullOrEmpty(kind) || kind is "MARITIME" or "SEA" or "OCEAN");
    }
    public static bool ValidReference(string? number) => number is null || number.Trim().Length <= 250;
    public static bool ValidOptionalDate(string? date) => string.IsNullOrWhiteSpace(date) || ValidDate(date);
    private static bool ValidDate(string? date) => DateOnly.TryParseExact(date?.Trim(), "yyyy-MM-dd",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    public static bool HasBookingData(string? number, string? date) =>
        !string.IsNullOrWhiteSpace(number) && ValidReference(number) && ValidDate(date);
    public static bool IsShippingOrder(string? type) => type is "SHIPPING_ORDER" or "GENERATED_SHIPPING_ORDER";
    public static bool CanAdvance(string? currentStatus, bool hasActualDeparture) =>
        !hasActualDeparture && (currentStatus is null or "ORIGIN_COORDINATION" or "CARGO_PICKUP" or "ORIGIN_WAREHOUSE");
}
