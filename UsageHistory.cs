using System.Text.Json;

namespace CodexLimits.Windows;

internal sealed class UsageHistory
{
    private readonly string directory = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Codex Limits", "history");
    private readonly JsonSerializerOptions options = new() { WriteIndented = true };

    public IReadOnlyList<UsageSample> Load()
    {
        Directory.CreateDirectory(directory);
        var cutoff = DateTimeOffset.Now.AddDays(-90);
        return Directory.EnumerateFiles(directory, "*.json")
            .SelectMany(file => { try { return JsonSerializer.Deserialize<List<UsageSample>>(File.ReadAllText(file)) ?? new List<UsageSample>(); } catch { return new List<UsageSample>(); } })
            .Where(x => x.ObservedAt >= cutoff && x.ObservedAt <= x.ResetsAt && x.RemainingPercent is >= 0 and <= 100)
            .Distinct().OrderBy(x => x.ObservedAt).ToList();
    }

    public void Record(UsageSample sample)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, $"{sample.ObservedAt.UtcDateTime:yyyy-MM-dd}.json");
        List<UsageSample> samples;
        try { samples = File.Exists(file) ? JsonSerializer.Deserialize<List<UsageSample>>(File.ReadAllText(file)) ?? new List<UsageSample>() : new List<UsageSample>(); }
        catch { samples = new List<UsageSample>(); }
        if (!samples.Contains(sample)) samples.Add(sample);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(samples.OrderBy(x => x.ObservedAt), options));
        File.Move(temp, file, true);
    }
}
