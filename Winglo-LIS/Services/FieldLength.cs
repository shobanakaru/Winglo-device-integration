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

        var parts = assayCode.Split('^', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? assayCode.Trim() : parts[^1];
    }
}
