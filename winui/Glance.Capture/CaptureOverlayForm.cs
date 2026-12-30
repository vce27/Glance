using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Glance.Core;

namespace Glance.Capture;

public enum CaptureOverlayResultKind
{
    Cancelled,
    Selection,
    /// <summary>Toolbar: close overlay and push OCR text into the main window.</summary>
    SendToMain,
    ClipboardDone,
}

public sealed class CaptureOverlayResult
{
    public CaptureOverlayResultKind Kind { get; init; }
    public Rectangle Selection { get; init; }
    public string? ClipboardText { get; init; }
}

/// <summary>
/// Single-monitor borderless selection overlay. Pre-paints darkened screenshot
/// before Show to avoid white flash / mixed-DPI black HWND issues.
/// </summary>
public sealed class CaptureOverlayForm : Form
{
    private const int HandleRadius = 3;
    private const int CardPadX = 16;
    private const int CardPadY = 12;
    private const int CardGap = 10;
    private const int MinSelection = 8;
    private const int ToggleW = 40;
    private const int ToggleH = 20;
    private const int ToggleGap = 6;
    private const int ToolbarGap = 10;
    private const int ToolbarH = 40;
    private const int ToolbarPadX = 4;
    private const int ToolbarRadius = 8;
    private const int ActionBtnHeight = 32;
    private const int ActionBtnPadX = 10;
    private const int ActionBtnGap = 4;
    private const int GroupPadL = 8;
    private const int GroupPadR = 8;
    private const int DividerMargin = 4;
    private const string CopyLabel = "仅复制译文";
    private const string OpenLabel = "在主窗口打开";
    private const string LoadingEscHint = "Esc 取消";
    private const int CardRadius = 10;
    private const float ResultFontSize = 15.5f;
    private const string CompareLabel = "对比";

    // WinUI 3 light-theme chrome tokens (overlay floats above arbitrary screen content).
    private static readonly Color ChromeText = Color.FromArgb(255, 26, 26, 26);
    private static readonly Color ChromeTextSecondary = Color.FromArgb(255, 93, 93, 93);
    private static readonly Color ChromeSurface = Color.FromArgb(250, 250, 250);
    private static readonly Color ChromeSurfaceTranslucent = Color.FromArgb(238, 249, 249, 249);
    private static readonly Color ChromeAccent = Color.FromArgb(255, 0, 120, 212);
    private static readonly Color ChromeAccentHover = Color.FromArgb(255, 0, 103, 192);
    private static readonly Color ChromeHover = Color.FromArgb(14, 0, 0, 0);
    private static readonly Color ChromeStroke = Color.FromArgb(26, 0, 0, 0);
    private static readonly Color ChromeDivider = Color.FromArgb(28, 0, 0, 0);
    private static readonly Color ToggleOffFill = Color.FromArgb(255, 232, 232, 232);
    private static readonly Color ToggleOffStroke = Color.FromArgb(255, 198, 198, 198);
    private static readonly Color ToggleOffKnob = Color.FromArgb(255, 95, 95, 95);

    private const int HoverNone = -1;
    private const int HoverCompare = 0;
    private const int HoverCopy = 1;
    private const int HoverOpen = 2;

    private readonly Bitmap _screen;
    private readonly Bitmap _dimmed;
    private readonly Font _chromeFont = new("Microsoft YaHei UI", 10f, FontStyle.Regular);
    private readonly Font _captionFont = new("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
    private readonly Font _keycapFont = new("Segoe UI", 8f, FontStyle.Regular);
    private readonly Font _sizeBadgeFont = new("Microsoft YaHei UI", 9f, FontStyle.Bold);
    private readonly Font _resultFont = new("Microsoft YaHei UI", ResultFontSize, FontStyle.Regular);
    private readonly SolidBrush _resultText = new(Color.FromArgb(255, 28, 28, 30));
    private readonly SolidBrush _handleFill = new(Color.FromArgb(0, 120, 212));
    private readonly Pen _accentPen = new(Color.FromArgb(0, 120, 212), 1.5f);
    private readonly Pen _handleOutline = new(Color.White, 1.5f);
    private System.Windows.Forms.Timer? _loadingTimer;
    private Rectangle _loadingCard;
    private float _spinnerAngle;
    private int _hoverControl = HoverNone;
    private Rectangle _toolbarCard;
    private Rectangle _sizeBadgeRect;
    private OverlayToolbarOpacity _toolbarOpacity = OverlayToolbarOpacity.Opaque;

    private Point? _start;
    private Rectangle _selection;
    private bool _selecting;
    private Bitmap? _resultImage;
    private bool _showingResult;
    private string _targetText = "";
    private IReadOnlyList<TranslationPair> _pairs = [];
    private string? _statusText;
    private Rectangle _translationCard;
    private int _translationCardHeight = 28;
    private Rectangle _compareToggle;
    private Rectangle _copyButton;
    private Rectangle _openMainButton;
    private bool _showCompare = false;
    private Rectangle? _compareBackgroundSelection;
    private Color _compareBackground;
    private List<Rectangle>? _iconRestoreRegions;
    private Rectangle _iconRestoreSelection;
    private bool _iconRestoreReady;
    private (Rectangle Selection, int Height)? _mirrorKey;
    private bool _canMirror;
    private List<(NativeTextReplace.Region Region, Rectangle Area)> _mirrorRegions = [];
    private int? _compareLabelWidth;
    private bool _failed;
    private Rectangle FailureRetryRect()
    {
        var card = FailureCardBounds();
        var rowW = FailureButtonW * 2 + 8;
        var x = card.X + (card.Width - rowW) / 2;
        return new Rectangle(x, card.Y + 88, FailureButtonW, ActionBtnHeight);
    }
    private Rectangle FailureCancelRect()
    {
        var r = FailureRetryRect();
        return new Rectangle(r.Right + 8, r.Y, FailureButtonW, ActionBtnHeight);
    }
    private const int FailureButtonW = 88;
    private const int FailureCardHeight = 152;
    private const int FailureCardGap = 12;

    private Rectangle FailureCardBounds()
    {
        var area = SelectionMonitorBounds();
        var w = Math.Min(300, Math.Max(40, area.Width - 16));
        const int h = FailureCardHeight;
        int x, y;
        if (_selection.IsEmpty)
        {
            x = area.X + (area.Width - w) / 2;
            y = area.Y + (area.Height - h) / 2;
        }
        else
        {
            // Anchor to the selection (same monitor), never the center of the whole virtual desktop.
            x = _selection.X + (_selection.Width - w) / 2;
            var below = _selection.Bottom + FailureCardGap;
            var above = _selection.Y - h - FailureCardGap;
            if (below + h <= area.Bottom - 8)
                y = below;
            else if (above >= area.Top + 8)
                y = above;
            else
                y = area.Y + (area.Height - h) / 2;
        }
        x = Math.Clamp(x, area.X + 8, Math.Max(area.X + 8, area.Right - w - 8));
        y = Math.Clamp(y, area.Y + 8, Math.Max(area.Y + 8, area.Bottom - h - 8));
        return new Rectangle(x, y, w, h);
    }

    /// <summary>
    /// Client-space bounds of the physical monitor that owns the current selection.
    /// The overlay spans the whole virtual desktop, so centering chrome on Width/Height
    /// would place cards on whichever screen happens to contain the virtual center.
    /// </summary>
    private Rectangle SelectionMonitorBounds()
    {
        var client = new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height));
        if (_selection.IsEmpty) return client;
        var center = new Point(
            _selection.X + _selection.Width / 2,
            _selection.Y + _selection.Height / 2);
        foreach (var monitor in EnumerateClientMonitors())
        {
            if (!monitor.Contains(center)) continue;
            var clipped = Rectangle.Intersect(client, monitor);
            if (!clipped.IsEmpty) return clipped;
        }
        return client;
    }

    private IEnumerable<Rectangle> EnumerateClientMonitors()
    {
        if (MonitorsForTests is { Count: > 0 } testMonitors)
        {
            foreach (var monitor in testMonitors)
                yield return monitor;
            yield break;
        }
        // Overlay client coordinates map 1:1 onto the virtual-desktop snapshot (form Bounds hold its origin).
        var origin = Bounds.Location;
        foreach (var screen in Screen.AllScreens)
        {
            var b = screen.Bounds;
            yield return new Rectangle(b.X - origin.X, b.Y - origin.Y, b.Width, b.Height);
        }
    }

    /// <summary>Test hook: client-space monitor rectangles, so multi-monitor layout can be checked on any machine.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal IReadOnlyList<Rectangle>? MonitorsForTests { get; set; }

    /// <summary>Test hook: last painted failure card bounds.</summary>
    internal Rectangle FailureCardForTests => FailureCardBounds();

    /// <summary>Test hook: retry button bounds for the current failure card.</summary>
    internal Rectangle FailureRetryBoundsForTests => FailureRetryRect();

    /// <summary>When true: original in selection + translation card. When false: translation fills selection.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ShowCompareOverlay
    {
        get => _showCompare;
        set
        {
            if (_showCompare == value) return;
            _showCompare = value;
            if (_showingResult)
            {
                Invalidate();
                Update();
            }
        }
    }

    public event Action<bool>? CompareOverlayChanged;

    /// <summary>截屏结果工具条背景：不透明 / 半透明 / 透明。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public OverlayToolbarOpacity ToolbarOpacity
    {
        get => _toolbarOpacity;
        set
        {
            if (_toolbarOpacity == value) return;
            _toolbarOpacity = value;
            if (!IsDisposed && !_toolbarCard.IsEmpty)
                Invalidate(InflateRect(_toolbarCard, 12));
        }
    }

    private bool ToolbarTransparent => _toolbarOpacity == OverlayToolbarOpacity.Transparent;

    private enum DragMode { None, MoveSelection, ResizeSelection, Reselect }
    private DragMode _dragMode;
    private Point _dragOrigin;
    private Rectangle _dragStartSelection;
    private int _activeHandle = -1;
    private bool _selectionChanged;

    private CaptureOverlayResult? _result;
    public CaptureOverlayResult? Result
    {
        get => _result;
        private set
        {
            _result = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised when Result / show-state changes so the host can stop polling.</summary>
    public event EventHandler? Changed;

    /// <summary>OCR source text to push into the main window (set by the toolbar button).</summary>
    public string? OcrTextForMain { get; private set; }

    public CaptureOverlayForm(MonitorSnapshot snapshot)
    {
        // Take ownership of the capture bitmap (no extra full-screen clone).
        _screen = snapshot.Bitmap;
        _dimmed = CreateDimmed(_screen);

        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Bounds = snapshot.Bounds;
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        KeyPreview = true;
        BackColor = Color.Black;
        // Dimmed background paints only the invalid region; OnPaint draws chrome on top.
        BackgroundImage = _dimmed;
        BackgroundImageLayout = ImageLayout.None;

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public void ShowLoading(string text = "识别并翻译中…")
    {
        _failed = false;
        _statusText = text;
        _showingResult = false;
        _resultImage?.Dispose();
        _resultImage = null;
        _targetText = "";
        _pairs = [];
        _hoverControl = HoverNone;
        Result = null;
        Cursor = Cursors.Cross;
        _spinnerAngle = 0;
        StartLoadingSpinner();
        Invalidate();
        Update();
    }

    public void ShowFailure(string message)
    {
        _failed = true;
        _showingResult = false;
        _statusText = message;
        _hoverControl = HoverNone;
        StopLoadingSpinner();
        Result = null;
        Invalidate();
    }

    public void AwaitNextSelection()
    {
        Result = null;
        _showingResult = false;
        _hoverControl = HoverNone;
        StopLoadingSpinner();
        Cursor = Cursors.Cross;
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void StartLoadingSpinner()
    {
        if (_loadingTimer is null)
        {
            _loadingTimer = new System.Windows.Forms.Timer { Interval = 33 };
            _loadingTimer.Tick += (_, _) =>
            {
                _spinnerAngle = (_spinnerAngle + 24f) % 360f;
                if (!_loadingCard.IsEmpty && !IsDisposed)
                    Invalidate(InflateRect(_loadingCard, 12));
            };
        }
        _loadingTimer.Start();
    }

    private void StopLoadingSpinner()
    {
        _loadingTimer?.Stop();
        _loadingCard = Rectangle.Empty;
    }

    /// <summary>Test hook: set the capture selection without mouse input.</summary>
    internal void SetSelectionForTests(Rectangle selection, bool selecting = false)
    {
        _selection = selection;
        _selecting = selecting;
    }

    /// <summary>Test hook: pixel-size badge bounds for the current selection.</summary>
    internal Rectangle SizeBadgeForTests => SizeBadgeBounds(_selection);

    /// <summary>Test hook: last painted size badge (empty when not drawn).</summary>
    internal Rectangle LastSizeBadgeForTests => _sizeBadgeRect;

    /// <summary>Test hook: last laid-out toolbar card bounds.</summary>
    internal Rectangle ToolbarCardForTests => _toolbarCard;

    /// <summary>Test hook: measured translation card height after ShowTranslatedResult.</summary>
    internal int TranslationCardHeightForTests => _translationCardHeight;

    /// <summary>Test hook: laid-out translation card width.</summary>
    internal int TranslationCardWidthForTests => LayoutTranslationCard().Width;

    /// <summary>Test hook: laid-out translation card bounds.</summary>
    internal Rectangle TranslationCardForTests => LayoutTranslationCard();

    /// <summary>Test hook: original icon regions restored over the Youdao layout image.</summary>
    internal IReadOnlyList<Rectangle> IconRestoreRegionsForTests => IconRestoreRegions();

    /// <summary>Test hook: compare/copy toolbar after layout (STA).</summary>
    internal (Rectangle Compare, Rectangle Copy) ToolbarForTests()
    {
        _translationCard = LayoutTranslationCard();
        LayoutToolbar(out var compare, out var copy, out var open);
        return (compare, Rectangle.Union(copy, open));
    }

    /// <summary>Test hook: paint the current overlay into a bitmap (STA).</summary>
    internal Bitmap RenderToBitmapForTests()
    {
        if (!IsHandleCreated)
            CreateControl();
        var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
        DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
        return bmp;
    }

    /// <summary>Test hook: exercises the toolbar「仅复制译文」path without touching the real clipboard.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string, bool>? ClipboardWriterForTests { get; set; }

    internal void CopyTranslationForTests() => CopyTranslationOnly();

    internal string? StatusTextForTests => _statusText;

    /// <summary>Test hook: last laid-out loading card bounds (set while painting).</summary>
    internal Rectangle LoadingCardForTests => _loadingCard;

    public void ShowTranslatedResult(byte[]? jpegBytes, IReadOnlyList<TranslationPair>? pairs = null)
    {
        var list = pairs?.Where(p => !string.IsNullOrWhiteSpace(p.Source) || !string.IsNullOrWhiteSpace(p.Target)).ToList()
                   ?? [];
        _pairs = list;
        _mirrorKey = null;
        _targetText = string.Join("\n", list.Select(p => p.Target).Where(s => !string.IsNullOrWhiteSpace(s)));

        if (jpegBytes is { Length: > 0 })
        {
            using var ms = new MemoryStream(jpegBytes);
            _resultImage?.Dispose();
            _resultImage = new Bitmap(ms);
        }
        else
        {
            _resultImage?.Dispose();
            _resultImage = null;
        }

        _showingResult = true;
        _statusText = null;
        _hoverControl = HoverNone;
        StopLoadingSpinner();
        _iconRestoreRegions = null;
        _iconRestoreReady = false;
        _translationCardHeight = MeasureTranslationHeight();
        _translationCard = LayoutTranslationCard();
        Cursor = Cursors.Default;
        Result = null;
        Invalidate();
        Update();
    }

    public bool IsShowingResult => _showingResult && !IsDisposed;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        // BackgroundImage already paints _dimmed into the dirty region — don't blit full screen again.
        _sizeBadgeRect = Rectangle.Empty;

        if (_failed)
        {
            DrawFailurePanel(g);
            return;
        }

        if (_showingResult)
        {
            DrawResultViews(g);
            return;
        }

        if (!_selection.IsEmpty)
        {
            g.SetClip(_selection, CombineMode.Replace);
            g.DrawImage(_screen, 0, 0, Width, Height);
            g.ResetClip();
            g.DrawRectangle(_accentPen, _selection);
            if (_selecting)
                DrawSizeBadge(g);
        }

        if (!string.IsNullOrEmpty(_statusText))
            DrawLoadingCard(g);
    }

    /// <summary>
    /// Pixel-size chip (e.g. 「128 × 83 px」) shown above the selection while dragging/resizing,
    /// matching the physical pixels of the captured snapshot.
    /// </summary>
    private void DrawSizeBadge(Graphics g)
    {
        var rect = SizeBadgeBounds(_selection);
        if (rect.IsEmpty) return;
        _sizeBadgeRect = rect;

        var text = SizeBadgeText(_selection);
        using (var fill = new SolidBrush(Color.FromArgb(235, 32, 32, 32)))
        using (var path = RoundedRect(rect, 4))
            g.FillPath(fill, path);
        TextRenderer.DrawText(g, text, _sizeBadgeFont, rect, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    private static string SizeBadgeText(Rectangle selection)
        => $"{Math.Max(0, selection.Width)} × {Math.Max(0, selection.Height)} px";

    private Rectangle SizeBadgeBounds(Rectangle selection)
    {
        if (selection.IsEmpty) return Rectangle.Empty;
        var text = SizeBadgeText(selection);
        var size = TextRenderer.MeasureText(text, _sizeBadgeFont, new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        var w = Math.Max(1, size.Width) + 14;
        var h = Math.Max(22, size.Height + 8);
        const int gap = 6;
        var maxX = Math.Max(4, Width - w - 4);
        var maxY = Math.Max(4, Height - h - 4);
        if (Width < w + 8 || Height < h + 8) return Rectangle.Empty;

        // Prefer above the selection (like the reference chip); tuck inside its top-left when clipped.
        var x = Math.Clamp(selection.X, 4, maxX);
        var y = selection.Y - h - gap;
        if (y < 4)
        {
            x = Math.Clamp(selection.X + gap, 4, maxX);
            y = selection.Y + gap;
        }
        y = Math.Clamp(y, 4, maxY);
        return new Rectangle(x, y, w, h);
    }

    /// <summary>
    /// WinUI-flavoured floating surface: soft shadow + rounded near-white face + hairline stroke.
    /// </summary>
    private static void DrawFloatingSurface(Graphics g, Rectangle rect, int radius, Color? fill = null)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        for (var i = 3; i >= 1; i--)
        {
            var shadow = rect;
            shadow.Inflate(i, i);
            shadow.Offset(0, 2);
            using var brush = new SolidBrush(Color.FromArgb(10 + (3 - i) * 7, 0, 0, 0));
            using var path = RoundedRect(shadow, radius + i);
            g.FillPath(brush, path);
        }

        using (var brush = new SolidBrush(fill ?? ChromeSurface))
        using (var path = RoundedRect(rect, radius))
            g.FillPath(brush, path);
        using var border = new Pen(ChromeStroke, 1f);
        using var outline = RoundedRect(rect, radius);
        g.DrawPath(border, outline);
    }

    private static string StripLoadingEscHint(string? status)
    {
        var text = (status ?? "").Trim();
        if (text.Length == 0) text = "识别并翻译中…";
        foreach (var sep in new[] { " Esc 取消", "Esc 取消" })
        {
            if (text.EndsWith(sep, StringComparison.Ordinal))
            {
                text = text[..^sep.Length].TrimEnd(' ', '·', '-', '…');
                break;
            }
        }
        if (text.Length == 0) text = "识别并翻译中…";
        // Keep the ellipsis that the strip might have eaten along with the hint separator.
        if (!text.EndsWith('…') && !text.EndsWith("...", StringComparison.Ordinal)) text += "…";
        return text;
    }

    private void DrawLoadingCard(Graphics g)
    {
        var text = StripLoadingEscHint(_statusText);
        var textW = MeasureChromeText(text, _chromeFont);
        var escW = MeasureChromeText("Esc", _keycapFont);
        var cancelW = MeasureChromeText("取消", _captionFont);
        var keyW = escW + 12;
        const int padX = 14;
        const int spinner = 16;
        const int gapSpinner = 10;
        const int gapHint = 16;
        const int keyH = 20;
        var cardW = padX + spinner + gapSpinner + textW + gapHint + keyW + 6 + cancelW + padX;
        var cardH = 44;

        int x, y;
        if (_selection.IsEmpty)
        {
            x = (Width - cardW) / 2;
            y = (Height - cardH) / 2;
        }
        else
        {
            var area = SelectionMonitorBounds();
            x = _selection.X + (_selection.Width - cardW) / 2;
            var above = _selection.Y - cardH - 8;
            y = above >= area.Top + 4 ? above : _selection.Bottom + 8;
            if (y + cardH > area.Bottom - 4) y = Math.Max(area.Top + 4, above);
        }
        // Clamp inside the selection's monitor so the card never spills onto a neighbouring screen.
        var clamp = _selection.IsEmpty
            ? new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height))
            : SelectionMonitorBounds();
        x = Math.Clamp(x, clamp.X + 8, Math.Max(clamp.X + 8, clamp.Right - cardW - 8));
        y = Math.Clamp(y, clamp.Y + 8, Math.Max(clamp.Y + 8, clamp.Bottom - cardH - 8));
        var card = new Rectangle(x, y, cardW, cardH);
        _loadingCard = card;

        DrawFloatingSurface(g, card, 8);

        // WinUI ProgressRing: light track + rotating accent arc.
        var ring = new Rectangle(card.X + padX, card.Y + (cardH - spinner) / 2, spinner, spinner);
        using (var trackPen = new Pen(Color.FromArgb(255, 226, 226, 226), 2f))
            g.DrawEllipse(trackPen, ring);
        using (var arcPen = new Pen(ChromeAccent, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arcPen, ring, _spinnerAngle, 270f);

        var textRect = new Rectangle(ring.Right + gapSpinner, card.Y,
            textW + 4, cardH);
        TextRenderer.DrawText(g, text, _chromeFont, textRect, ChromeText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        var key = new Rectangle(textRect.X + textW + gapHint, card.Y + (cardH - keyH) / 2, keyW, keyH);
        using (var keyBg = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
        using (var keyPath = RoundedRect(key, 4))
            g.FillPath(keyBg, keyPath);
        using (var keyBorder = new Pen(Color.FromArgb(255, 209, 209, 209), 1f))
        using (var keyPath = RoundedRect(key, 4))
            g.DrawPath(keyBorder, keyPath);
        TextRenderer.DrawText(g, "Esc", _keycapFont, key, ChromeText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        var cancelRect = new Rectangle(key.Right + 6, card.Y, cancelW + 4, cardH);
        TextRenderer.DrawText(g, "取消", _captionFont, cancelRect, ChromeTextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    private void DrawFailurePanel(Graphics g)
    {
        var card = FailureCardBounds();
        DrawFloatingSurface(g, card, 8);

        var title = string.IsNullOrWhiteSpace(_statusText) ? "识别失败" : _statusText;
        var titleRect = new Rectangle(card.X + 16, card.Y + 22, card.Width - 32, 26);
        TextRenderer.DrawText(g, title, _chromeFont, titleRect, ChromeText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        var subRect = new Rectangle(card.X + 16, card.Y + 48, card.Width - 32, 20);
        TextRenderer.DrawText(g, "可以重试，或按 Esc 取消", _captionFont, subRect, ChromeTextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

        var retry = FailureRetryRect();
        using (var fill = new SolidBrush(ChromeAccent))
        using (var path = RoundedRect(retry, 4))
            g.FillPath(fill, path);
        TextRenderer.DrawText(g, "重试", _chromeFont, retry, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        var cancel = FailureCancelRect();
        using (var fill = new SolidBrush(Color.FromArgb(255, 243, 243, 243)))
        using (var path = RoundedRect(cancel, 4))
            g.FillPath(fill, path);
        using (var border = new Pen(Color.FromArgb(255, 214, 214, 214), 1f))
        using (var path = RoundedRect(cancel, 4))
            g.DrawPath(border, path);
        TextRenderer.DrawText(g, "取消", _chromeFont, cancel, ChromeText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        var captionRect = new Rectangle(card.X + 8, card.Y + 128, card.Width - 16, 18);
        TextRenderer.DrawText(g, "Enter 重试 · Esc 取消 · 右键关闭", _captionFont, captionRect, ChromeTextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    private static int MeasureChromeText(string text, Font font)
    {
        var size = TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        return Math.Max(1, size.Width);
    }

    private void DrawResultViews(Graphics g)
    {
        if (_selection.IsEmpty) return;

        var adjusting = _dragMode is DragMode.MoveSelection or DragMode.ResizeSelection;

        g.SetClip(_selection, CombineMode.Replace);
        if (_showCompare || adjusting)
        {
            // Compare on: selection = 原文 only (never leave in-place 译文 pixels).
            g.DrawImage(_screen, 0, 0, Width, Height);
        }
        else
        {
            // Compare off: selection shows translated content directly.
            DrawTranslationInSelection(g);
        }
        g.ResetClip();

        g.DrawRectangle(_accentPen, _selection);
        foreach (var h in EnumerateHandles(_selection))
        {
            var r = HandleRect(h);
            g.FillEllipse(_handleFill, r);
            g.DrawEllipse(_handleOutline, r);
        }

        if (adjusting)
            DrawSizeBadge(g);

        if (!adjusting && _showCompare)
        {
            _translationCard = LayoutTranslationCard();
            if (!_translationCard.IsEmpty)
                DrawCompareCard(g, _translationCard);
        }
        else
        {
            _translationCard = Rectangle.Empty;
        }

        // Draw last so a large translation card never covers the controls.
        LayoutToolbar(out _compareToggle, out _copyButton, out _openMainButton);
        DrawResultToolbar(g);
        DrawShortcutHint(g);
        DrawResultToast(g);
    }

    /// <summary>WinUI CommandBar-style floating pill: 对比 toggle | 仅复制译文 / 在主窗口打开.</summary>
    private void DrawResultToolbar(Graphics g)
    {
        if (_toolbarCard.IsEmpty) return;
        // Opaque: WinUI card surface; translucent: frosted alpha surface;
        // transparent: no backdrop at all — controls float directly over the screen.
        if (_toolbarOpacity == OverlayToolbarOpacity.Opaque)
            DrawFloatingSurface(g, _toolbarCard, ToolbarRadius);
        else if (_toolbarOpacity == OverlayToolbarOpacity.Translucent)
            DrawFloatingSurface(g, _toolbarCard, ToolbarRadius, Color.FromArgb(168, ChromeSurface));

        if (!_compareToggle.IsEmpty && !_copyButton.IsEmpty)
        {
            var dx = _compareToggle.Right + DividerMargin;
            using var pen = new Pen(
                ToolbarTransparent ? Color.FromArgb(80, 255, 255, 255) : ChromeDivider, 1f);
            g.DrawLine(pen, dx, _toolbarCard.Y + 10, dx, _toolbarCard.Bottom - 10);
        }

        DrawCompareToggle(g);
        DrawActionButton(g, _copyButton, CopyLabel, primary: false);
        DrawActionButton(g, _openMainButton, OpenLabel, primary: true);
    }

    /// <summary>Toolbar label with a subtle drop shadow in transparent mode so white glyphs stay readable.</summary>
    private void DrawToolbarLabel(Graphics g, string text, Rectangle rect, Color color, TextFormatFlags flags)
    {
        if (ToolbarTransparent)
        {
            var shadow = rect;
            shadow.Offset(0, 1);
            TextRenderer.DrawText(g, text, _chromeFont, shadow, Color.FromArgb(160, 0, 0, 0), flags);
        }
        TextRenderer.DrawText(g, text, _chromeFont, rect, color, flags);
    }

    /// <summary>Transient failure hint (e.g. clipboard busy) shown over the result view.</summary>
    private void DrawResultToast(Graphics g)
    {
        if (string.IsNullOrEmpty(_statusText)) return;
        var area = SelectionMonitorBounds();
        var size = TextRenderer.MeasureText(_statusText, _chromeFont);
        var width = Math.Min(area.Width - 16, size.Width + 28);
        var height = Math.Max(36, size.Height + 14);
        var rect = new Rectangle(
            area.X + Math.Max(8, (area.Width - width) / 2),
            Math.Clamp(area.Y + (area.Height - height) / 2, area.Y + 8, Math.Max(area.Y + 8, area.Bottom - height - 8)),
            Math.Max(1, width),
            height);
        DrawFloatingSurface(g, rect, 6);
        g.SetClip(rect, CombineMode.Intersect);
        TextRenderer.DrawText(g, _statusText, _chromeFont, rect, ChromeText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        g.ResetClip();
    }

    private void DrawShortcutHint(Graphics g)
    {
        var text = ShortcutHintText(g);
        if (text is null) return;
        var area = SelectionMonitorBounds();
        var size = TextRenderer.MeasureText(text, _captionFont);
        if (size.Width + 24 > area.Width || size.Height + 12 > area.Height) return;
        var hint = new Rectangle(
            area.X + (area.Width - size.Width - 24) / 2,
            area.Bottom - size.Height - 22,
            size.Width + 24,
            size.Height + 14);
        bool Blocked(Rectangle r)
            => r.IntersectsWith(_selection) || r.IntersectsWith(_translationCard)
               || (!_toolbarCard.IsEmpty && r.IntersectsWith(_toolbarCard))
               || r.IntersectsWith(_compareToggle) || r.IntersectsWith(_copyButton)
               || r.IntersectsWith(_openMainButton);
        if (Blocked(hint)) hint.Y = area.Y + 8;
        if (Blocked(hint)) return;
        using (var bg = new SolidBrush(ChromeSurfaceTranslucent))
        using (var path = RoundedRect(hint, 6))
            g.FillPath(bg, path);
        using (var pen = new Pen(ChromeStroke, 1f))
        using (var path = RoundedRect(hint, 6))
            g.DrawPath(pen, path);
        TextRenderer.DrawText(g, text, _captionFont, hint, ChromeTextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    /// <summary>Bottom hint line listing every usable shortcut; null when it cannot fit.</summary>
    private string? ShortcutHintText(Graphics g)
    {
        const string full = "C 对比 · Ctrl+C 复制原文 · Ctrl+Shift+C 复制译文 · Esc 关闭";
        const string compact = "C 对比 · Ctrl+C 原文 · Ctrl+Shift+C 译文 · Esc 关闭";
        var areaWidth = SelectionMonitorBounds().Width;
        if (TextRenderer.MeasureText(full, _captionFont).Width + 24 <= areaWidth) return full;
        if (TextRenderer.MeasureText(compact, _captionFont).Width + 24 <= areaWidth) return compact;
        return null;
    }

    private void DrawTranslationInSelection(Graphics g)
    {
        // 先铺原图像素，再尽量「原地换字」（有道感）；贴图/白纱仅作退路。
        g.DrawImage(_screen, 0, 0, Width, Height);

        // 有道返回的整图渲染结果就是「原图版式 + 译文」：能用就优先贴它，
        // 这样行距/换行/按钮/图标都跟原图一致（比逐框重绘稳定得多）。
        // 只有图片空白/空 inpaint/比例不对（或细长条选区需要清晰文字）才走 NativeTextReplace。
        if (CanUseLayoutImage())
        {
            DrawLayoutImage(g, _selection);
            return;
        }

        if (NativeTextReplace.TryPaint(
                g, _screen, _selection, _pairs, _targetText, _resultFont.FontFamily))
            return;

        // 无译文可画时才盖浅纱，避免大选区整片发白。
        using var veil = new SolidBrush(Color.FromArgb(210, 252, 252, 252));
        using (var path = RoundedRect(_selection, Math.Min(CardRadius, Math.Min(_selection.Width, _selection.Height) / 4)))
            g.FillPath(veil, path);
        DrawLaidOutTranslation(g, _selection, fillSelection: true);
    }

    /// <summary>
    /// True when Youdao's rendered layout image is safe to stretch into the selection.
    /// When true the image is the authoritative visual result and the caller should not
    /// replace its text with a Bing/LLM re-translation — that would no longer match the image.
    /// </summary>
    public bool HasUsableLayoutImage => CanUseLayoutImage();

    private bool CanUseLayoutImage()
    {
        if (_resultImage is null || _selection.IsEmpty) return false;
        if (_resultImage.Width <= 0 || _resultImage.Height <= 0) return false;
        if (_selection.Height <= 48) return false;
        if (_selection.Height < _resultImage.Height * 0.45) return false;
        if (_resultImage.Width > _selection.Width * 2 || _resultImage.Height > _selection.Height * 2) return false;
        return !LayoutImageHeuristics.ShouldSkip(_resultImage);
    }

    /// <summary>
    /// 对比气泡：不透原文的毛玻璃底 + 译文墨色，贴在选区上方。
    /// </summary>
    private void DrawCompareCard(Graphics g, Rectangle card)
    {
        var bg = CompareBackground();
        var ink = NativeTextReplace.Contrasting(bg);
        var thinUi = !_selection.IsEmpty && _selection.Height <= 36;
        var radius = thinUi ? 4 : 6;

        DrawFrostedGlassCard(g, card, radius);
        // Clip so translation glyphs cannot spill into the selection under the tip.
        var state = g.Save();
        using (var path = RoundedRect(card, radius))
            g.SetClip(path, CombineMode.Replace);
        if (CompareUsesLayoutImage && _resultImage is not null)
        {
            // 有道整图渲染：对照卡片直接贴原版式图，行距/换行/按钮跟原文一模一样，
            // 不再用自绘文字重排（自绘永远对不齐图标与控件）。
            DrawLayoutImageCore(g, card);
            g.Restore(state);
            using var outline = new Pen(Color.FromArgb(40, 0, 0, 0), 1f);
            using var outlinePath = RoundedRect(card, radius);
            g.DrawPath(outline, outlinePath);
            return;
        }
        if (CanMirrorCompareLayout() && card.Height == _selection.Height)
        {
            using var font = CreateCompareDrawFont();
            foreach (var (region, area) in _mirrorRegions)
            {
                var box = region.Box;
                var lineHeight = Math.Max(box.Height, font.Height + 2);
                var line = new Rectangle(card.X + box.X - _selection.X,
                    card.Y + box.Y - _selection.Y + (box.Height - lineHeight) / 2,
                    Math.Max(1, area.Width - 4), lineHeight);
                TextRenderer.DrawText(g, region.Text, font, line, ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }
        else DrawLaidOutTranslation(g, card, fillSelection: false, ink);
        g.Restore(state);
    }

    private Color CompareBackground()
    {
        if (_compareBackgroundSelection == _selection) return _compareBackground;
        var bg = NativeTextReplace.EstimateSelectionWallpaper(_screen, _selection);
        var dark = NativeTextReplace.Luma(bg) < 0.55f;
        _compareBackground = dark
            ? Color.FromArgb((int)(bg.R * 0.7), (int)(bg.G * 0.7), (int)(bg.B * 0.7))
            : Color.FromArgb((bg.R + 255 * 3) / 4, (bg.G + 255 * 3) / 4, (bg.B + 255 * 3) / 4);
        _compareBackgroundSelection = _selection;
        return _compareBackground;
    }

    private bool CanMirrorCompareLayout()
    {
        var key = (_selection, Height);
        if (_mirrorKey == key) return _canMirror;
        _canMirror = MeasureMirrorLayout();
        _mirrorKey = key;
        return _canMirror;
    }

    private bool MeasureMirrorLayout()
    {
        if (_selection.IsEmpty || _pairs.Count == 0 || _selection.Height > Height * 0.48) return false;
        _mirrorRegions = [];
        foreach (var pair in _pairs.Where(p => !string.IsNullOrWhiteSpace(p.Target)))
        {
            if (pair.Bounds is not { Height: >= 15, Width: > 0 } b || b.X < 0 || b.Y < 0
                || b.Y + b.Height > _selection.Height || pair.Target.Contains('\n')) return false;
        }
        var regions = NativeTextReplace.ResolveRegions(_selection, _pairs, "");
        if (regions.Count == 0) return false;
        using var font = CreateCompareDrawFont();
        foreach (var region in regions)
        {
            var area = NativeTextReplace.TextArea(region.Box, _selection, regions);
            var width = area.Width - 4;
            var size = TextRenderer.MeasureText(region.Text, font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            if (size.Width > width || size.Height > region.Box.Height + 10) return false;
            _mirrorRegions.Add((region, area));
        }
        return true;
    }

    /// <summary>
    /// 毛玻璃：只采样选区墙纸色做底，不再把气泡矩形下的原文缩放送上来
    /// （否则对比气泡里会浮出模糊中文，看起来像原文/译文对调）。
    /// </summary>
    private void DrawFrostedGlassCard(Graphics g, Rectangle card, int radius)
    {
        var shadowRect = card;
        shadowRect.Offset(0, 2);
        using (var shadowBrush = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
        using (var shadowPath = RoundedRect(shadowRect, radius))
            g.FillPath(shadowBrush, shadowPath);

        using var path = RoundedRect(card, radius);
        var state = g.Save();
        g.SetClip(path, CombineMode.Replace);

        var bg = CompareBackground();
        using (var baseFill = new SolidBrush(Color.FromArgb(248, bg)))
            g.FillRectangle(baseFill, card);

        g.Restore(state);

        using var borderPen = new Pen(Color.FromArgb(35, 255, 255, 255));
        g.DrawPath(borderPen, path);
    }

    /// <summary>
    /// Prefer Youdao's layout image for diagrams; thin / text-only selections use plain text.
    /// Skip blank/empty-inpaint layout images — those showed as empty white bars when对比 is off.
    /// </summary>
    private void DrawLaidOutTranslation(Graphics g, Rectangle dest, bool fillSelection, Color? ink = null)
    {
        var thin = dest.Height <= 48;
        var hasText = !string.IsNullOrWhiteSpace(_targetText);
        // Compare-off paints into the selection; never cover that with empty white chips/bars.
        var skipImage = _resultImage is null || LayoutImageHeuristics.ShouldSkip(_resultImage);
        var canStretchImage = _resultImage is not null
            && !thin
            && _resultImage.Height > 0
            && dest.Height >= _resultImage.Height * 0.45
            && !skipImage;

        if (hasText)
        {
            DrawPlainTranslation(g, dest, thin, ink);
            return;
        }

        if (canStretchImage)
            DrawLayoutImage(g, dest);
    }

    private void DrawLayoutImage(Graphics g, Rectangle dest)
    {
        g.SetClip(dest, CombineMode.Replace);
        DrawLayoutImageCore(g, dest);
        g.ResetClip();
    }

    /// <summary>
    /// Small non-text ink islands (icons/symbols) of the original screenshot that must be pasted
    /// back over Youdao's layout image because its OCR turned them into stray letters ("L", "t"…).
    /// </summary>
    private IReadOnlyList<Rectangle> IconRestoreRegions()
    {
        if (_selection.IsEmpty || _resultImage is null) return [];
        if (_iconRestoreReady && _iconRestoreSelection == _selection)
            return _iconRestoreRegions ?? [];
        _iconRestoreRegions = LayoutIconRestore.Compute(_screen, _selection, _pairs);
        _iconRestoreSelection = _selection;
        _iconRestoreReady = true;
        return _iconRestoreRegions;
    }

    /// <summary>Draws the Youdao layout bitmap into dest using the caller's existing clip.</summary>
    private void DrawLayoutImageCore(Graphics g, Rectangle dest)
    {
        var old = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(_resultImage!, dest, new Rectangle(0, 0, _resultImage!.Width, _resultImage.Height), GraphicsUnit.Pixel);
        g.InterpolationMode = old;

        var regions = IconRestoreRegions();
        if (regions.Count == 0) return;
        var sx = (float)dest.Width / _selection.Width;
        var sy = (float)dest.Height / _selection.Height;
        foreach (var r in regions)
        {
            var dst = new Rectangle(
                dest.X + (int)Math.Round((r.X - _selection.X) * sx),
                dest.Y + (int)Math.Round((r.Y - _selection.Y) * sy),
                Math.Max(1, (int)Math.Round(r.Width * sx)),
                Math.Max(1, (int)Math.Round(r.Height * sy)));
            g.DrawImage(_screen, dst, r, GraphicsUnit.Pixel);
        }
    }

    private void DrawPlainTranslation(Graphics g, Rectangle dest, bool thin, Color? ink = null)
    {
        var compare = ink.HasValue;
        var thinUi = compare && IsThinCompareLine();
        // 对比气泡贴选区宽排版，内边距收紧，行数才跟原文接近。
        var padX = !compare ? CardPadX : thinUi ? 6 : 10;
        var padY = !compare ? CardPadY : thinUi ? 2 : 8;
        var textRect = Rectangle.Inflate(dest, -padX, -Math.Max(1, padY));
        if (textRect.Width <= 0 || textRect.Height <= 0) textRect = dest;

        Font? ownedFont = null;
        if (compare)
            ownedFont = CreateCompareDrawFont();
        else if (thin)
            ownedFont = new Font(_resultFont.FontFamily, Math.Clamp(dest.Height * 0.48f, 12f, 18f), FontStyle.Regular);
        using (ownedFont)
        {
            var drawFont = ownedFont ?? _resultFont;
            var textColor = ink ?? _resultText.Color;

            // 对比卡片按完整高度测量绘制；选区内空间不够再省略。
            var wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var measured = TextRenderer.MeasureText(
                g, _targetText, drawFont, new Size(textRect.Width, int.MaxValue), wrap);
            var drawFlags = wrap;
            // 对比气泡已按全文测高；再 EndEllipsis 会把长句头尾裁掉。
            if (!compare && (thin || measured.Height > textRect.Height))
                drawFlags |= TextFormatFlags.EndEllipsis;

            var drawRect = textRect;
            // 有道感：矮气泡里垂直居中，跟原文行对齐。
            if (measured.Height < textRect.Height)
            {
                drawRect = new Rectangle(
                    textRect.X,
                    textRect.Y + (textRect.Height - measured.Height) / 2,
                    textRect.Width,
                    measured.Height);
            }

            TextRenderer.DrawText(
                g,
                _targetText,
                drawFont,
                drawRect,
                textColor,
                drawFlags);
        }
    }

    private bool IsThinCompareLine()
        => !_selection.IsEmpty && _selection.Height <= 40;

    private float ComparePixelFontSize() => NativeTextReplace.ResultFontPixels(_pairs);

    /// <summary>对比卡片是否直接使用有道整图版式（与原文逐像素同版式）。</summary>
    private bool CompareUsesLayoutImage => CanUseLayoutImage();

    /// <summary>
    /// 整图版式对照卡片的尺寸：宽对齐选区，高按整图比例，放不下时等比缩宽而不是压扁。
    /// </summary>
    private Size CompareLayoutImageSize()
    {
        if (_resultImage is null || _selection.IsEmpty) return new Size(40, 44);
        var maxW = Math.Max(40, Math.Min(_selection.Width, Width - 8));
        var maxH = Math.Min(Math.Max(120, (int)(Height * 0.48)), Height - 8);
        var w = maxW;
        var h = (int)Math.Round(w * (double)_resultImage.Height / _resultImage.Width);
        if (h > maxH)
        {
            h = maxH;
            w = (int)Math.Round(h * (double)_resultImage.Width / _resultImage.Height);
        }
        return new Size(Math.Max(40, w), Math.Max(44, h));
    }

    private int MeasureTranslationHeight()
    {
        // 有道整图渲染可用时：对照卡片版式跟原文完全一致（同宽同比例同布局）。
        if (CompareUsesLayoutImage)
            return CompareLayoutImageSize().Height;

        // Prefer text height — image-aspect cards from blank Youdao JPEGs grew into huge white slabs.
        // Cap by screen, never by thin selection height (字幕行框会把长译文裁成省略号).
        if (!string.IsNullOrWhiteSpace(_targetText))
        {
            if (CanMirrorCompareLayout()) return _selection.Height;
            var thinUi = IsThinCompareLine();
            var padX = thinUi ? 6 : 10;
            var padY = thinUi ? 2 : 8;
            var width = Math.Max(48, IdealCardWidth() - padX * 2);
            using var measureFont = CreateCompareMeasureFont();
            var size = TextRenderer.MeasureText(
                _targetText,
                measureFont,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);

            // 仅短 UI 文案做「同高双胞胎」；长句必须撑开，否则会被裁成半截。
            if (thinUi && _targetText.Trim().Length <= 24)
            {
                var oneLine = TextRenderer.MeasureText(
                    _targetText,
                    measureFont,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                if (oneLine.Width <= width + 12 && size.Height <= _selection.Height + 4)
                    return Math.Clamp(_selection.Height, 18, 40);
            }

            var minH = thinUi ? Math.Max(_targetText.Trim().Length > 24 ? 40 : 22, _selection.Height) : 52;
            var textH = Math.Max(minH, size.Height + padY * 2 + 4);
            var cap = Math.Min(Math.Max(120, (int)(Height * 0.48)), Height - 8);
            return Math.Min(textH, cap);
        }

        if (_resultImage is not null && !_selection.IsEmpty && _resultImage.Width > 0
            && !LayoutImageHeuristics.ShouldSkip(_resultImage))
        {
            var h = (int)Math.Round(IdealCardWidth() * (double)_resultImage.Height / _resultImage.Width);
            var cap = Math.Min(Math.Max(120, (int)(Height * 0.48)), Height - 8);
            return Math.Clamp(h, 44, cap);
        }

        if (_pairs.Any(p => p.Bounds is not null) && !_selection.IsEmpty)
            return Math.Max(44, Math.Min(_selection.Height, 280));

        return 48;
    }

    /// <summary>
    /// 有道：多行段落气泡与选区同宽（行数才对照）；矮行短句可略加宽保单行。
    /// </summary>
    private int IdealCardWidth()
    {
        if (_selection.IsEmpty) return Math.Min(360, Math.Max(40, Width - 8));
        if (CompareUsesLayoutImage) return CompareLayoutImageSize().Width;
        var baseW = Math.Max(40, _selection.Width);
        var maxW = Math.Max(40, Width - 8);

        // 多行块：严格同宽。
        if (!IsThinCompareLine()
            || string.IsNullOrWhiteSpace(_targetText)
            || _targetText.Trim().Length > 24)
            return Math.Min(baseW, maxW);

        using var font = CreateCompareMeasureFont();
        var oneLine = TextRenderer.MeasureText(
            _targetText,
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var need = oneLine.Width + 18;
        baseW = Math.Min(baseW, maxW);
        return Math.Clamp(Math.Max(baseW, need), baseW, Math.Max(baseW, Math.Min(maxW, 420)));
    }

    private Font CreateCompareMeasureFont()
        => CreateCompareDrawFont();

    private Font CreateCompareDrawFont()
        => new(
            _resultFont.FontFamily,
            ComparePixelFontSize(),
            NativeTextReplace.Luma(CompareBackground()) < 0.55f ? FontStyle.Bold : FontStyle.Regular,
            GraphicsUnit.Pixel);

    private void DrawCompareToggle(Graphics g)
    {
        if (_compareToggle.IsEmpty) return;

        if (_hoverControl == HoverCompare)
        {
            using var hover = new SolidBrush(ToolbarTransparent ? Color.FromArgb(64, 0, 0, 0) : ChromeHover);
            using var hoverPath = RoundedRect(_compareToggle, 4);
            g.FillPath(hover, hoverPath);
        }

        var labelW = _compareLabelWidth ??= MeasureLabelWidth(CompareLabel);
        var labelRect = new Rectangle(_compareToggle.X + GroupPadL, _compareToggle.Y,
            labelW + 2, _compareToggle.Height);
        DrawToolbarLabel(g, CompareLabel, labelRect, ToolbarTransparent ? Color.White : ChromeText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        // WinUI ToggleSwitch: 40x20 track, accent when on, gray outline off, 12px knob.
        var track = new Rectangle(
            _compareToggle.Right - GroupPadR - ToggleW,
            _compareToggle.Y + (_compareToggle.Height - ToggleH) / 2,
            ToggleW,
            ToggleH);
        if (_showCompare)
        {
            using var trackFill = new SolidBrush(ChromeAccent);
            using var trackPath = RoundedRect(track, track.Height / 2);
            g.FillPath(trackFill, trackPath);
        }
        else if (ToolbarTransparent)
        {
            // No backdrop behind the bar — use a dark glass track with a light outline.
            using var trackFill = new SolidBrush(Color.FromArgb(150, 24, 24, 24));
            using var trackPath = RoundedRect(track, track.Height / 2);
            g.FillPath(trackFill, trackPath);
            using var trackPen = new Pen(Color.FromArgb(150, 255, 255, 255), 1f);
            using var trackOutline = RoundedRect(track, track.Height / 2);
            g.DrawPath(trackPen, trackOutline);
        }
        else
        {
            using var trackFill = new SolidBrush(ToggleOffFill);
            using var trackPath = RoundedRect(track, track.Height / 2);
            g.FillPath(trackFill, trackPath);
            using var trackPen = new Pen(ToggleOffStroke, 1f);
            using var trackOutline = RoundedRect(track, track.Height / 2);
            g.DrawPath(trackPen, trackOutline);
        }

        const int pad = 4;
        var knob = ToggleH - pad * 2;
        var knobX = _showCompare ? track.Right - pad - knob : track.X + pad;
        using var knobBrush = new SolidBrush(_showCompare || ToolbarTransparent ? Color.White : ToggleOffKnob);
        g.FillEllipse(knobBrush, new Rectangle(knobX, track.Y + pad, knob, knob));
    }

    private void DrawActionButton(Graphics g, Rectangle button, string label, bool primary)
    {
        if (button.IsEmpty) return;

        var hovered = _hoverControl == (primary ? HoverOpen : HoverCopy);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        if (primary)
        {
            using var fill = new SolidBrush(hovered ? ChromeAccentHover : ChromeAccent);
            using var path = RoundedRect(button, 4);
            g.FillPath(fill, path);
            TextRenderer.DrawText(g, label, _chromeFont, button, Color.White, flags);
            return;
        }

        if (hovered)
        {
            using var fill = new SolidBrush(ToolbarTransparent ? Color.FromArgb(72, 0, 0, 0) : ChromeHover);
            using var path = RoundedRect(button, 4);
            g.FillPath(fill, path);
        }
        DrawToolbarLabel(g, label, button, ToolbarTransparent ? Color.White : ChromeText, flags);
    }

    private int MeasureActionButtonWidth(string label)
        => MeasureLabelWidth(label) + ActionBtnPadX * 2;

    private int MeasureLabelWidth(string label)
    {
        // TextRenderer under-measures CJK with NoPadding; MeasureString is reliable.
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var size = g.MeasureString(label, _chromeFont);
        return Math.Max(26, (int)Math.Ceiling(size.Width) + 2);
    }

    private int MeasureCompareToggleWidth()
        => GroupPadL + (_compareLabelWidth ??= MeasureLabelWidth(CompareLabel)) + ToggleGap + ToggleW + GroupPadR;

    private void LayoutToolbar(out Rectangle compareToggle, out Rectangle copyButton, out Rectangle openButton)
    {
        compareToggle = Rectangle.Empty;
        copyButton = Rectangle.Empty;
        openButton = Rectangle.Empty;
        _toolbarCard = Rectangle.Empty;
        if (_selection.IsEmpty) return;

        var compareW = MeasureCompareToggleWidth();
        var copyW = MeasureActionButtonWidth(CopyLabel);
        var openW = MeasureActionButtonWidth(OpenLabel);
        const int divW = 1;
        var totalW = ToolbarPadX + compareW + DividerMargin * 2 + divW
                     + copyW + ActionBtnGap + openW + ToolbarPadX;
        const int totalH = ToolbarH;

        // 气泡在选区上方时，若锚在气泡底会压住原文（用户截图里的「对比」挡字）。
        // 一律放到选区与气泡两者的下方空隙。
        var stackBottom = _selection.Bottom;
        var stackTop = _selection.Y;
        if (!_translationCard.IsEmpty)
        {
            stackBottom = Math.Max(stackBottom, _translationCard.Bottom);
            stackTop = Math.Min(stackTop, _translationCard.Y);
        }

        var y = stackBottom + ToolbarGap;
        if (y + totalH > Height - 4)
            y = Math.Max(4, stackTop - totalH - ToolbarGap);

        var x = Math.Clamp(_selection.X, 4, Math.Max(4, Width - totalW - 4));
        void Place(out Rectangle cmp, out Rectangle cp, out Rectangle op, out Rectangle card)
        {
            card = new Rectangle(x, y, totalW, totalH);
            var innerY = y + (totalH - ActionBtnHeight) / 2;
            cmp = new Rectangle(x + ToolbarPadX, innerY, compareW, ActionBtnHeight);
            cp = new Rectangle(cmp.Right + DividerMargin * 2 + divW, innerY, copyW, ActionBtnHeight);
            op = new Rectangle(cp.Right + ActionBtnGap, innerY, openW, ActionBtnHeight);
        }

        Place(out compareToggle, out copyButton, out openButton, out var card);

        // 最后一道：仍与选区/气泡相交则强制挪到两者下方（或上方兜底）。
        var blocked = _selection;
        if (!_translationCard.IsEmpty)
            blocked = Rectangle.Union(blocked, _translationCard);
        if (card.IntersectsWith(blocked))
        {
            y = stackBottom + ToolbarGap;
            if (y + totalH > Height - 4)
                y = Math.Max(4, stackTop - totalH - ToolbarGap);
            Place(out compareToggle, out copyButton, out openButton, out card);
        }

        _toolbarCard = card;
    }

    private void LayoutToolbar(out Rectangle compareToggle, out Rectangle copyButton)
        => LayoutToolbar(out compareToggle, out copyButton, out _);

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var r = Math.Max(0, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2));
        if (r <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }
        var d = r * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private Rectangle LayoutTranslationCard()
    {
        if (_selection.IsEmpty) return Rectangle.Empty;
        var h = _translationCardHeight;
        var w = IdealCardWidth();
        var x = Math.Clamp(_selection.X, 4, Math.Max(4, Width - w - 4));
        // 有道：优先贴在选区上方，放不下再落到下方。
        var gap = IsThinCompareLine() ? 6 : CardGap;
        var yAbove = _selection.Y - h - gap;
        var yBelow = _selection.Bottom + gap;
        var y = yAbove >= 4 ? yAbove : Math.Min(yBelow, Height - h - 4);
        if (y < 4) y = 4;
        return new Rectangle(x, y, w, h);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (_failed && e.Button == MouseButtons.Left)
        {
            if (FailureRetryRect().Contains(e.Location)) RetryFailure();
            else if (FailureCancelRect().Contains(e.Location)) Finish(CaptureOverlayResultKind.Cancelled);
            return;
        }
        if (e.Button == MouseButtons.Right)
        {
            Finish(CaptureOverlayResultKind.Cancelled);
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        _dragOrigin = e.Location;
        _selectionChanged = false;

        if (_showingResult)
        {
            LayoutToolbar(out _compareToggle, out _copyButton, out _openMainButton);
            if (!_copyButton.IsEmpty && _copyButton.Contains(e.Location))
            {
                CopyTranslationOnly();
                return;
            }
            if (!_openMainButton.IsEmpty && _openMainButton.Contains(e.Location))
            {
                OpenInMainWindow();
                return;
            }

            if (!_compareToggle.IsEmpty && _compareToggle.Contains(e.Location))
            {
                _showCompare = !_showCompare;
                CompareOverlayChanged?.Invoke(_showCompare);
                Invalidate();
                Update();
                return;
            }

            var handle = HitTestHandle(e.Location, _selection);
            if (handle >= 0)
            {
                _dragMode = DragMode.ResizeSelection;
                _activeHandle = handle;
                _dragStartSelection = _selection;
                return;
            }

            if (_selection.Contains(e.Location))
            {
                _dragMode = DragMode.MoveSelection;
                _dragStartSelection = _selection;
                Cursor = Cursors.SizeAll;
                return;
            }

            _dragMode = DragMode.Reselect;
            _showingResult = false;
            _selecting = true;
            _start = e.Location;
            _selection = new Rectangle(e.Location, Size.Empty);
            Cursor = Cursors.Cross;
            Invalidate();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _dragMode = DragMode.None;
        _selecting = true;
        _start = e.Location;
        _selection = new Rectangle(e.Location, Size.Empty);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverControl == HoverNone) return;
        _hoverControl = HoverNone;
        if (!_toolbarCard.IsEmpty)
            Invalidate(InflateRect(_toolbarCard, 12));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragMode == DragMode.MoveSelection)
        {
            var dx = e.X - _dragOrigin.X;
            var dy = e.Y - _dragOrigin.Y;
            if (dx != 0 || dy != 0) _selectionChanged = true;
            var next = _dragStartSelection;
            next.Offset(dx, dy);
            next = ClampToForm(next);
            if (next != _selection)
            {
                var before = _selection;
                _selection = next;
                InvalidateSelectionChange(before, _selection);
            }
            return;
        }

        if (_dragMode == DragMode.ResizeSelection)
        {
            if (e.Location != _dragOrigin) _selectionChanged = true;
            var next = ResizeFromHandle(_dragStartSelection, _activeHandle, e.Location);
            if (next != _selection)
            {
                var before = _selection;
                _selection = next;
                InvalidateSelectionChange(before, _selection);
            }
            return;
        }

        if (_showingResult && _dragMode == DragMode.None)
        {
            LayoutToolbar(out _compareToggle, out _copyButton, out _openMainButton);
            var hover = HoverNone;
            if (!_compareToggle.IsEmpty && _compareToggle.Contains(e.Location)) hover = HoverCompare;
            else if (!_copyButton.IsEmpty && _copyButton.Contains(e.Location)) hover = HoverCopy;
            else if (!_openMainButton.IsEmpty && _openMainButton.Contains(e.Location)) hover = HoverOpen;
            if (hover != _hoverControl)
            {
                _hoverControl = hover;
                if (!_toolbarCard.IsEmpty)
                    Invalidate(InflateRect(_toolbarCard, 12));
            }

            if (hover != HoverNone)
            {
                Cursor = Cursors.Hand;
                return;
            }

            var handle = HitTestHandle(e.Location, _selection);
            Cursor = handle >= 0
                ? CursorForHandle(handle)
                : (_selection.Contains(e.Location) ? Cursors.SizeAll : Cursors.Default);
            return;
        }

        if (!_selecting || _start is null) return;
        var sel = NormalizeRect(_start.Value, e.Location);
        if (sel != _selection)
        {
            var before = _selection;
            _selection = sel;
            InvalidateSelectionChange(before, _selection);
        }
    }

    private void InvalidateSelectionChange(Rectangle before, Rectangle after)
    {
        const int pad = HandleRadius + 4;
        var dirty = Rectangle.Union(InflateRect(before, pad), InflateRect(after, pad));
        if (_selecting || _dragMode is DragMode.MoveSelection or DragMode.ResizeSelection)
        {
            // Repaint both the old and new pixel-size chip positions (it floats above the selection).
            var oldBadge = SizeBadgeBounds(before);
            var newBadge = SizeBadgeBounds(after);
            if (!oldBadge.IsEmpty) dirty = Rectangle.Union(dirty, InflateRect(oldBadge, 6));
            if (!newBadge.IsEmpty) dirty = Rectangle.Union(dirty, InflateRect(newBadge, 6));
        }
        if (_showingResult || _translationCardHeight > 0)
        {
            var band = Math.Max(_translationCardHeight + CardGap + 4, 40);
            dirty = Rectangle.Union(dirty, new Rectangle(before.X, before.Bottom, Math.Max(1, before.Width), band));
            dirty = Rectangle.Union(dirty, new Rectangle(after.X, after.Bottom, Math.Max(1, after.Width), band));
            dirty = Rectangle.Union(dirty, new Rectangle(before.X, before.Y - band, Math.Max(1, before.Width), band));
            dirty = Rectangle.Union(dirty, new Rectangle(after.X, after.Y - band, Math.Max(1, after.Width), band));
            LayoutToolbar(out var compare, out var copy, out var open);
            if (!_toolbarCard.IsEmpty)
                dirty = Rectangle.Union(dirty, InflateRect(_toolbarCard, 12));
        }
        dirty.Intersect(ClientRectangle);
        if (!dirty.IsEmpty) Invalidate(dirty);
        if (_showingResult)
        {
            Invalidate(new Rectangle(0, 0, Width, 48));
            Invalidate(new Rectangle(0, Math.Max(0, Height - 48), Width, 48));
        }
    }

    /// <summary>Toolbar「仅复制译文」: clipboard-only, never opens the main window.</summary>
    private void CopyTranslationOnly()
    {
        var text = _targetText.Trim();
        if (string.IsNullOrWhiteSpace(text))
            text = string.Join("\n", _pairs
                .Select(p => p.Target)
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (string.IsNullOrWhiteSpace(text))
            text = string.Join("\n", _pairs
                .Select(p => !string.IsNullOrWhiteSpace(p.Source) ? p.Source : p.Target)
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        text = text.Trim();
        OcrTextForMain = text;
        if (text.Length == 0)
        {
            ShowToast("没有可复制的译文");
            return;
        }

        // Keep the result open on failure so a clipboard-busy error is visible and retryable.
        var writer = ClipboardWriterForTests ?? TrySetClipboardText;
        if (!writer(text))
        {
            ShowToast("复制失败：剪贴板被占用，请重试");
            return;
        }

        // Carry the copied text in the result — the host reports「未识别到文字」when it is null.
        Result = new CaptureOverlayResult
        {
            Kind = CaptureOverlayResultKind.ClipboardDone,
            ClipboardText = text,
        };
        Cursor = Cursors.Default;
        Cursor.Current = Cursors.Default;
        Close();
    }

    private static bool TrySetClipboardText(string text)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                // Another process may hold the clipboard for a few ms — retry before giving up.
                if (attempt < 2) Thread.Sleep(50);
            }
        }
        return false;
    }

    private void ShowToast(string message)
    {
        _statusText = message;
        Invalidate();
        Update();
    }

    /// <summary>Toolbar「在主窗口打开」: send source + translation to MainPage without touching the clipboard.</summary>
    private void OpenInMainWindow()
    {
        // Prefer OCR source; some Youdao regions only fill Target for technical terms.
        var text = string.Join("\n", _pairs
            .Select(p => !string.IsNullOrWhiteSpace(p.Source) ? p.Source : p.Target)
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (string.IsNullOrWhiteSpace(text))
            text = _targetText;
        OcrTextForMain = string.IsNullOrWhiteSpace(text) ? "" : text.Trim();
        Finish(CaptureOverlayResultKind.SendToMain);
    }

    private static Rectangle InflateRect(Rectangle r, int pad)
    {
        if (r.IsEmpty) return r;
        r.Inflate(pad, pad);
        return r;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;

        if (_dragMode is DragMode.MoveSelection or DragMode.ResizeSelection)
        {
            _dragMode = DragMode.None;
            _activeHandle = -1;
            Cursor = Cursors.Default;

            if (_selectionChanged && _selection.Width >= MinSelection && _selection.Height >= MinSelection)
            {
                _showingResult = false;
                Result = new CaptureOverlayResult
                {
                    Kind = CaptureOverlayResultKind.Selection,
                    Selection = _selection,
                };
            }
            else
            {
                Invalidate();
            }
            return;
        }

        if (_dragMode == DragMode.Reselect || _selecting)
        {
            _selecting = false;
            _dragMode = DragMode.None;
            if (_selection.Width < MinSelection || _selection.Height < MinSelection)
            {
                Finish(CaptureOverlayResultKind.Cancelled);
                return;
            }

            Result = new CaptureOverlayResult
            {
                Kind = CaptureOverlayResultKind.Selection,
                Selection = _selection,
            };
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_failed && e.KeyCode == Keys.Enter)
        {
            RetryFailure();
            e.Handled = true;
            return;
        }
        if (_showingResult && e.KeyCode == Keys.C && e.Control)
        {
            var text = e.Shift ? _targetText : string.Join("\n", _pairs.Select(p => p.Source)
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!string.IsNullOrWhiteSpace(text))
            {
                var writer = ClipboardWriterForTests ?? TrySetClipboardText;
                if (writer(text))
                {
                    Result = new CaptureOverlayResult { Kind = CaptureOverlayResultKind.ClipboardDone, ClipboardText = text };
                    Close();
                }
                else
                {
                    ShowToast("复制失败：剪贴板被占用，请重试");
                }
            }
            e.SuppressKeyPress = true;
            return;
        }
        if (_showingResult && e.KeyCode == Keys.C && !e.Control && !e.Alt && !e.Shift)
        {
            ShowCompareOverlay = !_showCompare;
            CompareOverlayChanged?.Invoke(_showCompare);
            e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.Escape)
        {
            Finish(CaptureOverlayResultKind.Cancelled);
            e.Handled = true;
        }
    }

    private void RetryFailure()
    {
        _failed = false;
        Result = new CaptureOverlayResult { Kind = CaptureOverlayResultKind.Selection, Selection = _selection };
        Invalidate();
    }

    public void Finish(CaptureOverlayResultKind kind)
    {
        StopLoadingSpinner();
        Result = new CaptureOverlayResult { Kind = kind };
        Cursor = Cursors.Default;
        Cursor.Current = Cursors.Default;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _loadingTimer?.Stop();
            _loadingTimer?.Dispose();
            _screen.Dispose();
            _dimmed.Dispose();
            _resultImage?.Dispose();
            _chromeFont.Dispose();
            _captionFont.Dispose();
            _keycapFont.Dispose();
            _sizeBadgeFont.Dispose();
            _resultFont.Dispose();
            _resultText.Dispose();
            _handleFill.Dispose();
            _accentPen.Dispose();
            _handleOutline.Dispose();
        }
        base.Dispose(disposing);
    }

    private Rectangle ClampToForm(Rectangle r)
    {
        var w = Math.Min(r.Width, Width);
        var h = Math.Min(r.Height, Height);
        var x = Math.Clamp(r.X, 0, Math.Max(0, Width - w));
        var y = Math.Clamp(r.Y, 0, Math.Max(0, Height - h));
        return new Rectangle(x, y, w, h);
    }

    private static IEnumerable<Point> EnumerateHandles(Rectangle bounds)
    {
        var midX = bounds.X + bounds.Width / 2;
        var midY = bounds.Y + bounds.Height / 2;
        yield return new Point(bounds.Left, bounds.Top);
        yield return new Point(midX, bounds.Top);
        yield return new Point(bounds.Right, bounds.Top);
        yield return new Point(bounds.Right, midY);
        yield return new Point(bounds.Right, bounds.Bottom);
        yield return new Point(midX, bounds.Bottom);
        yield return new Point(bounds.Left, bounds.Bottom);
        yield return new Point(bounds.Left, midY);
    }

    private static Rectangle HandleRect(Point center)
        => new(center.X - HandleRadius, center.Y - HandleRadius, HandleRadius * 2, HandleRadius * 2);

    private int HitTestHandle(Point p, Rectangle bounds)
    {
        if (bounds.IsEmpty) return -1;
        var i = 0;
        foreach (var h in EnumerateHandles(bounds))
        {
            var hit = HandleRect(h);
            hit.Inflate(3, 3);
            if (hit.Contains(p)) return i;
            i++;
        }
        return -1;
    }

    private static Cursor CursorForHandle(int handle) => handle switch
    {
        0 or 4 => Cursors.SizeNWSE,
        1 or 5 => Cursors.SizeNS,
        2 or 6 => Cursors.SizeNESW,
        3 or 7 => Cursors.SizeWE,
        _ => Cursors.Default,
    };

    private Rectangle ResizeFromHandle(Rectangle start, int handle, Point mouse)
    {
        var left = start.Left;
        var top = start.Top;
        var right = start.Right;
        var bottom = start.Bottom;

        switch (handle)
        {
            case 0: left = mouse.X; top = mouse.Y; break;
            case 1: top = mouse.Y; break;
            case 2: right = mouse.X; top = mouse.Y; break;
            case 3: right = mouse.X; break;
            case 4: right = mouse.X; bottom = mouse.Y; break;
            case 5: bottom = mouse.Y; break;
            case 6: left = mouse.X; bottom = mouse.Y; break;
            case 7: left = mouse.X; break;
        }

        var rect = NormalizeRect(new Point(left, top), new Point(right, bottom));
        if (rect.Width < MinSelection) rect.Width = MinSelection;
        if (rect.Height < MinSelection) rect.Height = MinSelection;
        return ClampToForm(rect);
    }

    private static Bitmap CreateDimmed(Bitmap source)
    {
        var bmp = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.DrawImage(source, 0, 0, source.Width, source.Height);
        using var overlay = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
        g.FillRectangle(overlay, 0, 0, bmp.Width, bmp.Height);
        return bmp;
    }

    private static Rectangle NormalizeRect(Point a, Point b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        var w = Math.Abs(a.X - b.X);
        var h = Math.Abs(a.Y - b.Y);
        return new Rectangle(x, y, w, h);
    }

}
