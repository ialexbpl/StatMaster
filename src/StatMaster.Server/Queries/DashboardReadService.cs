using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StatMaster.Server.Contracts;

namespace StatMaster.Server.Queries;

public sealed class DashboardReadService
{
    private readonly IDbContextFactory<StatMasterDbContext> _dbFactory;

    public DashboardReadService(IDbContextFactory<StatMasterDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task<IReadOnlyList<AgentSummaryDto>> GetAgentsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var targets = await db.AgentTargets
            .AsNoTracking()
            .ToListAsync(ct);

        var latestByAgent = await db.MetricSamples
            .AsNoTracking()
            .GroupBy(x => x.AgentId)
            .Select(g => new { AgentId = g.Key, LastId = g.Max(x => x.Id) })
            .ToListAsync(ct);

        var latestIds = latestByAgent.Select(x => x.LastId).ToList();
        var latestSamples = latestIds.Count == 0
            ? new List<MetricSampleModel>()
            : await db.MetricSamples
                .AsNoTracking()
                .Where(x => latestIds.Contains(x.Id))
                .ToListAsync(ct);

        var lastSeenMap = latestSamples.ToDictionary(x => x.AgentId, x => x.CapturedAtUtc);
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2));
        var onlineThreshold = now - OnlineWindow;

        var targetMap = targets.ToDictionary(t => t.AgentId, StringComparer.OrdinalIgnoreCase);
        var observedAgentIds = latestByAgent.Select(x => x.AgentId);
        var allAgentIds = targetMap.Keys
            .Concat(observedAgentIds)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x)
            .ToList();

        var result = new List<AgentSummaryDto>(allAgentIds.Count);

        foreach (var agentId in allAgentIds)
        {
            targetMap.TryGetValue(agentId, out var target);
            lastSeenMap.TryGetValue(agentId, out var lastSeen);

            result.Add(new AgentSummaryDto
            {
                AgentId = agentId,
                DisplayName = target?.DisplayName,
                HostOrIp = target?.HostOrIp,
                Enabled = target?.Enabled ?? true,
                LastSeen = lastSeen,
                Online = lastSeen >= onlineThreshold
            });
        }

        return result;
    }

    public async Task<AgentSummaryDto?> GetAgentByIdAsync(
        string agentId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
            return null;

        var agents = await GetAgentsAsync(ct);
        return agents.FirstOrDefault(
            x => string.Equals(x.AgentId, agentId, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<bool> AgentExistsAsync(string agentId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
            return false;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        bool existsInTargets = await db.AgentTargets
            .AsNoTracking()
            .AnyAsync(x => x.AgentId == agentId, ct);
        if (existsInTargets)
            return true;

        return await db.MetricSamples
            .AsNoTracking()
            .AnyAsync(x => x.AgentId == agentId, ct);
    }

    public async Task<IReadOnlyList<LatestMetricDto>> GetLatestMetricsAsync(
        string agentId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var rows = await db.MetricSamples
            .AsNoTracking()
            .Where(x => x.AgentId == agentId)
            .OrderByDescending(x => x.Id)
            .Take(5000)
            .ToListAsync(ct);

        return rows
            .GroupBy(x => x.MetricKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.MetricKey)
            .Select(x => new LatestMetricDto
            {
                AgentId = x.AgentId,
                MetricKey = x.MetricKey,
                RawResponse = x.RawResponse,
                ValueText = x.ValueText,
                ErrorText = x.ErrorText,
                IsError = x.IsError,
                CapturedAt = x.CapturedAtUtc
            })
            .ToList();
    }

    public async Task<IReadOnlyList<MetricPointDto>> GetMetricHistoryAsync(
        string agentId,
        string key,
        int minutes = 60,
        int limit = 1000,
        CancellationToken ct = default)
    {
        minutes = Math.Clamp(minutes, 1, MaxHistoryMinutes);
        limit = Math.Clamp(limit, 1, MaxHistoryPoints);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var to = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2));
        var from = to.AddMinutes(-minutes);
        var bucketWidth = TimeSpan.FromTicks(Math.Max(1, (to - from).Ticks / limit));

        var buckets = new HistoryBucket?[limit];
        var rawPoints = new List<MetricPointDto>();

        // SQLite cannot filter/sort DateTimeOffset in SQL, so rows are streamed newest-first by Id
        // and the stream stops at the first sample older than the range start.
        var rows = db.MetricSamples
            .AsNoTracking()
            .Where(x => x.AgentId == agentId)
            .Where(x => x.MetricKey == key)
            .OrderByDescending(x => x.Id)
            .Select(x => new MetricPointDto
            {
                CapturedAt = x.CapturedAtUtc,
                ValueText = x.ValueText,
                IsError = x.IsError,
                RawResponse = x.RawResponse
            })
            .AsAsyncEnumerable();

        await foreach (var point in rows.WithCancellation(ct))
        {
            if (point.CapturedAt < from)
                break;

            int index = (int)Math.Clamp((point.CapturedAt - from).Ticks / bucketWidth.Ticks, 0, limit - 1);
            (buckets[index] ??= new HistoryBucket()).Add(point);

            if (rawPoints is not null)
            {
                rawPoints.Add(point);
                if (rawPoints.Count > limit)
                    rawPoints = null;
            }
        }

        if (rawPoints is not null)
        {
            rawPoints.Reverse();
            return rawPoints;
        }

        return buckets
            .Where(b => b is not null)
            .Select(b => b!.ToPoint())
            .ToList();
    }

    public async Task<ActivityTimelineDto> GetActivityTimelineAsync(
        string agentId,
        int minutes,
        CancellationToken ct = default)
    {
        minutes = Math.Clamp(minutes, 1, MaxHistoryMinutes);

        var to = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2));
        var from = to.AddMinutes(-minutes);

        // A segment is never shorter than the online window, so an online agent always lands a sample in it.
        int segmentCount = (int)Math.Clamp(minutes / OnlineWindow.TotalMinutes, 1, MaxTimelineSegments);
        var segmentWidth = TimeSpan.FromTicks((to - from).Ticks / segmentCount);

        var samples = new int[segmentCount];
        var errors = new int[segmentCount];
        DateTimeOffset? earliest = null;
        bool reachedOlderSample = false;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var rows = db.MetricSamples
            .AsNoTracking()
            .Where(x => x.AgentId == agentId)
            .OrderByDescending(x => x.Id)
            .Select(x => new { x.CapturedAtUtc, x.IsError })
            .AsAsyncEnumerable();

        await foreach (var row in rows.WithCancellation(ct))
        {
            if (row.CapturedAtUtc < from)
            {
                reachedOlderSample = true;
                break;
            }

            int index = (int)Math.Clamp((row.CapturedAtUtc - from).Ticks / segmentWidth.Ticks, 0, segmentCount - 1);
            samples[index]++;
            if (row.IsError)
                errors[index]++;
            earliest = row.CapturedAtUtc;
        }

        var segments = new List<ActivitySegmentDto>(segmentCount);
        for (int i = 0; i < segmentCount; i++)
        {
            var start = from + segmentWidth * i;
            var end = start + segmentWidth;
            bool hasData = reachedOlderSample || (earliest.HasValue && end > earliest.Value);

            segments.Add(new ActivitySegmentDto
            {
                Start = start,
                End = end,
                SampleCount = samples[i],
                ErrorCount = errors[i],
                HasData = hasData
            });
        }

        var withData = segments.Where(s => s.HasData).ToList();
        double? availability = withData.Count == 0
            ? null
            : withData.Count(s => s.Online) * 100d / withData.Count;

        return new ActivityTimelineDto
        {
            Segments = segments,
            AvailabilityPercent = availability,
            TotalSamples = samples.Sum(),
            TotalErrors = errors.Sum()
        };
    }

    private const int MaxHistoryMinutes = 30 * 24 * 60;
    private const int MaxHistoryPoints = 5000;
    private const int MaxTimelineSegments = 120;
    private static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(2);

    // Aggregates samples of one time bucket: numeric values are averaged,
    // non-numeric values (e.g. uptime text) fall back to the newest sample.
    private sealed class HistoryBucket
    {
        private MetricPointDto? _newest;
        private double _sum;
        private int _okCount;
        private bool _allNumeric = true;

        public void Add(MetricPointDto point)
        {
            _newest ??= point;

            if (point.IsError)
                return;

            _okCount++;
            if (double.TryParse(point.ValueText, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                _sum += value;
            else
                _allNumeric = false;
        }

        public MetricPointDto ToPoint()
        {
            var newest = _newest!;
            if (_okCount == 0 || !_allNumeric)
                return newest;

            string average = (_sum / _okCount).ToString("0.##", CultureInfo.InvariantCulture);
            return new MetricPointDto
            {
                CapturedAt = newest.CapturedAt,
                ValueText = average,
                IsError = false,
                RawResponse = $"OK|{average}"
            };
        }
    }

    public async Task<bool> DeleteAgentDataAsync(string agentId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
            return false;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        int deletedSamples = await db.MetricSamples
            .Where(x => x.AgentId == agentId)
            .ExecuteDeleteAsync(ct);

        int deletedTargets = await db.AgentTargets
            .Where(x => x.AgentId == agentId)
            .ExecuteDeleteAsync(ct);

        return deletedSamples > 0 || deletedTargets > 0;
    }

    public async Task<IReadOnlyList<CustomMetricSettingDto>> GetCustomMetricSettingsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var rows = await db.MetricDefinitions
            .AsNoTracking()
            .Where(x => x.Source == "script")
            .Where(x => x.Key != "custom.os.version")
            .ToListAsync(ct);

        return rows
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.UpdatedAtUtc).First())
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(x => new CustomMetricSettingDto
            {
                Key = x.Key,
                Description = x.Description,
                Enabled = x.Enabled,
                IntervalSeconds = x.IntervalSeconds
            })
            .ToList();
    }

    public async Task SaveCustomMetricSettingsAsync(
        IReadOnlyList<CustomMetricSettingDto> updates,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var rows = await db.MetricDefinitions
            .Where(x => x.Source == "script")
            .ToListAsync(ct);

        var map = rows
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.UpdatedAtUtc).First())
            .ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var update in updates)
        {
            if (string.IsNullOrWhiteSpace(update.Key))
                continue;

            if (!map.TryGetValue(update.Key, out var row))
                continue;

            row.Enabled = update.Enabled;
            row.IntervalSeconds = Math.Clamp(update.IntervalSeconds, 5, 86400);
            row.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
    }
}
