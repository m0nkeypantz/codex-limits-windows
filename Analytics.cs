using System.Text.Json;

namespace CodexLimits.Windows;

internal sealed record TokenUsageEvent(DateTimeOffset Timestamp, string SessionKey, string Model,
    string Effort, long InputTokens, long CachedInputTokens, long CacheWriteInputTokens, long OutputTokens,
    long ReasoningTokens, long ContextWindow);

internal sealed record TaskUsageEvent(DateTimeOffset Timestamp, string SessionKey,
    long DurationMilliseconds, long TimeToFirstTokenMilliseconds);

internal sealed record DailyUsage(DateTime Date, long InputTokens, long CachedTokens,
    long OutputTokens, long ReasoningTokens, double EstimatedCost);

internal sealed record UsageGroup(string Name, long Tokens, int Count, double EstimatedCost);

internal sealed record AnalyticsSnapshot(int Days, IReadOnlyList<DailyUsage> Daily, IReadOnlyList<DailyUsage> Hourly,
    IReadOnlyList<UsageGroup> Models, IReadOnlyList<UsageGroup> Efforts,
    long InputTokens, long CachedTokens, long OutputTokens, long ReasoningTokens,
    int Sessions, int Turns, double AverageDurationMinutes, double AverageTimeToFirstTokenSeconds,
    double EstimatedCost, double UncachedEquivalentCost, double CostCoverage, int PeakHour, string MostActiveDay)
{
    public long TotalTokens => InputTokens + OutputTokens;
    public double CacheHitRate => InputTokens > 0 ? (double)CachedTokens / InputTokens : 0;
}

internal static class ModelPricing
{
    private sealed record Price(double Input, double Cached, double Output);

    private static readonly (string Prefix, Price Price)[] Prices =
    {
        ("gpt-5.6-sol", new Price(5.00, .50, 30.00)),
        ("gpt-5.6-terra", new Price(2.50, .25, 15.00)),
        ("gpt-5.6-luna", new Price(1.00, .10, 6.00)),
        ("gpt-5.6", new Price(5.00, .50, 30.00)),
        ("gpt-5.4", new Price(2.50, .25, 15.00)),
        ("gpt-5.3-codex", new Price(1.75, .175, 14.00)),
        ("gpt-5.2-codex", new Price(1.75, .175, 14.00)),
        ("gpt-5-codex", new Price(1.25, .125, 10.00)),
        ("codex-mini-latest", new Price(1.50, .375, 6.00))
    };

    public static double? Estimate(TokenUsageEvent usage)
    {
        var match = Prices.FirstOrDefault(item =>
            usage.Model.StartsWith(item.Prefix, StringComparison.OrdinalIgnoreCase));
        if (match.Price is null) return null;
        var uncached = Math.Max(0, usage.InputTokens - usage.CachedInputTokens - usage.CacheWriteInputTokens);
        return (uncached * match.Price.Input + usage.CachedInputTokens * match.Price.Cached +
                usage.CacheWriteInputTokens * match.Price.Input * 1.25 +
                usage.OutputTokens * match.Price.Output) / 1_000_000d;
    }

    public static double? EstimateWithoutCaching(TokenUsageEvent usage)
    {
        var match = Prices.FirstOrDefault(item =>
            usage.Model.StartsWith(item.Prefix, StringComparison.OrdinalIgnoreCase));
        if (match.Price is null) return null;
        return (usage.InputTokens * match.Price.Input + usage.OutputTokens * match.Price.Output) / 1_000_000d;
    }
}

internal sealed class AnalyticsService
{
    private sealed class AnalyticsCache
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, CachedSession> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class CachedSession
    {
        public long Length { get; set; }
        public DateTime LastWriteUtc { get; set; }
        public List<TokenUsageEvent> Tokens { get; set; } = new();
        public List<TaskUsageEvent> Tasks { get; set; } = new();
    }

    private readonly string sessionsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions");
    private readonly string cachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Codex Limits", "analytics-cache.json");
    private readonly JsonSerializerOptions jsonOptions = new() { WriteIndented = false };

    public async Task<AnalyticsSnapshot> LoadAsync(int days, CancellationToken cancellationToken = default)
    {
        return await Task.Run(() => Load(days, cancellationToken), cancellationToken);
    }

    private AnalyticsSnapshot Load(int days, CancellationToken cancellationToken)
    {
        var cache = ReadCache();
        if (Directory.Exists(sessionsDirectory))
        {
            var files = Directory.EnumerateFiles(sessionsDirectory, "*.jsonl", SearchOption.AllDirectories).ToList();
            var active = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            foreach (var stale in cache.Files.Keys.Where(path => !active.Contains(path)).ToList()) cache.Files.Remove(stale);
            foreach (var path in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                if (!cache.Files.TryGetValue(path, out var cached) || cached.Length != info.Length ||
                    cached.LastWriteUtc != info.LastWriteTimeUtc)
                    cache.Files[path] = ParseSession(path, info, cancellationToken);
            }
            WriteCache(cache);
        }

        var cutoff = DateTimeOffset.Now.AddDays(-days);
        var tokens = cache.Files.Values.SelectMany(file => file.Tokens)
            .Where(item => item.Timestamp >= cutoff).OrderBy(item => item.Timestamp).ToList();
        var tasks = cache.Files.Values.SelectMany(file => file.Tasks)
            .Where(item => item.Timestamp >= cutoff).ToList();
        var costs = tokens.Select(item => (Event: item, Cost: ModelPricing.Estimate(item))).ToList();
        var totalTokens = tokens.Sum(item => item.InputTokens + item.OutputTokens);
        var pricedTokens = costs.Where(item => item.Cost.HasValue)
            .Sum(item => item.Event.InputTokens + item.Event.OutputTokens);

        var startDate = DateTime.Today.AddDays(-(days - 1));
        var daily = Enumerable.Range(0, days).Select(offset => startDate.AddDays(offset)).Select(date =>
        {
            var items = tokens.Where(item => item.Timestamp.LocalDateTime.Date == date).ToList();
            return new DailyUsage(date, items.Sum(x => x.InputTokens), items.Sum(x => x.CachedInputTokens),
                items.Sum(x => x.OutputTokens), items.Sum(x => x.ReasoningTokens),
                items.Sum(x => ModelPricing.Estimate(x) ?? 0));
        }).ToList();
        var currentHour = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day,
            DateTime.Now.Hour, 0, 0, DateTimeKind.Local);
        var firstHour = currentHour.AddHours(-23);
        var hourly = Enumerable.Range(0, 24).Select(offset => firstHour.AddHours(offset)).Select(hour =>
        {
            var next = hour.AddHours(1);
            var items = tokens.Where(item => item.Timestamp.LocalDateTime >= hour &&
                item.Timestamp.LocalDateTime < next).ToList();
            return new DailyUsage(hour, items.Sum(x => x.InputTokens), items.Sum(x => x.CachedInputTokens),
                items.Sum(x => x.OutputTokens), items.Sum(x => x.ReasoningTokens),
                items.Sum(x => ModelPricing.Estimate(x) ?? 0));
        }).ToList();

        var models = tokens.GroupBy(item => FriendlyModel(item.Model)).Select(group => new UsageGroup(group.Key,
            group.Sum(x => x.InputTokens + x.OutputTokens), group.Count(),
            group.Sum(x => ModelPricing.Estimate(x) ?? 0))).OrderByDescending(x => x.Tokens).ToList();
        var efforts = tokens.GroupBy(item => string.IsNullOrWhiteSpace(item.Effort) ? "Unspecified" : Title(group: item.Effort))
            .Select(group => new UsageGroup(group.Key, group.Sum(x => x.InputTokens + x.OutputTokens),
                group.Count(), group.Sum(x => ModelPricing.Estimate(x) ?? 0)))
            .OrderByDescending(x => x.Tokens).ToList();
        var peakHour = tokens.GroupBy(item => item.Timestamp.LocalDateTime.Hour)
            .OrderByDescending(group => group.Sum(x => x.InputTokens + x.OutputTokens)).Select(group => group.Key)
            .FirstOrDefault();
        var activeDay = daily.OrderByDescending(day => day.InputTokens + day.OutputTokens).FirstOrDefault();
        return new AnalyticsSnapshot(days, daily, hourly, models, efforts,
            tokens.Sum(x => x.InputTokens), tokens.Sum(x => x.CachedInputTokens),
            tokens.Sum(x => x.OutputTokens), tokens.Sum(x => x.ReasoningTokens),
            tokens.Select(x => x.SessionKey).Distinct().Count(), tasks.Count,
            tasks.Count > 0 ? tasks.Average(x => x.DurationMilliseconds) / 60_000d : 0,
            tasks.Count > 0 ? tasks.Average(x => x.TimeToFirstTokenMilliseconds) / 1_000d : 0,
            costs.Sum(item => item.Cost ?? 0), tokens.Sum(item => ModelPricing.EstimateWithoutCaching(item) ?? 0),
            totalTokens > 0 ? (double)pricedTokens / totalTokens : 0,
            peakHour, activeDay is null || activeDay.InputTokens + activeDay.OutputTokens == 0
                ? "No activity" : activeDay.Date.ToString("ddd, MMM d"));
    }

    private CachedSession ParseSession(string path, FileInfo info, CancellationToken cancellationToken)
    {
        var result = new CachedSession { Length = info.Length, LastWriteUtc = info.LastWriteTimeUtc };
        var sessionKey = Path.GetFileNameWithoutExtension(path);
        var model = "unknown";
        var effort = "unspecified";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (!root.TryGetProperty("type", out var outerType) ||
                    !root.TryGetProperty("payload", out var payload)) continue;
                var type = outerType.GetString();
                if (type == "turn_context")
                {
                    if (payload.TryGetProperty("model", out var modelValue)) model = modelValue.GetString() ?? model;
                    if (payload.TryGetProperty("effort", out var effortValue)) effort = effortValue.GetString() ?? effort;
                    continue;
                }
                if (!TryTimestamp(root, out var timestamp) || !payload.TryGetProperty("type", out var payloadType)) continue;
                var eventType = payloadType.GetString();
                if (type == "event_msg" && eventType == "token_count" &&
                    payload.TryGetProperty("info", out var usageInfo) && usageInfo.ValueKind == JsonValueKind.Object &&
                    usageInfo.TryGetProperty("last_token_usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    result.Tokens.Add(new TokenUsageEvent(timestamp, sessionKey, model, effort,
                        ReadLong(usage, "input_tokens"), ReadLong(usage, "cached_input_tokens"),
                        ReadLong(usage, "cache_write_input_tokens"),
                        ReadLong(usage, "output_tokens"), ReadLong(usage, "reasoning_output_tokens"),
                        ReadLong(usageInfo, "model_context_window")));
                }
                else if (type == "event_msg" && eventType == "task_complete")
                {
                    result.Tasks.Add(new TaskUsageEvent(timestamp, sessionKey,
                        ReadLong(payload, "duration_ms"), ReadLong(payload, "time_to_first_token_ms")));
                }
            }
            catch (JsonException) { }
            catch (IOException) { break; }
        }
        return result;
    }

    private AnalyticsCache ReadCache()
    {
        try
        {
            if (File.Exists(cachePath))
                return JsonSerializer.Deserialize<AnalyticsCache>(File.ReadAllText(cachePath)) ?? new AnalyticsCache();
        }
        catch { }
        return new AnalyticsCache();
    }

    private void WriteCache(AnalyticsCache cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temporary = cachePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(cache, jsonOptions));
            File.Move(temporary, cachePath, true);
        }
        catch { }
    }

    private static long ReadLong(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.TryGetInt64(out var result) ? result : 0;
    private static bool TryTimestamp(JsonElement root, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return root.TryGetProperty("timestamp", out var value) && DateTimeOffset.TryParse(value.GetString(), out timestamp);
    }
    private static string FriendlyModel(string model) => string.IsNullOrWhiteSpace(model) ? "Unknown" : model
        .Replace("gpt-", "GPT-", StringComparison.OrdinalIgnoreCase)
        .Replace("-codex", " Codex", StringComparison.OrdinalIgnoreCase)
        .Replace("-spark", " Spark", StringComparison.OrdinalIgnoreCase);
    private static string Title(string group) => group.Length == 0 ? group : char.ToUpperInvariant(group[0]) + group[1..];
}
