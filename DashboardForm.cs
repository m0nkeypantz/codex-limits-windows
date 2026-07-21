using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;

namespace CodexLimits.Windows;

internal sealed class DashboardForm : Form
{
    private readonly DashboardCanvas canvas = new() { Dock = DockStyle.Fill };
    private readonly AnalyticsService analyticsService = new();
    private CancellationTokenSource? analyticsCancellation;
    public event EventHandler? RefreshRequested;

    public DashboardForm()
    {
        Text = "Codex Limits";
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(600, 816);
        MinimumSize = new Size(540, 734);
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(10, 20, 34);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Controls.Add(canvas);
        canvas.RefreshRequested += (_, _) =>
        {
            RefreshRequested?.Invoke(this, EventArgs.Empty);
            if (canvas.IsAnalyticsVisible) _ = LoadAnalyticsAsync(canvas.AnalyticsDays);
        };
        canvas.MinimizeRequested += (_, _) => WindowState = FormWindowState.Minimized;
        canvas.CloseRequested += (_, _) => Close();
        canvas.DragRequested += (_, _) => BeginWindowDrag();
        canvas.AnalyticsRequested += days => _ = LoadAnalyticsAsync(days);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var screen = Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position);
        var workArea = screen.WorkingArea;
        var margin = Math.Max(12, (int)Math.Round(18 * DeviceDpi / 96d));
        Location = new Point(
            Math.Max(workArea.Left, workArea.Right - Width - margin),
            Math.Max(workArea.Top, workArea.Bottom - Height - margin));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var corner = 2;
        DwmSetWindowAttribute(Handle, 33, ref corner, sizeof(int));
        var backdrop = 3;
        DwmSetWindowAttribute(Handle, 38, ref backdrop, sizeof(int));
    }

    protected override void WndProc(ref Message message)
    {
        const int wmNcHitTest = 0x84;
        if (message.Msg == wmNcHitTest)
        {
            base.WndProc(ref message);
            if ((int)message.Result == 1)
            {
                var value = message.LParam.ToInt64();
                var point = PointToClient(new Point((short)(value & 0xffff), (short)((value >> 16) & 0xffff)));
                const int edge = 7;
                if (point.X < edge && point.Y < edge) { message.Result = (IntPtr)13; return; }
                if (point.X > ClientSize.Width - edge && point.Y < edge) { message.Result = (IntPtr)14; return; }
                if (point.X < edge && point.Y > ClientSize.Height - edge) { message.Result = (IntPtr)16; return; }
                if (point.X > ClientSize.Width - edge && point.Y > ClientSize.Height - edge) { message.Result = (IntPtr)17; return; }
                if (point.X < edge) { message.Result = (IntPtr)10; return; }
                if (point.X > ClientSize.Width - edge) { message.Result = (IntPtr)11; return; }
                if (point.Y < edge) { message.Result = (IntPtr)12; return; }
                if (point.Y > ClientSize.Height - edge) { message.Result = (IntPtr)15; return; }
                if (point.Y < 62 && !canvas.IsWindowControlPoint(point)) { message.Result = (IntPtr)2; return; }
            }
            return;
        }
        base.WndProc(ref message);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    private void BeginWindowDrag()
    {
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    public void SetLoading() => canvas.SetLoading();
    public void SetError(string message) => canvas.SetError(message);
    public void SetData(UsageSnapshot snapshot, Forecast forecast) => canvas.SetData(snapshot, forecast);

    private async Task LoadAnalyticsAsync(int days)
    {
        analyticsCancellation?.Cancel();
        analyticsCancellation?.Dispose();
        analyticsCancellation = new CancellationTokenSource();
        canvas.SetAnalyticsLoading(days);
        try
        {
            var data = await analyticsService.LoadAsync(days, analyticsCancellation.Token);
            if (!IsDisposed) canvas.SetAnalytics(data);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!IsDisposed) canvas.SetAnalyticsError(exception.Message);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { analyticsCancellation?.Cancel(); analyticsCancellation?.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class DashboardCanvas : Control
{
    private enum ViewMode { Overview, Analytics }
    private static readonly Color Background = Color.FromArgb(10, 20, 34);
    private static readonly Color Surface = Color.FromArgb(19, 34, 53);
    private static readonly Color SurfaceRaised = Color.FromArgb(23, 41, 63);
    private static readonly Color Border = Color.FromArgb(43, 65, 91);
    private static readonly Color Primary = Color.FromArgb(47, 124, 246);
    private static readonly Color TextPrimary = Color.FromArgb(243, 247, 253);
    private static readonly Color TextSecondary = Color.FromArgb(157, 178, 207);
    private static readonly Color Success = Color.FromArgb(67, 211, 126);
    private static readonly Color Warning = Color.FromArgb(244, 177, 66);
    private static readonly Color Danger = Color.FromArgb(244, 92, 92);
    private static readonly Image? BrandIcon = LoadBrandIcon();
    private UsageSnapshot? snapshot;
    private Forecast? forecast;
    private string? error;
    private bool loading = true;
    private RectangleF refreshBounds;
    private RectangleF minimizeBounds;
    private RectangleF closeBounds;
    private bool refreshHover;
    private bool minimizeHover;
    private bool closeHover;
    private ViewMode viewMode;
    private AnalyticsSnapshot? analytics;
    private string? analyticsError;
    private bool analyticsLoading;
    private int analyticsDays = 30;
    private RectangleF overviewTabBounds;
    private RectangleF analyticsTabBounds;
    private readonly Dictionary<int, RectangleF> rangeBounds = new();
    private int hoverRange;
    private ViewMode? hoverTab;
    public event EventHandler? RefreshRequested;
    public event EventHandler? MinimizeRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler? DragRequested;
    public event Action<int>? AnalyticsRequested;
    public bool IsAnalyticsVisible => viewMode == ViewMode.Analytics;
    public int AnalyticsDays => analyticsDays;

    public DashboardCanvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void SetLoading() { loading = true; error = null; Invalidate(); }
    public void SetError(string message) { loading = false; error = message; Invalidate(); }
    public void SetData(UsageSnapshot value, Forecast pace)
    { snapshot = value; forecast = pace; loading = false; error = null; Invalidate(); }
    public void SetAnalyticsLoading(int days)
    { analyticsDays = days; analyticsLoading = true; analyticsError = null; Invalidate(); }
    public void SetAnalytics(AnalyticsSnapshot value)
    { analytics = value; analyticsDays = value.Days; analyticsLoading = false; analyticsError = null; Invalidate(); }
    public void SetAnalyticsError(string message)
    { analyticsLoading = false; analyticsError = message; Invalidate(); }

    public bool IsWindowControlPoint(Point point) => minimizeBounds.Contains(point) || closeBounds.Contains(point);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var refresh = refreshBounds.Contains(e.Location);
        var minimize = minimizeBounds.Contains(e.Location);
        var close = closeBounds.Contains(e.Location);
        var tab = overviewTabBounds.Contains(e.Location) ? ViewMode.Overview :
            analyticsTabBounds.Contains(e.Location) ? ViewMode.Analytics : (ViewMode?)null;
        var range = rangeBounds.FirstOrDefault(item => item.Value.Contains(e.Location)).Key;
        if (refresh != refreshHover || minimize != minimizeHover || close != closeHover ||
            tab != hoverTab || range != hoverRange)
        {
            refreshHover = refresh; minimizeHover = minimize; closeHover = close;
            hoverTab = tab; hoverRange = range;
            Cursor = refresh || minimize || close || tab.HasValue || range > 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Y < 62 &&
            !minimizeBounds.Contains(e.Location) && !closeBounds.Contains(e.Location))
            DragRequested?.Invoke(this, EventArgs.Empty);
        base.OnMouseDown(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    { refreshHover = minimizeHover = closeHover = false; hoverTab = null; hoverRange = 0; Cursor = Cursors.Default; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && refreshBounds.Contains(e.Location) && !loading)
            RefreshRequested?.Invoke(this, EventArgs.Empty);
        else if (e.Button == MouseButtons.Left && minimizeBounds.Contains(e.Location))
            MinimizeRequested?.Invoke(this, EventArgs.Empty);
        else if (e.Button == MouseButtons.Left && closeBounds.Contains(e.Location))
            CloseRequested?.Invoke(this, EventArgs.Empty);
        else if (e.Button == MouseButtons.Left && overviewTabBounds.Contains(e.Location))
        { viewMode = ViewMode.Overview; Invalidate(); }
        else if (e.Button == MouseButtons.Left && analyticsTabBounds.Contains(e.Location))
        {
            viewMode = ViewMode.Analytics;
            Invalidate();
            if (analytics is null) AnalyticsRequested?.Invoke(analyticsDays);
        }
        else if (e.Button == MouseButtons.Left)
        {
            var range = rangeBounds.FirstOrDefault(item => item.Value.Contains(e.Location)).Key;
            if (range > 0 && range != analyticsDays) AnalyticsRequested?.Invoke(range);
        }
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var background = new LinearGradientBrush(ClientRectangle,
                   Color.FromArgb(13, 29, 48), Color.FromArgb(6, 14, 26), 90f))
            g.FillRectangle(background, ClientRectangle);
        using (var glow = new PathGradientBrush(new[]
               { new PointF(ClientSize.Width * .15f, 0), new PointF(ClientSize.Width * .9f, 0),
                 new PointF(ClientSize.Width, ClientSize.Height * .55f), new PointF(0, ClientSize.Height * .45f) }))
        {
            glow.CenterPoint = new PointF(ClientSize.Width * .18f, ClientSize.Height * .08f);
            glow.CenterColor = Color.FromArgb(42, 48, 121, 214);
            glow.SurroundColors = new[] { Color.Transparent, Color.Transparent, Color.Transparent, Color.Transparent };
            g.FillRectangle(glow, ClientRectangle);
        }
        // ClientSize is already DPI-scaled by WinForms. Scale the custom canvas only
        // when the user actually resizes the window, otherwise high-DPI systems get
        // scaled twice and the lower cards collide with the footer.
        var s = Math.Min(ClientSize.Width / 500f, ClientSize.Height / 680f);
        var pad = 28f * s;
        var width = ClientSize.Width - pad * 2;
        DrawHeader(g, pad, 24 * s, width, s);
        DrawNavigation(g, pad, 57 * s, width, s);
        if (viewMode == ViewMode.Analytics)
        {
            DrawAnalytics(g, pad, 98 * s, width, s);
            DrawFooter(g, pad, ClientSize.Height - 64 * s, width, s);
            return;
        }
        if (snapshot is null || forecast is null)
        {
            DrawEmptyState(g, pad, 118 * s, width, s);
            DrawFooter(g, pad, ClientSize.Height - 64 * s, width, s);
            return;
        }
        var heroTop = 88f * s;
        DrawHero(g, pad, heroTop, width, 190 * s, s);
        var metricsTop = heroTop + 206 * s;
        DrawMetrics(g, pad, metricsTop, width, 104 * s, s);
        var limitsTop = metricsTop + 132 * s;
        DrawLimits(g, pad, limitsTop, width, ClientSize.Height - limitsTop - 82 * s, s);
        DrawFooter(g, pad, ClientSize.Height - 64 * s, width, s);
    }

    private void DrawNavigation(Graphics g, float x, float y, float width, float s)
    {
        using var font = FontOf(9 * s, FontStyle.Bold);
        overviewTabBounds = new RectangleF(x, y, 88 * s, 28 * s);
        analyticsTabBounds = new RectangleF(x + 94 * s, y, 92 * s, 28 * s);
        DrawTab(g, overviewTabBounds, "Overview", viewMode == ViewMode.Overview, hoverTab == ViewMode.Overview, font, s);
        DrawTab(g, analyticsTabBounds, "Analytics", viewMode == ViewMode.Analytics, hoverTab == ViewMode.Analytics, font, s);
        rangeBounds.Clear();
        if (viewMode != ViewMode.Analytics) return;
        var rangeX = x + width - 168 * s;
        foreach (var days in new[] { 1, 7, 30, 90 })
        {
            var bounds = new RectangleF(rangeX, y + 1 * s, 38 * s, 26 * s);
            rangeBounds[days] = bounds;
            var active = analyticsDays == days;
            if (active || hoverRange == days) Card(g, bounds, 13 * s,
                active ? Color.FromArgb(85, Primary) : Color.FromArgb(34, 255, 255, 255));
            CenterText(g, days == 1 ? "24h" : $"{days}d", font, active ? Color.White : TextSecondary, bounds);
            rangeX += 42 * s;
        }
    }

    private static void DrawTab(Graphics g, RectangleF bounds, string text, bool active, bool hover, Font font, float s)
    {
        if (active || hover) Card(g, bounds, 14 * s,
            active ? Color.FromArgb(70, Primary) : Color.FromArgb(28, 255, 255, 255));
        CenterText(g, text, font, active ? Color.White : TextSecondary, bounds);
        if (active)
        {
            using var pen = new Pen(Primary, 2 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, bounds.X + 22 * s, bounds.Bottom - 1, bounds.Right - 22 * s, bounds.Bottom - 1);
        }
    }

    private void DrawHeader(Graphics g, float x, float y, float width, float s)
    {
        using var title = FontOf(19 * s, FontStyle.Bold);
        if (BrandIcon is not null)
            g.DrawImage(BrandIcon, new RectangleF(x - 1 * s, y - 2 * s, 29 * s, 29 * s));
        else
        {
            using var dot = new SolidBrush(error is null ? Success : Danger);
            g.FillEllipse(dot, x, y + 8 * s, 9 * s, 9 * s);
        }
        DrawText(g, "Codex Limits", title, TextPrimary, x + 35 * s, y);
        using var small = FontOf(8 * s, FontStyle.Bold);
        var state = error is not null ? "REFRESH ERROR" : loading ? "UPDATING" : "LIVE";
        var stateColor = error is not null ? Danger : loading ? Warning : Success;
        DrawText(g, state, small, stateColor, x + 170 * s, y + 8 * s);
        minimizeBounds = new RectangleF(ClientSize.Width - 88 * s, 8 * s, 38 * s, 38 * s);
        closeBounds = new RectangleF(ClientSize.Width - 48 * s, 8 * s, 38 * s, 38 * s);
        if (minimizeHover) Card(g, minimizeBounds, 10 * s, Color.FromArgb(45, 255, 255, 255));
        if (closeHover) Card(g, closeBounds, 10 * s, Color.FromArgb(185, 196, 43, 55));
        using var controlFont = FontOf(15 * s, FontStyle.Regular);
        CenterText(g, "\u2212", controlFont, TextSecondary, minimizeBounds);
        CenterText(g, "\u00d7", controlFont, closeHover ? Color.White : TextSecondary, closeBounds);
    }

    private void DrawHero(Graphics g, float x, float y, float width, float height, float s)
    {
        Card(g, new RectangleF(x, y, width, height), 16 * s, Surface);
        var ringSize = 136 * s;
        var ring = new RectangleF(x + 26 * s, y + 27 * s, ringSize, ringSize);
        using var track = new Pen(Color.FromArgb(39, 58, 82), 11 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var active = new Pen(StatusColor(), 11 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(track, ring, -90, 360);
        g.DrawArc(active, ring, -90, (float)(360 * snapshot!.MainLimit.Window.RemainingPercent / 100));
        using var valueFont = FontOf(33 * s, FontStyle.Bold);
        using var labelFont = FontOf(10 * s, FontStyle.Regular);
        CenterText(g, $"{snapshot.MainLimit.Window.RemainingPercent:0}%", valueFont, TextPrimary,
            new RectangleF(ring.X, ring.Y + 30 * s, ring.Width, 48 * s));
        CenterText(g, "remaining", labelFont, TextSecondary,
            new RectangleF(ring.X, ring.Y + 80 * s, ring.Width, 24 * s));
        var infoX = ring.Right + 32 * s;
        var pillText = StatusText();
        using var pillFont = FontOf(11 * s, FontStyle.Bold);
        var pillWidth = g.MeasureString(pillText, pillFont).Width + 34 * s;
        var pill = new RectangleF(infoX, y + 43 * s, pillWidth, 34 * s);
        Card(g, pill, 17 * s, Color.FromArgb(30, StatusColor()));
        using var outline = new Pen(Color.FromArgb(120, StatusColor()), 1 * s);
        using var pillPath = Rounded(pill, 17 * s);
        g.DrawPath(outline, pillPath);
        DrawText(g, "●", pillFont, StatusColor(), pill.X + 12 * s, pill.Y + 7 * s);
        DrawText(g, pillText, pillFont, StatusColor(), pill.X + 29 * s, pill.Y + 7 * s);
        using var resetLabel = FontOf(9 * s, FontStyle.Bold);
        using var resetValue = FontOf(17 * s, FontStyle.Bold);
        DrawText(g, "NEXT RESET", resetLabel, TextSecondary, infoX, y + 97 * s);
        DrawText(g, ResetCountdown(snapshot.MainLimit.Window.ResetsAt), resetValue, TextPrimary, infoX, y + 117 * s);
        using var exact = FontOf(9 * s, FontStyle.Regular);
        DrawText(g, snapshot.MainLimit.Window.ResetsAt.LocalDateTime.ToString("ddd, MMM d · h:mm tt"),
            exact, TextSecondary, infoX, y + 149 * s);
    }

    private void DrawMetrics(Graphics g, float x, float y, float width, float height, float s)
    {
        var gap = 12 * s;
        var cardWidth = (width - gap) / 2;
        Metric(g, new RectangleF(x, y, cardWidth, height), "SUGGESTED PACE",
            $"{forecast!.RecommendedPercentPerDay:0.#}%", "/ day", s);
        Metric(g, new RectangleF(x + cardWidth + gap, y, cardWidth, height), "PROJECTED AT RESET",
            $"{forecast.ExpectedRemainingAtReset:0.#}%", "remaining", s);
    }

    private void Metric(Graphics g, RectangleF rect, string label, string value, string suffix, float s)
    {
        Card(g, rect, 13 * s, SurfaceRaised);
        using var labelFont = FontOf(8.5f * s, FontStyle.Bold);
        using var valueFont = FontOf(24 * s, FontStyle.Bold);
        using var suffixFont = FontOf(9 * s, FontStyle.Regular);
        DrawText(g, label, labelFont, TextSecondary, rect.X + 18 * s, rect.Y + 15 * s);
        DrawText(g, value, valueFont, TextPrimary, rect.X + 18 * s, rect.Y + 40 * s);
        var size = g.MeasureString(value, valueFont);
        DrawText(g, suffix, suffixFont, TextSecondary, rect.X + 22 * s + size.Width, rect.Y + 57 * s);
    }

    private void DrawLimits(Graphics g, float x, float y, float width, float available, float s)
    {
        using var section = FontOf(11 * s, FontStyle.Bold);
        DrawText(g, "OTHER LIMITS", section, TextSecondary, x, y);
        var top = y + 28 * s;
        var limits = snapshot!.OtherLimits.Take(3).ToList();
        if (limits.Count == 0)
        {
            using var empty = FontOf(10 * s, FontStyle.Regular);
            Card(g, new RectangleF(x, top, width, 68 * s), 12 * s, Surface);
            DrawText(g, "No additional limits reported", empty, TextSecondary, x + 18 * s, top + 23 * s);
            return;
        }
        var rowHeight = Math.Min(74 * s, Math.Max(58 * s, available / limits.Count));
        for (var i = 0; i < limits.Count; i++)
            LimitRow(g, limits[i], new RectangleF(x, top + i * (rowHeight + 8 * s), width, rowHeight), s);
    }

    private void LimitRow(Graphics g, LimitReading limit, RectangleF rect, float s)
    {
        Card(g, rect, 12 * s, Surface);
        using var name = FontOf(11 * s, FontStyle.Bold);
        using var meta = FontOf(9 * s, FontStyle.Regular);
        using var pct = FontOf(11 * s, FontStyle.Bold);
        DrawText(g, limit.Name, name, TextPrimary, rect.X + 17 * s, rect.Y + 10 * s);
        var value = $"{limit.Window.RemainingPercent:0}%";
        var valueSize = g.MeasureString(value, pct);
        DrawText(g, value, pct, TextPrimary, rect.Right - 17 * s - valueSize.Width, rect.Y + 10 * s);
        var bar = new RectangleF(rect.X + 17 * s, rect.Y + 35 * s, rect.Width - 34 * s, 7 * s);
        Card(g, bar, 4 * s, Color.FromArgb(35, 54, 78));
        var fill = new RectangleF(bar.X, bar.Y, (float)(bar.Width * limit.Window.RemainingPercent / 100), bar.Height);
        if (fill.Width > 0) Card(g, fill, 4 * s, LimitColor(limit.Window.RemainingPercent));
        var reset = ResetCountdown(limit.Window.ResetsAt);
        var resetSize = g.MeasureString(reset, meta);
        DrawText(g, reset, meta, TextSecondary, rect.Right - 17 * s - resetSize.Width, rect.Y + 46 * s);
    }

    private void DrawEmptyState(Graphics g, float x, float y, float width, float s)
    {
        var rect = new RectangleF(x, y, width, 230 * s);
        Card(g, rect, 16 * s, Surface);
        using var symbol = FontOf(30 * s, FontStyle.Bold);
        using var title = FontOf(16 * s, FontStyle.Bold);
        using var body = FontOf(10 * s, FontStyle.Regular);
        var color = error is null ? Primary : Danger;
        CenterText(g, error is null ? "↻" : "!", symbol, color, new RectangleF(rect.X, rect.Y + 30 * s, rect.Width, 50 * s));
        CenterText(g, error is null ? "Loading usage" : "Couldn’t refresh", title, TextPrimary,
            new RectangleF(rect.X, rect.Y + 92 * s, rect.Width, 30 * s));
        CenterText(g, error ?? "Connecting to the local Codex CLI…", body, TextSecondary,
            new RectangleF(rect.X + 34 * s, rect.Y + 132 * s, rect.Width - 68 * s, 62 * s));
    }

    private void DrawAnalytics(Graphics g, float x, float y, float width, float s)
    {
        if (analyticsLoading && analytics is null)
        {
            DrawAnalyticsMessage(g, x, y, width, "Reading local session metadata...", Primary, s);
            return;
        }
        if (analyticsError is not null && analytics is null)
        {
            DrawAnalyticsMessage(g, x, y, width, analyticsError, Danger, s);
            return;
        }
        if (analytics is null)
        {
            DrawAnalyticsMessage(g, x, y, width, "Select Analytics to load usage history.", TextSecondary, s);
            return;
        }

        var gap = 10 * s;
        var summaryWidth = (width - gap * 2) / 3;
        AnalyticsSummaryCard(g, new RectangleF(x, y, summaryWidth, 76 * s), "TOTAL TOKENS",
            Compact(analytics.TotalTokens), $"{analytics.Sessions} sessions", Primary, s);
        AnalyticsSummaryCard(g, new RectangleF(x + summaryWidth + gap, y, summaryWidth, 76 * s), "CACHED API COST",
            Money(analytics.EstimatedCost), $"full {Money(analytics.UncachedEquivalentCost)}", Success, s);
        AnalyticsSummaryCard(g, new RectangleF(x + (summaryWidth + gap) * 2, y, summaryWidth, 76 * s), "CACHE HIT",
            $"{analytics.CacheHitRate:P0}", $"{Compact(analytics.CachedTokens)} cached", Warning, s);

        DrawDailyChart(g, new RectangleF(x, y + 88 * s, width, 154 * s), analytics, s);
        var panelTop = y + 252 * s;
        var panelWidth = (width - gap) / 2;
        DrawBreakdown(g, new RectangleF(x, panelTop, panelWidth, 132 * s), "MODEL USAGE", analytics.Models, Primary, s);
        DrawBreakdown(g, new RectangleF(x + panelWidth + gap, panelTop, panelWidth, 132 * s),
            "REASONING EFFORT", analytics.Efforts, Color.FromArgb(164, 108, 255), s);
        DrawHabitCards(g, x, y + 394 * s, width, s);
        if (analyticsLoading)
        {
            using var font = FontOf(8 * s, FontStyle.Bold);
            DrawText(g, "UPDATING", font, Warning, x + width - 62 * s, y + 397 * s);
        }
    }

    private void DrawAnalyticsMessage(Graphics g, float x, float y, float width, string message, Color color, float s)
    {
        var rect = new RectangleF(x, y + 42 * s, width, 190 * s);
        Card(g, rect, 16 * s, Surface);
        using var symbol = FontOf(28 * s, FontStyle.Bold);
        using var text = FontOf(11 * s, FontStyle.Regular);
        CenterText(g, analyticsError is null ? "\u25cc" : "!", symbol, color,
            new RectangleF(rect.X, rect.Y + 28 * s, rect.Width, 48 * s));
        CenterText(g, message, text, TextSecondary,
            new RectangleF(rect.X + 28 * s, rect.Y + 90 * s, rect.Width - 56 * s, 56 * s));
    }

    private static void AnalyticsSummaryCard(Graphics g, RectangleF rect, string label, string value,
        string detail, Color accent, float s)
    {
        Card(g, rect, 13 * s, SurfaceRaised);
        using var labelFont = FontOf(7.5f * s, FontStyle.Bold);
        using var valueFont = FontOf(18 * s, FontStyle.Bold);
        using var detailFont = FontOf(7.5f * s, FontStyle.Regular);
        using var accentBrush = new SolidBrush(accent);
        g.FillEllipse(accentBrush, rect.X + 13 * s, rect.Y + 15 * s, 6 * s, 6 * s);
        DrawText(g, label, labelFont, TextSecondary, rect.X + 25 * s, rect.Y + 11 * s);
        DrawText(g, value, valueFont, TextPrimary, rect.X + 13 * s, rect.Y + 30 * s);
        var size = g.MeasureString(value, valueFont);
        DrawText(g, detail, detailFont, TextSecondary, rect.X + 17 * s + size.Width, rect.Y + 43 * s);
    }

    private static void DrawDailyChart(Graphics g, RectangleF rect, AnalyticsSnapshot data, float s)
    {
        Card(g, rect, 14 * s, Surface);
        using var title = FontOf(9 * s, FontStyle.Bold);
        using var tiny = FontOf(7 * s, FontStyle.Regular);
        DrawText(g, data.Days == 1 ? "HOURLY TOKEN ACTIVITY" : "DAILY TOKEN ACTIVITY",
            title, TextSecondary, rect.X + 16 * s, rect.Y + 12 * s);
        var legendX = rect.Right - 211 * s;
        foreach (var item in new[] { ("Input", Primary), ("Cached", Color.FromArgb(64, 190, 220)),
                     ("Output", Success), ("Reasoning", Color.FromArgb(174, 112, 255)) })
        {
            using var brush = new SolidBrush(item.Item2);
            g.FillEllipse(brush, legendX, rect.Y + 16 * s, 5 * s, 5 * s);
            DrawText(g, item.Item1, tiny, TextSecondary, legendX + 8 * s, rect.Y + 11 * s);
            legendX += (item.Item1.Length * 4.5f + 22) * s;
        }
        var plot = new RectangleF(rect.X + 16 * s, rect.Y + 38 * s, rect.Width - 32 * s, rect.Height - 58 * s);
        using var grid = new Pen(Color.FromArgb(32, 154, 184, 220), 1);
        for (var line = 0; line < 3; line++)
        {
            var gridY = plot.Y + line * plot.Height / 2;
            g.DrawLine(grid, plot.X, gridY, plot.Right, gridY);
        }
        var buckets = data.Days == 1 ? data.Hourly : data.Daily;
        var max = Math.Max(1, buckets.Max(day => day.InputTokens + day.OutputTokens));
        var slot = plot.Width / buckets.Count;
        var barWidth = Math.Max(1.5f * s, Math.Min(10 * s, slot * .7f));
        for (var index = 0; index < buckets.Count; index++)
        {
            var day = buckets[index];
            var x = plot.X + slot * index + (slot - barWidth) / 2;
            var segments = new[]
            {
                (Value: Math.Max(0, day.InputTokens - day.CachedTokens), Color: Primary),
                (Value: day.CachedTokens, Color: Color.FromArgb(64, 190, 220)),
                (Value: Math.Max(0, day.OutputTokens - day.ReasoningTokens), Color: Success),
                (Value: day.ReasoningTokens, Color: Color.FromArgb(174, 112, 255))
            };
            var bottom = plot.Bottom;
            foreach (var segment in segments)
            {
                var height = (float)(plot.Height * segment.Value / max);
                if (height < .5f) continue;
                using var brush = new SolidBrush(segment.Color);
                g.FillRectangle(brush, x, bottom - height, barWidth, height);
                bottom -= height;
            }
        }
        var labelEvery = data.Days == 1 ? 4 : data.Days <= 7 ? 1 : data.Days <= 30 ? 6 : 18;
        for (var index = 0; index < buckets.Count; index += labelEvery)
        {
            var label = buckets[index].Date.ToString(data.Days == 1 ? "htt" : data.Days <= 7 ? "ddd" : "M/d");
            DrawText(g, label, tiny, TextSecondary, plot.X + slot * index, plot.Bottom + 4 * s);
        }
    }

    private static void DrawBreakdown(Graphics g, RectangleF rect, string titleText,
        IReadOnlyList<UsageGroup> groups, Color accent, float s)
    {
        Card(g, rect, 13 * s, SurfaceRaised);
        using var title = FontOf(8 * s, FontStyle.Bold);
        using var name = FontOf(7.5f * s, FontStyle.Bold);
        using var value = FontOf(7 * s, FontStyle.Regular);
        DrawText(g, titleText, title, TextSecondary, rect.X + 14 * s, rect.Y + 11 * s);
        var visible = groups.Take(3).ToList();
        var max = Math.Max(1, visible.FirstOrDefault()?.Tokens ?? 1);
        for (var index = 0; index < visible.Count; index++)
        {
            var group = visible[index];
            var y = rect.Y + (33 + index * 30) * s;
            var displayName = group.Name.Length > 21 ? group.Name[..19] + "…" : group.Name;
            DrawText(g, displayName, name, TextPrimary, rect.X + 14 * s, y);
            var tokenText = Compact(group.Tokens);
            var tokenSize = g.MeasureString(tokenText, value);
            DrawText(g, tokenText, value, TextSecondary, rect.Right - 14 * s - tokenSize.Width, y + 1 * s);
            var bar = new RectangleF(rect.X + 14 * s, y + 15 * s, rect.Width - 28 * s, 5 * s);
            Card(g, bar, 3 * s, Color.FromArgb(31, 50, 73));
            var fill = new RectangleF(bar.X, bar.Y, (float)(bar.Width * group.Tokens / max), bar.Height);
            if (fill.Width > 0) Card(g, fill, 3 * s, Color.FromArgb(Math.Max(85, 220 - index * 45), accent));
        }
        if (visible.Count == 0) DrawText(g, "No activity in this range", value, TextSecondary,
            rect.X + 14 * s, rect.Y + 52 * s);
    }

    private void DrawHabitCards(Graphics g, float x, float y, float width, float s)
    {
        var gap = 8 * s;
        var cardWidth = (width - gap * 3) / 4;
        Habit(g, new RectangleF(x, y, cardWidth, 66 * s), "TURNS", analytics!.Turns.ToString(),
            $"{analytics.AverageDurationMinutes:0.#}m avg", s);
        Habit(g, new RectangleF(x + (cardWidth + gap), y, cardWidth, 66 * s), "PEAK TIME",
            Hour(analytics.PeakHour), "most tokens", s);
        Habit(g, new RectangleF(x + (cardWidth + gap) * 2, y, cardWidth, 66 * s), "ACTIVE DAY",
            analytics.MostActiveDay.Split(',')[0], analytics.MostActiveDay.Contains(',') ? analytics.MostActiveDay.Split(',')[1].Trim() : "", s);
        Habit(g, new RectangleF(x + (cardWidth + gap) * 3, y, cardWidth, 66 * s), "FIRST TOKEN",
            $"{analytics.AverageTimeToFirstTokenSeconds:0.#}s", "average", s);
    }

    private static void Habit(Graphics g, RectangleF rect, string label, string value, string detail, float s)
    {
        Card(g, rect, 11 * s, Surface);
        using var labelFont = FontOf(7 * s, FontStyle.Bold);
        using var valueFont = FontOf(13 * s, FontStyle.Bold);
        using var detailFont = FontOf(6.8f * s, FontStyle.Regular);
        DrawText(g, label, labelFont, TextSecondary, rect.X + 10 * s, rect.Y + 9 * s);
        DrawText(g, value, valueFont, TextPrimary, rect.X + 10 * s, rect.Y + 25 * s);
        DrawText(g, detail, detailFont, TextSecondary, rect.X + 10 * s, rect.Y + 47 * s);
    }

    private static string Compact(long value) => value switch
    {
        >= 1_000_000_000 => $"{value / 1_000_000_000d:0.#}B",
        >= 1_000_000 => $"{value / 1_000_000d:0.#}M",
        >= 1_000 => $"{value / 1_000d:0.#}K",
        _ => value.ToString()
    };
    private static string Money(double value) => value < .01 && value > 0 ? "<$0.01" : $"${value:0.00}";
    private static string Hour(int hour) => DateTime.Today.AddHours(hour).ToString("h tt");

    private static Image? LoadBrandIcon()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var name = assembly.GetManifestResourceNames().FirstOrDefault(value =>
                value.EndsWith("codex-limits-icon.png", StringComparison.OrdinalIgnoreCase));
            if (name is null) return null;
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) return null;
            using var original = new Bitmap(stream);
            return new Bitmap(original);
        }
        catch { return null; }
    }

    private void DrawFooter(Graphics g, float x, float y, float width, float s)
    {
        using var meta = FontOf(9 * s, FontStyle.Regular);
        var updated = viewMode == ViewMode.Analytics
            ? "Token-only API estimate · cached pricing · tool fees excluded"
            : snapshot is null ? "Local-first · no telemetry" : $"Updated {snapshot.FetchedAt.LocalDateTime:t}";
        DrawText(g, updated, meta, TextSecondary, x, y + 16 * s);
        refreshBounds = new RectangleF(x + width - 112 * s, y + 4 * s, 112 * s, 40 * s);
        Card(g, refreshBounds, 10 * s, refreshHover ? Color.FromArgb(38, 65, 99) : SurfaceRaised);
        using var border = new Pen(refreshHover ? Primary : Border, 1 * s);
        using var path = Rounded(refreshBounds, 10 * s);
        g.DrawPath(border, path);
        using var button = FontOf(10 * s, FontStyle.Bold);
        CenterText(g, loading ? "Refreshing…" : "↻  Refresh", button, loading ? TextSecondary : TextPrimary, refreshBounds);
    }

    private string StatusText() => forecast!.Status switch
    { PaceStatus.SlowDown => "Slow down", PaceStatus.RoomToUseMore => "Room to use more", _ => "On track" };
    private Color StatusColor() => forecast?.Status switch
    { PaceStatus.SlowDown => Danger, PaceStatus.RoomToUseMore => Primary, _ => Success };
    private static Color LimitColor(double percent) => percent < 15 ? Danger : percent < 35 ? Warning : Primary;
    private static string ResetCountdown(DateTimeOffset reset)
    {
        var remaining = reset - DateTimeOffset.Now;
        if (remaining <= TimeSpan.Zero) return "Resetting now";
        if (remaining.TotalDays >= 1) return $"{(int)remaining.TotalDays}d {remaining.Hours}h remaining";
        if (remaining.TotalHours >= 1) return $"{(int)remaining.TotalHours}h {remaining.Minutes}m remaining";
        return $"{Math.Max(1, remaining.Minutes)}m remaining";
    }

    private static Font FontOf(float pixels, FontStyle style) => new("Segoe UI", pixels, style, GraphicsUnit.Pixel);
    private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
    { using var brush = new SolidBrush(color); g.DrawString(text, font, brush, x, y); }
    private static void CenterText(Graphics g, string text, Font font, Color color, RectangleF rect)
    { using var brush = new SolidBrush(color); using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }; g.DrawString(text, font, brush, rect, format); }
    private static void Card(Graphics g, RectangleF rect, float radius, Color color)
    {
        using var path = Rounded(rect, radius);
        if (color.ToArgb() == Surface.ToArgb() || color.ToArgb() == SurfaceRaised.ToArgb())
        {
            var top = Color.FromArgb(222, Math.Min(255, color.R + 14), Math.Min(255, color.G + 17), Math.Min(255, color.B + 22));
            var bottom = Color.FromArgb(214, color.R, color.G, color.B);
            using var glass = new LinearGradientBrush(rect, top, bottom, 105f);
            g.FillPath(glass, path);
            using var highlight = new Pen(Color.FromArgb(64, 171, 204, 238), 1f);
            g.DrawPath(highlight, path);
            using var shine = new Pen(Color.FromArgb(44, 255, 255, 255), 1f);
            g.DrawLine(shine, rect.X + radius, rect.Y + 1, rect.Right - radius, rect.Y + 1);
        }
        else
        {
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }
    }
    private static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
