using System.Text.RegularExpressions;

namespace WingloLIS.Services;

public sealed partial class AgeDobService : IAgeDobService
{
    public string? DeriveDobForAstm(string? age, DateTime currentDate)
    {
        if (string.IsNullOrWhiteSpace(age))
        {
            return null;
        }

        var match = AgePattern().Match(age.Trim());
        if (!match.Success || !int.TryParse(match.Groups["value"].Value, out var value))
        {
            return null;
        }

        var unit = match.Groups["unit"].Value.ToUpperInvariant();
        var dob = unit switch
        {
            "" or "Y" => currentDate.AddYears(-value),
            "M" => currentDate.AddMonths(-value),
            "D" => currentDate.AddDays(-value),
            _ => (DateTime?)null
        };

        return dob?.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^(?<value>\d+)\s*(?<unit>[YMD]?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AgePattern();
}
