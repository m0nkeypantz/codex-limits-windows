using System.Diagnostics;
using System.Text.Json;

namespace CodexLimits.Windows;

internal sealed class CodexClient
{
    public async Task<UsageSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var executable = FindCodex() ?? throw new InvalidOperationException(
            "Codex CLI was not found. Install it, sign in, and make sure codex.exe is on PATH.");
        var start = CreateStartInfo(executable);
        start.UseShellExecute = false;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.CreateNoWindow = true;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Codex CLI.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await SendAsync(process, new { id = 1, method = "initialize", @params = new {
                clientInfo = new { name = "codex-limits-windows", title = "Codex Limits", version = "0.1.0" },
                capabilities = new { experimentalApi = true }
            }});
            while (!timeout.IsCancellationRequested)
            {
                var line = await process.StandardOutput.ReadLineAsync().WaitAsync(timeout.Token);
                if (line is null) break;
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (!root.TryGetProperty("id", out var idElement) || !idElement.TryGetInt32(out var id)) continue;
                if (root.TryGetProperty("error", out _)) throw new InvalidOperationException("Codex returned an app-server error.");
                if (id == 1)
                {
                    await SendAsync(process, new { method = "initialized" });
                    await SendAsync(process, new { id = 2, method = "account/rateLimits/read" });
                }
                else if (id == 2) return Decode(root.Clone(), DateTimeOffset.Now);
            }
            throw new TimeoutException("Codex took too long to respond.");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
        }
    }

    private static async Task SendAsync(Process process, object message)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message));
        await process.StandardInput.FlushAsync();
    }

    private static UsageSnapshot Decode(JsonElement ratesResponse, DateTimeOffset fetchedAt)
    {
        var result = ratesResponse.GetProperty("result");
        var snapshots = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (result.TryGetProperty("rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object)
            foreach (var item in byId.EnumerateObject()) snapshots[item.Name] = item.Value;
        if (!snapshots.ContainsKey("codex") && result.TryGetProperty("rateLimits", out var fallback)) snapshots["codex"] = fallback;
        if (!snapshots.TryGetValue("codex", out var mainSnapshot)) throw new InvalidOperationException("Codex did not return a usable limit.");

        var mainWindows = Windows(mainSnapshot).ToList();
        var mainWindow = mainWindows.OrderBy(x => x.RemainingPercent).FirstOrDefault()
            ?? throw new InvalidOperationException("Codex did not return a usable limit.");
        var others = mainWindows.Where(x => x != mainWindow)
            .Select(x => new LimitReading("codex", WindowName(x.DurationMinutes), x)).ToList();
        foreach (var pair in snapshots.Where(x => !x.Key.Equals("codex", StringComparison.OrdinalIgnoreCase)))
        {
            var window = Windows(pair.Value).OrderBy(x => x.RemainingPercent).FirstOrDefault();
            if (window is not null)
            {
                var name = pair.Value.TryGetProperty("limitName", out var n) ? n.GetString() : pair.Key;
                others.Add(new LimitReading(pair.Key, name ?? pair.Key, window));
            }
        }

        var tokens = new List<TokenDay>();
        var credits = result.TryGetProperty("rateLimitResetCredits", out var rc) &&
            rc.TryGetProperty("availableCount", out var count) ? count.GetInt32() : 0;
        return new UsageSnapshot(new LimitReading("codex", "Codex", mainWindow),
            others.OrderBy(x => x.Name).ToList(), tokens, credits, fetchedAt);
    }

    private static IEnumerable<UsageWindow> Windows(JsonElement snapshot)
    {
        foreach (var key in new[] { "primary", "secondary" })
        {
            if (!snapshot.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) continue;
            if (!value.TryGetProperty("usedPercent", out var used) ||
                !value.TryGetProperty("windowDurationMins", out var duration) || duration.ValueKind == JsonValueKind.Null ||
                !value.TryGetProperty("resetsAt", out var reset) || reset.ValueKind == JsonValueKind.Null) continue;
            yield return new UsageWindow(Math.Clamp(100 - used.GetDouble(), 0, 100),
                DateTimeOffset.FromUnixTimeSeconds(reset.GetInt64()), duration.GetInt32());
        }
    }

    private static string WindowName(int minutes) => minutes == 10080 ? "Weekly window" :
        minutes % 60 == 0 ? $"{minutes / 60}-hour window" : "Additional window";

    private static string? FindCodex()
    {
        var candidates = new List<string>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // Prefer the user-managed npm installation. The Microsoft Store app exposes an
        // execution-alias path that looks like codex.exe but rejects CreateProcess calls.
        candidates.Add(Path.Combine(appData, "npm", "codex.cmd"));
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        candidates.AddRange(path.Split(Path.PathSeparator)
            .Where(p => !p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            .Select(p => Path.Combine(p.Trim('"'), "codex.exe")));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static ProcessStartInfo CreateStartInfo(string executable)
    {
        // ProcessStartInfo cannot execute an npm .cmd shim directly when shell execution is
        // disabled for redirected stdio. Route only that known launcher through cmd.exe.
        if (Path.GetExtension(executable).Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            var commandInterpreter = Environment.GetEnvironmentVariable("COMSPEC") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            return new ProcessStartInfo(commandInterpreter,
                $"/d /s /c \"\"{executable}\" app-server\"");
        }
        return new ProcessStartInfo(executable, "app-server");
    }
}
