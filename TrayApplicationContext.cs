using System.Drawing.Drawing2D;

namespace CodexLimits.Windows;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon tray = new();
    private readonly DashboardForm dashboard = new();
    private readonly CodexClient client = new();
    private readonly UsageHistory history = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 10 * 60 * 1000 };
    private PaceStatus? previousStatus;

    public TrayApplicationContext(bool showDashboardOnLaunch = true)
    {
        tray.Text = "Codex Limits";
        tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? CreateIcon(null);
        tray.Visible = true;
        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add("Open", null, (_, _) => ShowDashboard());
        tray.ContextMenuStrip.Items.Add("Refresh", null, async (_, _) => await RefreshAsync());
        tray.ContextMenuStrip.Items.Add(new ToolStripSeparator());
        tray.ContextMenuStrip.Items.Add("Exit", null, (_, _) => Exit());
        tray.DoubleClick += (_, _) => ShowDashboard();
        dashboard.RefreshRequested += async (_, _) => await RefreshAsync();
        dashboard.FormClosing += (_, e) => { e.Cancel = true; dashboard.Hide(); };
        timer.Tick += async (_, _) => await RefreshAsync();
        timer.Start();
        if (showDashboardOnLaunch) ShowDashboard();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        dashboard.SetLoading();
        try
        {
            var snapshot = await client.FetchAsync(CancellationToken.None);
            var sample = new UsageSample(snapshot.FetchedAt, snapshot.MainLimit.Window.RemainingPercent, snapshot.MainLimit.Window.ResetsAt);
            history.Record(sample);
            var forecast = ForecastEngine.Evaluate(snapshot.MainLimit.Window, history.Load(), 3, DateTimeOffset.Now, previousStatus);
            previousStatus = forecast.Status;
            dashboard.SetData(snapshot, forecast);
            tray.Icon.Dispose();
            tray.Icon = CreateIcon((int)Math.Round(snapshot.MainLimit.Window.RemainingPercent));
            tray.Text = $"Codex Limits — {snapshot.MainLimit.Window.RemainingPercent:0}% remaining";
        }
        catch (Exception ex) { dashboard.SetError(ex.Message); tray.Text = "Codex Limits — refresh failed"; }
    }

    private void ShowDashboard() { dashboard.Show(); dashboard.Activate(); }
    private void Exit() { tray.Visible = false; tray.Dispose(); dashboard.Dispose(); ExitThread(); }

    private static Icon CreateIcon(int? percent)
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        graphics.Clear(Color.Transparent);
        using var brush = new SolidBrush(percent is < 15
            ? Color.FromArgb(198, 40, 40)
            : percent is < 35
                ? Color.FromArgb(225, 116, 0)
                : Color.FromArgb(28, 92, 210));
        using var path = new GraphicsPath();
        const int radius = 5;
        path.AddArc(0, 0, radius * 2, radius * 2, 180, 90);
        path.AddArc(32 - radius * 2, 0, radius * 2, radius * 2, 270, 90);
        path.AddArc(32 - radius * 2, 32 - radius * 2, radius * 2, radius * 2, 0, 90);
        path.AddArc(0, 32 - radius * 2, radius * 2, radius * 2, 90, 90);
        path.CloseFigure();
        graphics.FillPath(brush, path);
        if (percent.HasValue)
        {
            var text = Math.Clamp(percent.Value, 0, 100).ToString();
            var fontSize = text.Length switch { 1 => 25f, 2 => 21f, _ => 15f };
            using var font = new Font("Arial Narrow", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };
            graphics.DrawString(text, font, Brushes.White, new RectangleF(-1, -1, 34, 34), format);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }
}
