namespace StatMaster.Server.UI.Shared;

public static class UiTime
{
    private static readonly TimeZoneInfo CetZone = ResolveCetZone();

    public static DateTimeOffset ToCet(DateTimeOffset value)
    {
        return TimeZoneInfo.ConvertTime(value, CetZone);
    }

    public static string Format(DateTimeOffset? value)
    {
        if (!value.HasValue)
            return "-";

        return Format(value.Value);
    }

    public static string Format(DateTimeOffset value)
    {
        var local = ToCet(value);
        var suffix = CetZone.IsDaylightSavingTime(local.DateTime) ? "CEST" : "CET";
        return $"{local:yyyy-MM-dd HH:mm:ss} {suffix}";
    }

    /// <summary>Chart axis / hover labels in CET/CEST using the given format string.</summary>
    public static string FormatChart(DateTimeOffset value, string format)
    {
        return ToCet(value).ToString(format);
    }

    private static TimeZoneInfo ResolveCetZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time");
        }
        catch
        {
            return TimeZoneInfo.Local;
        }
    }
}
