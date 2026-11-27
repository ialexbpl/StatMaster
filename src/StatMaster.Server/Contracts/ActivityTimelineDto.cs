namespace StatMaster.Server.Contracts;

public sealed class ActivityTimelineDto
{
    public IReadOnlyList<ActivitySegmentDto> Segments { get; init; } = Array.Empty<ActivitySegmentDto>();
    public double? AvailabilityPercent { get; init; }
    public int TotalSamples { get; init; }
    public int TotalErrors { get; init; }
}

public sealed class ActivitySegmentDto
{
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public int SampleCount { get; init; }
    public int ErrorCount { get; init; }

    // False when the segment lies before the first sample ever stored for the agent.
    public bool HasData { get; init; }
    public bool Online => SampleCount > 0;
}
