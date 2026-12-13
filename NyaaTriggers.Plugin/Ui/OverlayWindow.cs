using System;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace NyaaTriggers.Plugin.Ui;

internal abstract class OverlayWindow : Window
{
    private const ImGuiWindowFlags LockedFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoInputs |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
        ImGuiWindowFlags.NoDocking;

    private const ImGuiWindowFlags UnlockedFlags =
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings |
        ImGuiWindowFlags.NoDocking;

    /// <summary>Ignore geometry jitter.</summary>
    private const float GeometryEpsilon = 0.5f;

    /// <summary>Defer geometry resets until the next visible frame.</summary>
    private bool forceGeometry;

    protected OverlayWindow(string name, Configuration config, ScaledFonts fonts)
        : base(name)
    {
        this.Config = config;
        this.Fonts = fonts;

        // Settings would reopen a closed overlay.
        this.RespectCloseHotkey = false;
        this.ShowCloseButton = false;
        this.DisableWindowSounds = true;
    }

    protected Configuration Config { get; }

    protected ScaledFonts Fonts { get; }

    protected abstract Vector2 StoredPosition { get; set; }

    protected abstract Vector2 StoredSize { get; set; }

    protected abstract float TextScale { get; }

    protected abstract float BgOpacity { get; }

    protected abstract TextEffectStyle TextEffect { get; }

    protected virtual float FadeOpacity => 1.0f;

    /// <summary>Match the opacity slider's visible minimum.</summary>
    private float Fade => Math.Clamp(this.FadeOpacity, 0.05f, 1.0f);

    protected abstract int EffectThickness { get; }

    protected abstract Vector4 EffectColor { get; }

    protected float TextPx { get; private set; }

    protected static float ClampTextScale(float scale) => Math.Clamp(scale, 0.5f, 6.0f);

    public override void PreDraw()
    {
        var locked = this.Config.Locked;
        this.Flags = locked ? LockedFlags : UnlockedFlags;

        ImGui.SetNextWindowBgAlpha(Math.Clamp(this.BgOpacity, 0.0f, 1.0f) * this.Fade);

        // Dalamud scales Size but leaves Position unchanged.
        this.Position = this.StoredPosition;
        this.Size = this.StoredSize / ImGuiHelpers.GlobalScale;

        var condition = locked || this.forceGeometry ? ImGuiCond.Always : ImGuiCond.FirstUseEver;
        this.forceGeometry = false;
        this.PositionCondition = condition;
        this.SizeCondition = condition;
    }

    internal abstract void ResetGeometry();

    protected void ForceGeometry() => this.forceGeometry = true;

    public override void Draw()
    {
        var scale = ClampTextScale(this.TextScale);

        var targetPx = FontBasePixels() * scale;
        this.TextPx = targetPx;

        using (this.UseFont(targetPx))
        {
            // Rows provide their own spacing.
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
            try
            {
                this.DrawBackdrop();
                this.DrawContent();
            }
            finally
            {
                ImGui.PopStyleVar();
            }
        }

        if (!this.Config.Locked)
        {
            this.CaptureGeometry();
        }
    }

    protected abstract void DrawContent();

    /// <summary>Keep sizes stable during font loading and restore nested scales.</summary>
    protected FontScope UseFont(float pixels) => new(this.Fonts.Get(pixels), pixels);

    private static float FontBasePixels()
    {
        var font = ImGui.GetFont();
        return Math.Max(1.0f, font.FontSize * font.Scale * ImGuiHelpers.GlobalScale);
    }

    protected readonly struct FontScope : IDisposable
    {
        private readonly IDisposable? pushed;
        private readonly float restore;

        internal FontScope(IFontHandle? handle, float pixels)
        {
            this.restore = ImGui.GetFontSize() / FontBasePixels();
            this.pushed = handle is { Available: true } ? handle.Push() : null;
            ImGui.SetWindowFontScale(pixels / FontBasePixels());
        }

        public void Dispose()
        {
            try
            {
                this.pushed?.Dispose();
            }
            finally
            {
                ImGui.SetWindowFontScale(this.restore);
            }
        }
    }

    /// <summary>Locked windows disable the ImGui background.</summary>
    private void DrawBackdrop()
    {
        if (!this.Config.Locked || this.BgOpacity <= 0.0f)
        {
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        drawList.AddRectFilled(
            pos,
            pos + size,
            ImGui.GetColorU32(ImGuiCol.WindowBg, Math.Clamp(this.BgOpacity, 0.0f, 1.0f) * this.Fade),
            3.0f);
    }

    /// <summary>Capture drag geometry in memory for the next configuration save.</summary>
    private void CaptureGeometry()
    {
        var position = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();

        if (Vector2.Distance(position, this.StoredPosition) > GeometryEpsilon)
        {
            this.StoredPosition = position;
        }

        if (Vector2.Distance(size, this.StoredSize) > GeometryEpsilon)
        {
            this.StoredSize = size;
        }
    }

    protected uint ToColor(Vector4 rgba) => ImGui.ColorConvertFloat4ToU32(WithAlpha(rgba, this.Fade));

    protected static Vector4 WithAlpha(Vector4 rgba, float alpha)
        => new(rgba.X, rgba.Y, rgba.Z, rgba.W * Math.Clamp(alpha, 0.0f, 1.0f));

    protected static Vector4 Lighten(Vector4 rgba, float amount)
    {
        var t = Math.Clamp(amount, 0.0f, 1.0f);
        return new(
            rgba.X + ((1.0f - rgba.X) * t),
            rgba.Y + ((1.0f - rgba.Y) * t),
            rgba.Z + ((1.0f - rgba.Z) * t),
            rgba.W);
    }

    /// <summary>This gradient cannot follow rounded corners.</summary>
    protected void AddBarFill(
        ImDrawListPtr drawList, Vector2 min, Vector2 max, Vector4 fill, float rounding)
    {
        if (rounding >= 0.5f)
        {
            drawList.AddRectFilled(min, max, ToColor(fill), rounding);
            return;
        }

        var top = ToColor(Lighten(fill, 0.30f));
        var bottom = ToColor(fill);
        drawList.AddRectFilledMultiColor(min, max, top, top, bottom, bottom);

        var sheen = ToColor(WithAlpha(Lighten(fill, 0.75f), fill.W * 0.5f));
        drawList.AddLine(min + new Vector2(0.0f, 0.5f), new Vector2(max.X, min.Y + 0.5f), sheen);
    }

    protected static string Elide(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth)
        {
            return text;
        }

        const string Ellipsis = "…";
        var ellipsisWidth = ImGui.CalcTextSize(Ellipsis).X;
        if (ellipsisWidth > maxWidth) return string.Empty;
        var budget = maxWidth - ellipsisWidth;

        var fits = 0;
        var tooLong = text.Length;
        while (tooLong - fits > 1)
        {
            var mid = fits + ((tooLong - fits) / 2);
            if (ImGui.CalcTextSize(text[..mid]).X <= budget)
            {
                fits = mid;
            }
            else
            {
                tooLong = mid;
            }
        }

        if (fits > 0)
        {
            var starts = StringInfo.ParseCombiningCharacters(text);
            var boundary = Array.BinarySearch(starts, fits);
            if (boundary < 0) fits = starts[~boundary - 1];
        }

        return string.Concat(text.AsSpan(0, fits), Ellipsis);
    }

    protected void DrawStyledText(ImDrawListPtr drawList, Vector2 pos, Vector4 color, string text)
    {
        var alpha = Math.Clamp(color.W, 0.0f, 1.0f);
        var thickness = Math.Clamp(this.EffectThickness, 0, 4);
        var effect = this.EffectColor;
        var effectAlpha = effect.W * alpha * this.Fade;

        if (thickness > 0 && effectAlpha > 0.0f)
        {
            switch (this.TextEffect)
            {
                // Circular stamps keep outline corners rounded.
                case TextEffectStyle.Outline:
                {
                    var ink = ImGui.GetColorU32(new Vector4(effect.X, effect.Y, effect.Z, effectAlpha));
                    for (var radius = 1; radius <= thickness; radius++)
                    {
                        StampRing(drawList, pos, text, ink, radius);
                    }

                    break;
                }

                case TextEffectStyle.Glow:
                {
                    for (var radius = thickness + 2; radius >= 1; radius--)
                    {
                        var fade = 1.0f - ((float)radius / (thickness + 3.0f));
                        var ink = ImGui.GetColorU32(
                            new Vector4(effect.X, effect.Y, effect.Z, effectAlpha * fade * 0.4f));
                        StampRing(drawList, pos, text, ink, radius);
                    }

                    break;
                }
            }
        }

        drawList.AddText(pos, ToColor(color), text);
    }

    /// <summary>More stamps prevent gaps in larger rings.</summary>
    private static void StampRing(ImDrawListPtr drawList, Vector2 pos, string text, uint color, int radius)
    {
        var steps = Math.Max(8, radius * 8);
        for (var i = 0; i < steps; i++)
        {
            var angle = (Math.PI * 2.0 * i) / steps;
            var offset = new Vector2(
                (float)Math.Round(Math.Cos(angle) * radius),
                (float)Math.Round(Math.Sin(angle) * radius));
            drawList.AddText(pos + offset, color, text);
        }
    }
}
