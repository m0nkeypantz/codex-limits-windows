namespace CodexLimits.Windows;

internal static class ForecastEngine
{
    public static Forecast Evaluate(UsageWindow window, IReadOnlyList<UsageSample> samples,
        double safetyBuffer, DateTimeOffset now, PaceStatus? previousStatus = null)
    {
        var daysLeft = Math.Max((window.ResetsAt - now).TotalDays, 0);
        var current = samples.Where(x => x.ResetsAt == window.ResetsAt && x.ObservedAt <= now)
            .OrderBy(x => x.ObservedAt).ToList();
        var elapsedDays = Math.Max((now - window.StartsAt).TotalDays, 1d / 24);
        var windowRate = Math.Max((100 - window.RemainingPercent) / elapsedDays, 0);
        var recentRate = current.Count > 1
            ? Math.Max((current[0].RemainingPercent - current[^1].RemainingPercent) /
                (current[^1].ObservedAt - current[0].ObservedAt).TotalDays, 0) : windowRate;
        var currentRate = current.Count > 1 ? .7 * recentRate + .3 * windowRate : windowRate;
        var historicalRates = samples.Where(x => x.ResetsAt != window.ResetsAt).GroupBy(x => x.ResetsAt)
            .Select(g => g.OrderBy(x => x.ObservedAt).ToList()).Where(g => g.Count > 1)
            .Select(g => Math.Max((g[0].RemainingPercent - g[^1].RemainingPercent) /
                (g[^1].ObservedAt - g[0].ObservedAt).TotalDays, 0)).ToList();
        var historicalRate = historicalRates.Count > 0 ? historicalRates.Average() : currentRate;
        var expectedRate = .75 * currentRate + .25 * historicalRate;
        var safetyRate = Math.Max(currentRate, historicalRate) * 1.2;
        var expected = Math.Max(window.RemainingPercent - expectedRate * daysLeft, 0);
        var safety = Math.Max(window.RemainingPercent - safetyRate * daysLeft, 0);
        var historical = Math.Max(window.RemainingPercent - historicalRate * daysLeft, 0);
        var recommended = daysLeft > 0 ? Math.Max(window.RemainingPercent - safetyBuffer, 0) / daysLeft : 0;
        var status = safety < safetyBuffer || previousStatus == PaceStatus.SlowDown && safety < safetyBuffer + 1
            ? PaceStatus.SlowDown : expected > 8 || previousStatus == PaceStatus.RoomToUseMore && expected > 7
                ? PaceStatus.RoomToUseMore : PaceStatus.OnTrack;
        return new Forecast(status, expected, safety, historical, recommended, expectedRate, historicalRate, safetyRate);
    }
}
