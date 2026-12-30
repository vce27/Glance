namespace Glance.Core;

public enum TextTranslateEngine
{
    Bing,
    Llm,
}

public enum ProxyMode
{
    None,
    System,
    Custom,
}

/// <summary>有道同款：划词后出图标 / 直接弹释义 / 双击 Ctrl 再弹。</summary>
public enum WordCaptureMode
{
    Icon = 0,
    Auto = 1,
    DoubleCtrl = 2,
}

/// <summary>截屏结果工具条背景：不透明（WinUI 卡片）/ 半透明 / 透明（仅悬浮控件）。</summary>
public enum OverlayToolbarOpacity
{
    Opaque = 0,
    Translucent = 1,
    Transparent = 2,
}

public sealed class LlmConfig
{
    public string BaseUrl { get; set; } = "https://api.openai.com/v1/chat/completions";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "gpt-4o-mini";
}

public sealed class TranslatorSettings
{
    /// <summary>Source language. 「auto」= Youdao-style 英汉互译 detect (flip EN↔ZH).</summary>
    public string FromLang { get; set; } = "auto";
    /// <summary>Preferred target when FromLang is auto; EN/ZH pair flips if it matches the source.</summary>
    public string ToLang { get; set; } = "zh-CHS";
    public bool Autostart { get; set; }
    public string Hotkey { get; set; } = "Ctrl+Shift+X";
    public string CopyHotkey { get; set; } = "Ctrl+Shift+C";
    public TextTranslateEngine TextTranslateEngine { get; set; } = TextTranslateEngine.Bing;
    public LlmConfig LlmConfig { get; set; } = new();
    public string? PopupShortcut { get; set; }
    public ProxyMode ProxyMode { get; set; } = ProxyMode.System;
    public string CustomProxy { get; set; } = "";
    public bool PinOnTop { get; set; }
    /// <summary>light | dark</summary>
    public string UiTheme { get; set; } = "light";
    /// <summary>Check GitHub for Velopack updates after startup (download only when user installs).</summary>
    public bool AutoCheckUpdates { get; set; } = true;
    public bool SaveTranslationHistory { get; set; }
    /// <summary>Show translation compare card under the screenshot selection.</summary>
    /// <summary>对比开：原文+有道同款白气泡（同高/同墨色）；关：选区内原地换字。默认关。</summary>
    public bool ShowCompareOverlay { get; set; } = false;
    /// <summary>截屏结果工具条背景样式（不透明 / 半透明 / 透明）。</summary>
    public OverlayToolbarOpacity ToolbarOpacity { get; set; } = OverlayToolbarOpacity.Opaque;
    /// <summary>Select text in other apps to show a dictionary popup (划词取词).</summary>
    public bool WordCaptureEnabled { get; set; } = true;
    /// <summary>How划词 results appear after a selection.</summary>
    public WordCaptureMode WordCaptureMode { get; set; } = WordCaptureMode.Icon;
    /// <summary>Block Left/Right Win keys while Glance is running (Start menu / Win+ chords).</summary>
    public bool DisableWinKey { get; set; } = false;
}

public sealed class TranslationPair
{
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    /// <summary>Region box in cropped screenshot pixels (Youdao boundingBox). Null if unknown.</summary>
    public TranslationBounds? Bounds { get; set; }
}

public sealed class TranslationBounds
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}

public sealed class TranslationResponse
{
    public string RenderedImageBase64 { get; set; } = "";
    public List<TranslationPair> Pairs { get; set; } = [];
}

public sealed class TextTranslationResult
{
    public string TranslatedText { get; set; } = "";
    /// <summary>Target-side romanization from Bing (Chinese pinyin, Japanese romaji, …).</summary>
    public string Transliteration { get; set; } = "";
}

public enum CaptureMode
{
    Translate,
    CopyText,
}
