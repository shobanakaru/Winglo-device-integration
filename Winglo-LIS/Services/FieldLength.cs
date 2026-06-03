namespace WingloLIS.Services;

public static class FieldLength
{
    public static string? Clip(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }

    public static string? NormalizeAssay(string? assayCode)
    {
        if (string.IsNullOrWhiteSpace(assayCode))
        {
            return assayCode;
        }

        var trimmed = assayCode.Trim();
        var parts = trimmed.Split('^');

        // ASTM O/R Universal Test ID commonly uses: ^^^Analyte^Method
        // Prefer the analyte slot (index 3) so values like "^^^Cl-^M" map to "Cl-".
        if (parts.Length > 3 && !string.IsNullOrWhiteSpace(parts[3]))
        {
            return parts[3].Trim();
        }

        // Fallback: first non-empty component.
        foreach (var part in parts)
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                return part.Trim();
            }
        }

        return trimmed;
    }
}
