namespace CodexLimits.Windows;

internal sealed record UsageWindow(double RemainingPercent, DateTimeOffset ResetsAt, int DurationMinutes)
{
    public DateTimeOffset StartsAt => ResetsAt.AddMinutes(-DurationMinutes);
}

internal sealed record LimitReading(string LimitId, string Name, UsageWindow Window);
internal sealed record TokenDay(DateTimeOffset Date, long Tokens);
internal sealed record UsageSnapshot(LimitReading MainLimit, IReadOnlyList<LimitReading> OtherLimits,
    IReadOnlyList<TokenDay> TokenHistory, int EmergencyResetCount, DateTimeOffset FetchedAt);
internal sealed record UsageSample(DateTimeOffset ObservedAt, double RemainingPercent, DateTimeOffset ResetsAt);

internal enum PaceStatus { SlowDown, OnTrack, RoomToUseMore }

internal sealed record Forecast(PaceStatus Status, double ExpectedRemainingAtReset,
    double SafetyRemainingAtReset, double HistoricalRemainingAtReset,
    double RecommendedPercentPerDay, double CurrentPercentPerDay,
    double HistoricalPercentPerDay, double SafetyPercentPerDay);
