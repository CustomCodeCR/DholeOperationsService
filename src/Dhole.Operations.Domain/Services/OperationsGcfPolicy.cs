using System.Globalization;
using System.Text.RegularExpressions;

namespace Dhole.Operations.Domain.Services;

public static partial class OperationsGcfPolicy
{
    public const long Maximum = 999999999999L;

    // Costa Rica is UTC-06 year-round. The year belongs to the issue date, not ETD.
    public static int IssueYear(DateTimeOffset instant) => instant.ToOffset(TimeSpan.FromHours(-6)).Year;

    public static string Root(int year, long number)
    {
        if (year is < 1 or > 9999 || number is < 1 or > Maximum)
            throw new ArgumentOutOfRangeException(nameof(number));
        return FormattableString.Invariant($"GCF-{year:D4}-{number:D4}");
    }

    public static string Country(string master, string country)
    {
        if (!RootPattern().IsMatch(master)) throw new ArgumentException("Invalid GCF master.", nameof(master));
        var code = country.Trim().ToUpperInvariant();
        if (!CountryPattern().IsMatch(code) || code == "ZZ")
            throw new ArgumentException("Destination country required.", nameof(country));
        return $"{master}-{code}";
    }

    public static string Child(string master, string country, long number)
    {
        if (number is < 1 or > Maximum) throw new ArgumentOutOfRangeException(nameof(number));
        return Country(master, country) + "-" + number.ToString(CultureInfo.InvariantCulture);
    }

    public static string Manual(string value)
    {
        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length is < 1 or > 120 || normalized.Any(char.IsControl))
            throw new ArgumentException("Invalid GCF reference.", nameof(value));
        return normalized;
    }

    [GeneratedRegex(@"\AGCF-[0-9]{4}-[0-9]{4,12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RootPattern();

    [GeneratedRegex(@"\A[A-Z]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CountryPattern();
}
