using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

public static class ScreenStats
{
    public static void Run(string startupCommand, Icon appIcon)
    {
        bool firstInstance;
        using (var instance = new Mutex(true, @"Local\ScreenStats", out firstInstance))
        {
            if (!firstInstance)
                return;

            SetProcessDpiAwarenessContext(new IntPtr(-4)); // Per-monitor DPI v2
            Application.EnableVisualStyles();
            using (var bar = new StatsBar(startupCommand, appIcon))
                Application.Run(bar);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
}

internal sealed class StatsBar : Form
{
    private const string AppName = "Screen Stats";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "ScreenStats";
    private const int BarWidth = 484;
    private const int BarHeight = 27;
    private const int NoActivate = 0x08000000;
    private const int ToolWindow = 0x80;
    private const int ClickThrough = 0x20;
    private const string Missing = "\u2014";
    private static readonly RectangleF MemoryMeter = new RectangleF(333, 21.5f, 52, 1.75f);

    private readonly Font textFont = new Font("Segoe UI Semibold", 11.5f, GraphicsUnit.Pixel);
    private readonly Font labelFont = new Font("Segoe UI Semibold", 9.5f, GraphicsUnit.Pixel);
    private readonly Font clockFont = new Font("Segoe UI Semibold", 12, GraphicsUnit.Pixel);
    private readonly Brush textBrush = new SolidBrush(Color.FromArgb(248, 247, 242));
    private readonly Brush labelBrush = new SolidBrush(Color.FromArgb(224, 232, 236));
    private readonly Brush iceBrush = new SolidBrush(Color.FromArgb(205, 232, 250));
    private readonly Brush mintBrush = new SolidBrush(Color.FromArgb(200, 240, 222));
    private readonly Brush amberBrush = new SolidBrush(Color.FromArgb(250, 201, 128));
    private readonly StringFormat textFormat = (StringFormat)StringFormat.GenericTypographic.Clone();
    private readonly StringFormat rightFormat = (StringFormat)StringFormat.GenericTypographic.Clone();
    private readonly StatsSampler sampler = new StatsSampler();
    private readonly System.Windows.Forms.Timer repaint = new System.Windows.Forms.Timer { Interval = 500 };
    private readonly System.Windows.Forms.Timer hover = new System.Windows.Forms.Timer { Interval = 85 };
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly NotifyIcon tray;
    private readonly string startupCommand;
    private GlassSurface surface;
    private Bitmap glassFace;
    private string lastFace;
    private bool pointerInside;
    private byte alpha = 255, fadeFrom;
    private long fadeStarted;

    public StatsBar(string startupCommand, Icon appIcon)
    {
        this.startupCommand = startupCommand;
        Icon = appIcon;
        Text = AppName;
        AccessibleName = AppName;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        textFormat.LineAlignment = StringAlignment.Center;
        textFormat.FormatFlags |= StringFormatFlags.NoWrap;
        rightFormat.LineAlignment = StringAlignment.Center;
        rightFormat.Alignment = StringAlignment.Far;
        rightFormat.FormatFlags |= StringFormatFlags.NoWrap;

        var toggle = menu.Items.Add("Hide overlay", null, delegate
        {
            if (Visible)
                Hide();
            else
            {
                PositionBar();
                Show();
            }
        });
        var startup = new ToolStripMenuItem("Start with Windows");
        startup.Click += delegate { SetStartup(!StartsWithWindows()); };
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, delegate { Close(); });
        menu.Opening += delegate
        {
            toggle.Text = Visible ? "Hide overlay" : "Show overlay";
            startup.Checked = StartsWithWindows();
        };

        tray = new NotifyIcon
        {
            Icon = appIcon,
            Text = AppName,
            ContextMenuStrip = menu,
            Visible = true
        };
        repaint.Tick += delegate { DrawBar(); };
        hover.Tick += delegate { UpdateHover(); };
    }

    protected override bool ShowWithoutActivation
    {
        get { return true; }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var style = base.CreateParams;
            const int Layered = 0x00080000;
            style.ExStyle |= NoActivate | ToolWindow | ClickThrough | Layered;
            return style;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        PositionBar();
        sampler.Start();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Disposing || IsDisposed)
            return;
        sampler.Enabled = Visible;
        repaint.Enabled = Visible;
        hover.Enabled = Visible;
        if (Visible && surface != null)
        {
            pointerInside = Bounds.Contains(Cursor.Position);
            alpha = pointerInside ? (byte)0 : (byte)255;
            DrawBar(true);
        }
        else if (!Visible && tray != null)
            tray.Text = AppName + "\nOverlay hidden";
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        const int DisplayChanged = 0x007E;
        const int DpiChanged = 0x02E0;
        if (message.Msg == DisplayChanged || message.Msg == DpiChanged)
            BeginInvoke((Action)PositionBar);
    }

    private void PositionBar()
    {
        Rectangle screen = Screen.PrimaryScreen.WorkingArea;
        double scale = Math.Max(96u, GetDpiForWindow(Handle)) / 96.0;
        int width = Math.Min(screen.Width, (int)Math.Round(BarWidth * scale));
        int height = (int)Math.Round(BarHeight * scale);
        SetBounds(screen.Left + (screen.Width - width) / 2,
            screen.Top + (int)Math.Round(7 * scale), width, height);
        sampler.OverlayBounds = Bounds;

        if (surface == null || surface.Size != ClientSize)
        {
            if (surface != null)
                surface.Dispose();
            if (glassFace != null)
                glassFace.Dispose();
            surface = new GlassSurface(ClientSize);
            glassFace = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
            DrawGlassFace();
            lastFace = null;
        }
        DrawBar(true);
    }

    private void UpdateHover()
    {
        Rectangle area = Bounds;
        if (pointerInside)
            area.Inflate(2, 2);
        bool inside = area.Contains(Cursor.Position);
        long now = Stopwatch.GetTimestamp();
        if (inside != pointerInside)
        {
            pointerInside = inside;
            fadeFrom = alpha;
            fadeStarted = now;
            hover.Interval = 16;
            if (!inside && alpha == 0)
                DrawBar(true);
        }

        byte target = inside ? (byte)0 : (byte)255;
        if (alpha != target && surface != null)
        {
            double seconds = (now - fadeStarted) / (double)Stopwatch.Frequency;
            double t = Math.Min(1, seconds / (inside ? 0.09 : 0.16));
            double eased = t * t * (3 - 2 * t);
            alpha = (byte)Math.Round(fadeFrom + (target - fadeFrom) * eased);
            surface.Present(Handle, Location, alpha);
        }
        if (alpha == target && hover.Interval != 85)
            hover.Interval = 85;
    }

    private void ScaleGraphics(Graphics g)
    {
        g.ScaleTransform(surface.Size.Width / (float)BarWidth, surface.Size.Height / (float)BarHeight);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    private void DrawGlassFace()
    {
        using (Graphics g = Graphics.FromImage(glassFace))
        using (var divider = new Pen(Color.FromArgb(64, 235, 243, 248), 0.8f))
        using (var track = new SolidBrush(Color.FromArgb(60, 228, 238, 240)))
        {
            ScaleGraphics(g);
            var bounds = new RectangleF(0.5f, 0.5f, BarWidth - 1, BarHeight - 1);
            using (var pill = new GraphicsPath())
            using (var glass = new LinearGradientBrush(bounds, Color.FromArgb(172, 38, 46, 55), Color.FromArgb(182, 13, 20, 27), 90f))
            using (var rim = new LinearGradientBrush(bounds, Color.FromArgb(153, 244, 249, 252), Color.FromArgb(45, 188, 210, 217), 90f))
            using (var edge = new Pen(rim, 0.85f))
            {
                pill.AddArc(bounds.Left, bounds.Top, bounds.Height, bounds.Height, 90, 180);
                pill.AddArc(bounds.Right - bounds.Height, bounds.Top, bounds.Height, bounds.Height, 270, 180);
                pill.CloseFigure();
                g.FillPath(glass, pill);
                g.DrawPath(edge, pill);
            }
            foreach (int x in new[] { 138, 233, 327, 390 })
                g.DrawLine(divider, x, 8, x, 19);
            Draw(g, "CPU", 143, 21, iceBrush, labelFont);
            Draw(g, "GPU", 238, 21, mintBrush, labelFont);
            Draw(g, "RAM", 333, 23, labelBrush, labelFont);
            g.FillRectangle(track, MemoryMeter);
        }
    }

    private void DrawBar(bool force = false)
    {
        if (surface == null)
            return;
        Readings data = sampler.Current;
        if (Visible)
        {
            string tip = MemoryTip(data.Memory);
            if (tray.Text != tip)
                tray.Text = tip;
        }
        string ram = data.Memory.HasValue ? data.Memory.Value.Percent.ToString(CultureInfo.InvariantCulture) + "%" : Missing;
        string fps = Format(data.Fps, "");
        AccessibleDescription = "Screen FPS: " + fps + "; RAM: " + ram;
        if (alpha == 0 && !force)
            return;

        DateTime now = DateTime.Now;
        string clock = now.ToString("h:mm tt", CultureInfo.InvariantCulture);
        string date = now.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        string cpu = Format(data.CpuLoad, "%") + "  " + Format(data.CpuTemp, "\u00B0C");
        string gpu = Format(data.GpuLoad, "%") + "  " + Format(data.GpuTemp, "\u00B0C");
        string signature = clock + date + cpu + gpu + ram + fps;
        if (!force && signature == lastFace)
            return;
        lastFace = signature;

        using (Graphics g = Graphics.FromImage(surface.Bitmap))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(glassFace, 0, 0);
            g.CompositingMode = CompositingMode.SourceOver;
            ScaleGraphics(g);
            Draw(g, clock, 10, 52, textBrush, clockFont);
            Draw(g, date, 65, 70, labelBrush, textFont);
            Draw(g, cpu, 165, 65, textBrush, textFont);
            Draw(g, gpu, 260, 66, textBrush, textFont);
            Draw(g, ram, 358, 30, textBrush, textFont);
            if (data.Memory.HasValue)
            {
                uint load = data.Memory.Value.Percent;
                g.FillRectangle(load >= 85 ? amberBrush : mintBrush, MemoryMeter.X, MemoryMeter.Y,
                    MemoryMeter.Width * load / 100f, MemoryMeter.Height);
            }
            Draw(g, "Screen FPS", 395, 48, labelBrush, labelFont);
            DrawRight(g, fps, 476, 28, mintBrush, clockFont);
        }
        surface.Present(Handle, Location, alpha);
    }

    private static string MemoryTip(PhysicalMemory? memory)
    {
        if (!memory.HasValue)
            return AppName + "\nRAM: " + Missing;
        const double bytesPerGiB = 1073741824.0;
        PhysicalMemory value = memory.Value;
        return string.Format(CultureInfo.InvariantCulture, AppName + "\nRAM: {0:0.0} / {1:0.0} GiB ({2}%)",
            value.UsedBytes / bytesPerGiB, value.TotalBytes / bytesPerGiB, value.Percent);
    }

    private void Draw(Graphics graphics, string text, int x, int width, Brush brush, Font font)
    {
        graphics.DrawString(text, font, brush, new RectangleF(x, 0, width, BarHeight), textFormat);
    }

    private void DrawRight(Graphics graphics, string text, int right, int width, Brush brush, Font font)
    {
        graphics.DrawString(text, font, brush, new RectangleF(right - width, 0, width, BarHeight), rightFormat);
    }

    private static string Format(double? value, string unit)
    {
        return value.HasValue ? value.Value.ToString("0", CultureInfo.InvariantCulture) + unit : Missing;
    }

    private bool StartsWithWindows()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            return key != null && string.Equals(key.GetValue(RunName) as string, startupCommand, StringComparison.OrdinalIgnoreCase);
    }

    private void SetStartup(bool enabled)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (enabled)
                key.SetValue(RunName, startupCommand, RegistryValueKind.String);
            else if (string.Equals(key.GetValue(RunName) as string, startupCommand, StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(RunName, false);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            tray.Dispose();
            menu.Dispose();
            repaint.Dispose();
            hover.Dispose();
            sampler.Dispose();
            if (surface != null)
                surface.Dispose();
            if (glassFace != null)
                glassFace.Dispose();
            textFont.Dispose();
            clockFont.Dispose();
            textBrush.Dispose();
            labelBrush.Dispose();
            labelFont.Dispose();
            iceBrush.Dispose();
            mintBrush.Dispose();
            amberBrush.Dispose();
            textFormat.Dispose();
            rightFormat.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
}
