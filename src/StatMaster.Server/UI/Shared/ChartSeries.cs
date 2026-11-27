namespace StatMaster.Server.UI.Shared;

public sealed record ChartSeries(IReadOnlyList<DateTimeOffset> Times, IReadOnlyList<double> Values)
{
    public static readonly ChartSeries Empty = new(Array.Empty<DateTimeOffset>(), Array.Empty<double>());

    public int Count => Values.Count;
}

public sealed record ChartMarker(int Index, string Title);
