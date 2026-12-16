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
}

public sealed class CaptureOverlayResult
{
    public CaptureOverlayResultKind Kind { get; init; }
    public Rectangle Selection { get; init; }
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
    private const int ToggleW = 36;
    private const int ToggleH = 20;
    private const int ToggleGap = 6;
    private const int ToolbarGap = 10;
    private const int CopyBtnSize = 26;
    private const int CardRadius = 10;
    private const float ResultFontSize = 15.5f;
    private const string CompareLabel = "对比";
    private readonly Font _toggleLabelFont = new("Microsoft YaHei UI", 9f, FontStyle.Regular);

    private readonly Bitmap _screen;
    private readonly Bitmap _dimmed;
    private readonly Font _uiFont = new("Segoe UI", 11f, FontStyle.Regular);
    private readonly Font _resultFont = new("Microsoft YaHei UI", ResultFontSize, FontStyle.Regular);
    private readonly SolidBrush _whiteBrush = new(Color.White);
    private readonly SolidBrush _resultText = new(Color.FromArgb(255, 28, 28, 30));
    private readonly SolidBrush _statusBg = new(Color.FromArgb(200, 32, 32, 32));
    private readonly SolidBrush _handleFill = new(Color.FromArgb(0, 120, 212));
    private readonly SolidBrush _toggleOnBg = new(Color.FromArgb(0x52, 0xC4, 0x1A));
    private readonly SolidBrush _toggleOffBg = new(Color.FromArgb(0xBF, 0xBF, 0xBF));
    private readonly SolidBrush _toggleThumb = new(Color.White);
    private readonly Pen _accentPen = new(Color.FromArgb(0, 120, 212), 2);
    private readonly Pen _handleOutline = new(Color.White, 1.5f);
    private readonly StringFormat _centerFormat = new()
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
    };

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
    private bool _showCompare = false;
    private bool _copyDone;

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

    public void ShowLoading(string text = "翻译中…")
    {
        _statusText = text;
        _showingResult = false;
        _resultImage?.Dispose();
        _resultImage = null;
        _targetText = "";
        _pairs = [];
        Result = null;
        Cursor = Cursors.Cross;
        Invalidate();
        Update();
    }

    public void AwaitNextSelection()
    {
        Result = null;
        _showingResult = false;
        Cursor = Cursors.Cross;
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Test hook: set the capture selection without mouse input.</summary>
    internal void SetSelectionForTests(Rectangle selection)
        => _selection = selection;

    /// <summary>Test hook: measured translation card height after ShowTranslatedResult.</summary>
    internal int TranslationCardHeightForTests => _translationCardHeight;

    /// <summary>Test hook: laid-out translation card width.</summary>
    internal int TranslationCardWidthForTests => LayoutTranslationCard().Width;

    /// <summary>Test hook: laid-out translation card bounds.</summary>
    internal Rectangle TranslationCardForTests => LayoutTranslationCard();

    /// <summary>Test hook: compare/copy toolbar after layout (STA).</summary>
    internal (Rectangle Compare, Rectangle Copy) ToolbarForTests()
    {
        _translationCard = LayoutTranslationCard();
        LayoutToolbar(out var compare, out var copy);
        return (compare, copy);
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

    public void ShowTranslatedResult(byte[]? jpegBytes, IReadOnlyList<TranslationPair>? pairs = null)
    {
        var list = pairs?.Where(p => !string.IsNullOrWhiteSpace(p.Source) || !string.IsNullOrWhiteSpace(p.Target)).ToList()
                   ?? [];
        _pairs = list;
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
        _copyDone = false;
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
        }

        if (!string.IsNullOrEmpty(_statusText))
        {
            var rect = _selection.IsEmpty
                ? new Rectangle(Width / 2 - 80, Height / 2 - 20, 160, 40)
                : new Rectangle(_selection.X, Math.Max(0, _selection.Y - 36), Math.Max(120, _selection.Width), 32);
            g.FillRectangle(_statusBg, rect);
            g.DrawString(_statusText, _uiFont, _whiteBrush, rect, _centerFormat);
        }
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
        LayoutToolbar(out _compareToggle, out _copyButton);
        DrawCompareToggle(g);
        DrawCopyButton(g);
    }

    private void DrawTranslationInSelection(Graphics g)
    {
        // 先铺原图像素，再尽量「原地换字」（有道感）；贴图/白纱仅作退路。
        g.DrawImage(_screen, 0, 0, Width, Height);

        var thin = _selection.Height <= 48;
        var skipImage = _resultImage is null || LayoutImageHeuristics.ShouldSkip(_resultImage);
        var canStretchImage = _resultImage is not null
            && !thin
            && _resultImage.Height > 0
            && _selection.Height >= _resultImage.Height * 0.45
            && !skipImage;

        if (canStretchImage)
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
    /// 对比气泡：不透原文的毛玻璃底 + 译文墨色，贴在选区上方。
    /// </summary>
    private void DrawCompareCard(Graphics g, Rectangle card)
    {
        var (_, ink, _, _) = SampleComparePalette();
        var thinUi = !_selection.IsEmpty && _selection.Height <= 36;
        var radius = thinUi ? 6 : CardRadius;

        DrawFrostedGlassCard(g, card, radius);
        // Clip so translation glyphs cannot spill into the selection under the tip.
        var state = g.Save();
        using (var path = RoundedRect(card, radius))
            g.SetClip(path, CombineMode.Replace);
        DrawLaidOutTranslation(g, card, fillSelection: false, ink);
        g.Restore(state);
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

        // Wallpaper from the selection ring — never the card rect (often still full of source glyphs).
        var bg = NativeTextReplace.SampleBackground(_screen, _selection, _selection);
        var frostA = 236;
        using (var baseFill = new SolidBrush(Color.FromArgb(frostA, bg.R, bg.G, bg.B)))
            g.FillRectangle(baseFill, card);
        using (var veil = new SolidBrush(Color.FromArgb(200, 252, 252, 255)))
            g.FillRectangle(veil, card);

        g.Restore(state);

        using var borderPen = new Pen(Color.FromArgb(180, 255, 255, 255), 1.2f);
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
            // Region chips only on the compare card, and only when the layout image looks real.
            var regionCount = _pairs.Count(p => p.Bounds is not null && !string.IsNullOrWhiteSpace(p.Target));
            if (!fillSelection && !thin && !skipImage && regionCount >= 2 && TryDrawRegionTexts(g, dest, ink))
                return;
            DrawPlainTranslation(g, dest, thin, ink);
            return;
        }

        if (canStretchImage)
            DrawLayoutImage(g, dest);
    }

    private void DrawLayoutImage(Graphics g, Rectangle dest)
    {
        var old = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SetClip(dest, CombineMode.Replace);
        g.DrawImage(_resultImage!, dest, new Rectangle(0, 0, _resultImage!.Width, _resultImage.Height), GraphicsUnit.Pixel);
        g.ResetClip();
        g.InterpolationMode = old;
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

    private bool TryDrawRegionTexts(Graphics g, Rectangle dest, Color? ink = null)
    {
        var regions = _pairs.Where(p => p.Bounds is not null && !string.IsNullOrWhiteSpace(p.Target)).ToList();
        if (regions.Count == 0) return false;

        var srcW = Math.Max(1, _selection.Width);
        var srcH = Math.Max(1, _selection.Height);
        var (_, chipInk, _, _) = SampleComparePalette();
        var textColor = ink ?? chipInk;

        using var format = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisWord,
            FormatFlags = StringFormatFlags.LineLimit,
        };
        using var fillBrush = new SolidBrush(Color.White);
        using var textBrush = new SolidBrush(textColor);

        foreach (var pair in regions)
        {
            var b = pair.Bounds!;
            var rx = dest.X + (int)Math.Round(b.X * dest.Width / srcW);
            var ry = dest.Y + (int)Math.Round(b.Y * dest.Height / srcH);
            var rw = Math.Max(10, (int)Math.Round(b.Width * dest.Width / srcW));
            var rh = Math.Max(12, (int)Math.Round(b.Height * dest.Height / srcH));
            var box = Rectangle.Intersect(dest, new Rectangle(rx, ry, rw, rh));
            if (box.Width <= 0 || box.Height <= 0) continue;

            using (var path = RoundedRect(box, Math.Min(6, Math.Min(box.Width, box.Height) / 3)))
                g.FillPath(fillBrush, path);
            var pad = Math.Max(3, Math.Min(8, Math.Min(box.Width, box.Height) / 5));
            var textRect = Rectangle.Inflate(box, -pad, -pad);
            if (textRect.Width <= 0 || textRect.Height <= 0) textRect = box;

            var fontSize = Math.Clamp(textRect.Height * 0.58f, 11f, 18f);
            using var font = new Font(_resultFont.FontFamily, fontSize, FontStyle.Regular);
            g.DrawString(pair.Target, font, textBrush, textRect, format);
        }

        return true;
    }

    private bool IsThinCompareLine()
        => !_selection.IsEmpty && _selection.Height <= 40;

    /// <summary>
    /// 按选区估字号（Pixel）：矮行跟行高走；多行块按行高估；整体再放大 10%。
    /// </summary>
    private float ComparePixelFontSize()
    {
        float px;
        if (_selection.IsEmpty)
            px = 15f;
        else if (_selection.Height <= 40)
            px = Math.Clamp(_selection.Height * 0.78f, 11f, 22f);
        else
        {
            // 多行原文：用选区高度反推行高，让译文换行行数接近原文。
            var estLines = Math.Max(2, (_selection.Height + 6) / 20);
            var lineH = (float)_selection.Height / estLines;
            px = Math.Clamp(lineH * 0.72f, 12f, 17f);
        }

        return px * 1.10f;
    }

    private (Color Fill, Color Ink, Color Border, Color Shadow) SampleComparePalette()
    {
        var sampleBox = _selection;
        foreach (var p in _pairs)
        {
            if (p.Bounds is null) continue;
            var b = p.Bounds;
            var box = Rectangle.Intersect(
                _selection,
                new Rectangle(
                    _selection.X + (int)Math.Round(b.X),
                    _selection.Y + (int)Math.Round(b.Y),
                    Math.Max(8, (int)Math.Round(b.Width)),
                    Math.Max(10, (int)Math.Round(b.Height))));
            if (box.Width > 0 && box.Height > 0)
            {
                sampleBox = box;
                break;
            }
        }

        var bg = NativeTextReplace.SampleBackground(_screen, _selection, sampleBox);
        var ink = NativeTextReplace.SampleInkOrContrast(_screen, sampleBox, bg);
        // 墨色跟原文；底板改由 DrawFrostedGlassCard 画毛玻璃。
        return (
            Color.FromArgb(168, 252, 252, 255),
            ink,
            Color.FromArgb(160, 255, 255, 255),
            Color.FromArgb(40, 0, 0, 0));
    }

    private int MeasureTranslationHeight()
    {
        // Prefer text height — image-aspect cards from blank Youdao JPEGs grew into huge white slabs.
        // Cap by screen, never by thin selection height (字幕行框会把长译文裁成省略号).
        if (!string.IsNullOrWhiteSpace(_targetText))
        {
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

            var minH = thinUi ? Math.Max(22, _selection.Height) : 52;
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
        return Math.Clamp(Math.Max(baseW, need), baseW, Math.Min(maxW, 420));
    }

    private Font CreateCompareMeasureFont()
        => CreateCompareDrawFont();

    private Font CreateCompareDrawFont()
        => new(
            _resultFont.FontFamily,
            ComparePixelFontSize(),
            FontStyle.Regular,
            GraphicsUnit.Pixel);

    private void DrawCompareToggle(Graphics g)
    {
        if (_compareToggle.IsEmpty) return;

        var labelW = MeasureLabelWidth(CompareLabel);
        var labelRect = new Rectangle(_compareToggle.X, _compareToggle.Y, labelW, ToggleH);
        var track = new Rectangle(
            _compareToggle.X + labelW + ToggleGap,
            _compareToggle.Y,
            ToggleW,
            ToggleH);

        // Soft dark chip behind the two characters so they stay readable.
        using (var labelBg = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
        using (var labelPath = RoundedRect(Rectangle.Inflate(labelRect, 4, 0), ToggleH / 2))
            g.FillPath(labelBg, labelPath);

        using var nearCenter = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoClip | StringFormatFlags.NoWrap,
        };
        g.DrawString(CompareLabel, _toggleLabelFont, _whiteBrush, labelRect, nearCenter);

        var trackBg = _showCompare ? _toggleOnBg : _toggleOffBg;
        using (var trackPath = RoundedRect(track, track.Height / 2))
            g.FillPath(trackBg, trackPath);

        const int pad = 2;
        var thumbSize = ToggleH - pad * 2;
        var thumbX = _showCompare
            ? track.Right - pad - thumbSize
            : track.X + pad;
        g.FillEllipse(_toggleThumb, new Rectangle(thumbX, track.Y + pad, thumbSize, thumbSize));
    }

    private void DrawCopyButton(Graphics g)
    {
        if (_copyButton.IsEmpty) return;

        using (var bg = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
        using (var path = RoundedRect(_copyButton, CopyBtnSize / 2))
            g.FillPath(bg, path);

        var pad = 5;
        var icon = Rectangle.Inflate(_copyButton, -pad, -pad);
        using var pen = new Pen(Color.White, 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };

        if (_copyDone)
        {
            // Checkmark
            var x0 = icon.X + icon.Width * 0.15f;
            var y0 = icon.Y + icon.Height * 0.52f;
            var x1 = icon.X + icon.Width * 0.40f;
            var y1 = icon.Y + icon.Height * 0.75f;
            var x2 = icon.X + icon.Width * 0.85f;
            var y2 = icon.Y + icon.Height * 0.28f;
            g.DrawLines(pen, [new PointF(x0, y0), new PointF(x1, y1), new PointF(x2, y2)]);
            return;
        }

        // Lucide-style copy: back page + front page
        var back = new RectangleF(
            icon.X + icon.Width * 0.28f,
            icon.Y,
            icon.Width * 0.72f,
            icon.Height * 0.72f);
        var front = new RectangleF(
            icon.X,
            icon.Y + icon.Height * 0.28f,
            icon.Width * 0.72f,
            icon.Height * 0.72f);
        var r = Math.Max(1.5f, icon.Width * 0.12f);
        DrawRoundRectStroke(g, pen, back, r);
        DrawRoundRectStroke(g, pen, front, r);
    }

    private static void DrawRoundRectStroke(Graphics g, Pen pen, RectangleF bounds, float radius)
    {
        using var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.DrawPath(pen, path);
    }

    private int MeasureLabelWidth(string label)
    {
        // TextRenderer under-measures CJK with NoPadding; MeasureString is reliable.
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var size = g.MeasureString(label, _toggleLabelFont);
        return Math.Max(36, (int)Math.Ceiling(size.Width) + 2);
    }

    private int MeasureCompareToggleWidth()
        => MeasureLabelWidth(CompareLabel) + ToggleGap + ToggleW + 8; // +8 for label chip inflate

    private void LayoutToolbar(out Rectangle compareToggle, out Rectangle copyButton)
    {
        compareToggle = Rectangle.Empty;
        copyButton = Rectangle.Empty;
        if (_selection.IsEmpty) return;

        var compareW = MeasureCompareToggleWidth();
        const int gap = 8;
        var totalW = compareW + gap + CopyBtnSize;
        var totalH = Math.Max(ToggleH, CopyBtnSize);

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
        compareToggle = new Rectangle(x, y + (totalH - ToggleH) / 2, compareW, ToggleH);
        copyButton = new Rectangle(x + compareW + gap, y + (totalH - CopyBtnSize) / 2, CopyBtnSize, CopyBtnSize);

        // 最后一道：仍与选区/气泡相交则强制挪到两者下方（或上方兜底）。
        var bar = Rectangle.Union(compareToggle, copyButton);
        var blocked = _selection;
        if (!_translationCard.IsEmpty)
            blocked = Rectangle.Union(blocked, _translationCard);
        if (bar.IntersectsWith(blocked))
        {
            y = stackBottom + ToolbarGap;
            if (y + totalH > Height - 4)
                y = Math.Max(4, stackTop - totalH - ToolbarGap);
            compareToggle = new Rectangle(x, y + (totalH - ToggleH) / 2, compareW, ToggleH);
            copyButton = new Rectangle(x + compareW + gap, y + (totalH - CopyBtnSize) / 2, CopyBtnSize, CopyBtnSize);
        }
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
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
            LayoutToolbar(out _compareToggle, out _copyButton);
            if (!_copyButton.IsEmpty && _copyButton.Contains(e.Location))
            {
                CopyOcrText();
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
            LayoutToolbar(out _compareToggle, out _copyButton);
            if ((!_compareToggle.IsEmpty && _compareToggle.Contains(e.Location))
                || (!_copyButton.IsEmpty && _copyButton.Contains(e.Location)))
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
        if (_showingResult || _translationCardHeight > 0)
        {
            var band = Math.Max(_translationCardHeight + CardGap + 4, 40);
            dirty = Rectangle.Union(dirty, new Rectangle(before.X, before.Bottom, Math.Max(1, before.Width), band));
            dirty = Rectangle.Union(dirty, new Rectangle(after.X, after.Bottom, Math.Max(1, after.Width), band));
            dirty = Rectangle.Union(dirty, new Rectangle(before.X, before.Y - band, Math.Max(1, before.Width), band));
            dirty = Rectangle.Union(dirty, new Rectangle(after.X, after.Y - band, Math.Max(1, after.Width), band));
            LayoutToolbar(out var compare, out var copy);
            dirty = Rectangle.Union(dirty, InflateRect(compare, 4));
            dirty = Rectangle.Union(dirty, InflateRect(copy, 4));
        }
        dirty.Intersect(ClientRectangle);
        if (!dirty.IsEmpty) Invalidate(dirty);
    }

    private void CopyOcrText()
    {
        // Prefer OCR source; some Youdao regions only fill Target for technical terms.
        var text = string.Join("\n", _pairs
            .Select(p => !string.IsNullOrWhiteSpace(p.Source) ? p.Source : p.Target)
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (string.IsNullOrWhiteSpace(text))
            text = _targetText;
        OcrTextForMain = string.IsNullOrWhiteSpace(text) ? "" : text.Trim();
        if (!string.IsNullOrWhiteSpace(OcrTextForMain))
        {
            try { Clipboard.SetText(OcrTextForMain); } catch { /* ignore */ }
        }

        _copyDone = true;
        Invalidate(InflateRect(_copyButton, 4));
        Update();
        // Copy stays a clipboard action. Host decides whether to also fill the main pane
        // (and must not force-show a window that was in the tray).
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
        if (e.KeyCode == Keys.Escape)
        {
            Finish(CaptureOverlayResultKind.Cancelled);
            e.Handled = true;
        }
    }

    public void Finish(CaptureOverlayResultKind kind)
    {
        Result = new CaptureOverlayResult { Kind = kind };
        Cursor = Cursors.Default;
        Cursor.Current = Cursors.Default;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _screen.Dispose();
            _dimmed.Dispose();
            _resultImage?.Dispose();
            _uiFont.Dispose();
            _resultFont.Dispose();
            _toggleLabelFont.Dispose();
            _whiteBrush.Dispose();
            _resultText.Dispose();
            _statusBg.Dispose();
            _handleFill.Dispose();
            _toggleOnBg.Dispose();
            _toggleOffBg.Dispose();
            _toggleThumb.Dispose();
            _accentPen.Dispose();
            _handleOutline.Dispose();
            _centerFormat.Dispose();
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
