using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DCommon;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Driftfall.Engine;

/// <summary>
/// Procedurally generates high-resolution (128x128 per sprite) crystalline snowflake
/// and 3D-shaded snowball bitmaps directly on the GPU once at startup.
/// </summary>
public sealed class SnowflakeAtlas : IDisposable
{
    public const int SpriteSize = 128;
    public const int SnowballSpriteSize = 256;
    public const int RobotWidth = 256;
    public const int RobotHeight = 160;
    public const int SpriteCount = 8;

    public ID2D1Bitmap1 FlakeAtlas { get; }
    public ID2D1Bitmap1 SnowballBitmap { get; }
    public ID2D1Bitmap1 ShovelBitmap { get; }
    public ID2D1Bitmap1 RobotBitmap { get; }

    public SnowflakeAtlas(ID2D1DeviceContext ctx)
    {
        FlakeAtlas = CreateFlakeAtlas(ctx);
        SnowballBitmap = CreateSnowballBitmap(ctx);
        ShovelBitmap = CreateShovelBitmap(ctx);
        RobotBitmap = CreateRobotBitmap(ctx);
    }

    public Rect GetSourceRect(int spriteIndex)
    {
        int idx = Math.Clamp(spriteIndex, 0, SpriteCount - 1);
        return new Rect(idx * SpriteSize, 0, SpriteSize, SpriteSize);
    }

    private static ID2D1Bitmap1 CreateFlakeAtlas(ID2D1DeviceContext ctx)
    {
        var props = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target);

        var atlas = ctx.CreateBitmap(new SizeI(SpriteSize * SpriteCount, SpriteSize), props);
        var prevTarget = ctx.Target;
        ctx.Target = atlas;

        ctx.BeginDraw();
        ctx.Clear(new Color4(0, 0, 0, 0));

        using var brightWhite = ctx.CreateSolidColorBrush(new Color4(1.0f, 1.0f, 1.0f, 0.96f));
        using var iceWhite = ctx.CreateSolidColorBrush(new Color4(0.90f, 0.96f, 1.0f, 0.85f));
        using var softGlow = ctx.CreateSolidColorBrush(new Color4(0.84f, 0.94f, 1.0f, 0.28f));

        // 0: Classic 6-fold stellar dendrite
        DrawDendrite(ctx, 0, brightWhite, iceWhite, softGlow, branchTiers: 3, branchAngleDeg: 58f, strokeScale: 1.0f);
        // 1: Delicate fern-like dendrite
        DrawDendrite(ctx, 1, brightWhite, iceWhite, softGlow, branchTiers: 4, branchAngleDeg: 48f, strokeScale: 0.78f);
        // 2: Sectored hexagonal plate crystal
        DrawHexPlate(ctx, 2, brightWhite, iceWhite, softGlow);
        // 3: Sharp diamond-tipped star crystal
        DrawStarCrystal(ctx, 3, brightWhite, iceWhite, softGlow);
        // 4: Rimed frost crystal (soft halo + crisp spokes)
        DrawRimedCrystal(ctx, 4, brightWhite, iceWhite, softGlow);
        // 5: Crisp soft powder flake
        DrawSoftFlake(ctx, 5, innerAlpha: 0.95f, midAlpha: 0.55f, radius: 38f);
        // 6: Atmospheric bokeh flake (far parallax)
        DrawSoftFlake(ctx, 6, innerAlpha: 0.65f, midAlpha: 0.38f, radius: 48f);
        // 7: Snow chunk / loose grain puff
        DrawSoftFlake(ctx, 7, innerAlpha: 0.98f, midAlpha: 0.72f, radius: 44f);

        ctx.EndDraw();
        ctx.Target = prevTarget;
        return atlas;
    }

    private static void DrawDendrite(
        ID2D1DeviceContext ctx, int slot,
        ID2D1SolidColorBrush primary, ID2D1SolidColorBrush secondary, ID2D1SolidColorBrush glow,
        int branchTiers, float branchAngleDeg, float strokeScale)
    {
        float cx = slot * SpriteSize + SpriteSize * 0.5f;
        float cy = SpriteSize * 0.5f;
        float r = SpriteSize * 0.41f;
        float branchRad = branchAngleDeg * MathF.PI / 180f;

        // Soft crystalline center halo
        DrawRadialGlow(ctx, cx, cy, r * 0.55f, 0.26f);

        for (int arm = 0; arm < 6; arm++)
        {
            float a = arm * MathF.PI / 3f;
            float cos = MathF.Cos(a);
            float sin = MathF.Sin(a);
            var tip = new Vector2(cx + cos * r, cy + sin * r);

            // Soft glow underlay
            ctx.DrawLine(new Vector2(cx, cy), tip, glow, 5.5f * strokeScale);
            // Main crystalline spine
            ctx.DrawLine(new Vector2(cx, cy), tip, primary, 2.4f * strokeScale);

            // Symmetric side branches
            for (int t = 1; t <= branchTiers; t++)
            {
                float frac = 0.26f + (t / (float)(branchTiers + 0.6f)) * 0.62f;
                float bx = cx + cos * r * frac;
                float by = cy + sin * r * frac;
                float bLen = r * (0.34f * (1f - frac * 0.58f));

                for (int side = -1; side <= 1; side += 2)
                {
                    float ba = a + side * branchRad;
                    var bTip = new Vector2(bx + MathF.Cos(ba) * bLen, by + MathF.Sin(ba) * bLen);
                    ctx.DrawLine(new Vector2(bx, by), bTip, secondary, 1.85f * strokeScale);

                    // Tiny sub-twigs on the main middle tier for high-res detail
                    if (t == 2 && bLen > 12f)
                    {
                        float subX = bx + MathF.Cos(ba) * bLen * 0.52f;
                        float subY = by + MathF.Sin(ba) * bLen * 0.52f;
                        float subLen = bLen * 0.42f;
                        ctx.DrawLine(new Vector2(subX, subY),
                            new Vector2(subX + MathF.Cos(a) * subLen, subY + MathF.Sin(a) * subLen),
                            secondary, 1.2f * strokeScale);
                    }
                }
            }
        }

        // Tiny hexagonal core
        DrawHexagon(ctx, cx, cy, r * 0.16f, primary, 1.8f);
    }

    private static void DrawHexPlate(
        ID2D1DeviceContext ctx, int slot,
        ID2D1SolidColorBrush primary, ID2D1SolidColorBrush secondary, ID2D1SolidColorBrush glow)
    {
        float cx = slot * SpriteSize + SpriteSize * 0.5f;
        float cy = SpriteSize * 0.5f;
        float r = SpriteSize * 0.36f;

        DrawRadialGlow(ctx, cx, cy, r * 1.05f, 0.35f);
        DrawHexagon(ctx, cx, cy, r * 0.72f, secondary, 2.4f);
        DrawHexagon(ctx, cx, cy, r * 0.40f, primary, 2.0f);

        for (int i = 0; i < 6; i++)
        {
            float a = i * MathF.PI / 3f;
            float cos = MathF.Cos(a);
            float sin = MathF.Sin(a);
            ctx.DrawLine(new Vector2(cx, cy), new Vector2(cx + cos * r * 1.08f, cy + sin * r * 1.08f), primary, 2.1f);
            ctx.FillEllipse(new Ellipse(new Vector2(cx + cos * r * 0.72f, cy + sin * r * 0.72f), 3.2f, 3.2f), primary);
        }
    }

    private static void DrawStarCrystal(
        ID2D1DeviceContext ctx, int slot,
        ID2D1SolidColorBrush primary, ID2D1SolidColorBrush secondary, ID2D1SolidColorBrush glow)
    {
        float cx = slot * SpriteSize + SpriteSize * 0.5f;
        float cy = SpriteSize * 0.5f;
        float r = SpriteSize * 0.42f;

        DrawRadialGlow(ctx, cx, cy, r * 0.65f, 0.30f);

        for (int i = 0; i < 6; i++)
        {
            float a = i * MathF.PI / 3f;
            float cos = MathF.Cos(a);
            float sin = MathF.Sin(a);
            ctx.DrawLine(new Vector2(cx, cy), new Vector2(cx + cos * r, cy + sin * r), glow, 5f);
            ctx.DrawLine(new Vector2(cx, cy), new Vector2(cx + cos * r, cy + sin * r), primary, 2.3f);

            // Diamond chevron near tip
            float mx = cx + cos * r * 0.68f;
            float my = cy + sin * r * 0.68f;
            float len = r * 0.24f;
            for (int side = -1; side <= 1; side += 2)
            {
                float ba = a + side * 0.72f;
                ctx.DrawLine(new Vector2(mx, my), new Vector2(mx + MathF.Cos(ba) * len, my + MathF.Sin(ba) * len), secondary, 1.9f);
            }

            // Shorter alternating spike
            float a2 = a + MathF.PI / 6f;
            ctx.DrawLine(new Vector2(cx, cy),
                new Vector2(cx + MathF.Cos(a2) * r * 0.44f, cy + MathF.Sin(a2) * r * 0.44f),
                secondary, 1.6f);
        }
    }

    private static void DrawRimedCrystal(
        ID2D1DeviceContext ctx, int slot,
        ID2D1SolidColorBrush primary, ID2D1SolidColorBrush secondary, ID2D1SolidColorBrush glow)
    {
        float cx = slot * SpriteSize + SpriteSize * 0.5f;
        float cy = SpriteSize * 0.5f;
        float r = SpriteSize * 0.38f;

        DrawRadialGlow(ctx, cx, cy, r * 0.95f, 0.42f);
        for (int i = 0; i < 6; i++)
        {
            float a = i * MathF.PI / 3f;
            float cos = MathF.Cos(a);
            float sin = MathF.Sin(a);
            ctx.DrawLine(new Vector2(cx, cy), new Vector2(cx + cos * r, cy + sin * r), primary, 2.8f);
            ctx.FillEllipse(new Ellipse(new Vector2(cx + cos * r * 0.62f, cy + sin * r * 0.62f), 4.5f, 4.5f), secondary);
            ctx.FillEllipse(new Ellipse(new Vector2(cx + cos * r * 0.92f, cy + sin * r * 0.92f), 3.0f, 3.0f), primary);
        }
        ctx.FillEllipse(new Ellipse(new Vector2(cx, cy), 6.5f, 6.5f), primary);
    }

    private static void DrawSoftFlake(ID2D1DeviceContext ctx, int slot, float innerAlpha, float midAlpha, float radius)
    {
        float cx = slot * SpriteSize + SpriteSize * 0.5f;
        float cy = SpriteSize * 0.5f;

        var stops = new GradientStop[]
        {
            new(0.0f, new Color4(1.0f, 1.0f, 1.0f, innerAlpha)),
            new(0.45f, new Color4(0.94f, 0.98f, 1.0f, midAlpha)),
            new(0.82f, new Color4(0.86f, 0.94f, 1.0f, midAlpha * 0.25f)),
            new(1.0f, new Color4(0.86f, 0.94f, 1.0f, 0.0f))
        };

        using var stopCol = ctx.CreateGradientStopCollection(stops);
        using var brush = ctx.CreateRadialGradientBrush(
            new RadialGradientBrushProperties(new Vector2(cx, cy), Vector2.Zero, radius, radius),
            stopCol);
        ctx.FillEllipse(new Ellipse(new Vector2(cx, cy), radius, radius), brush);
    }

    private static void DrawRadialGlow(ID2D1DeviceContext ctx, float cx, float cy, float radius, float alpha)
    {
        var stops = new GradientStop[]
        {
            new(0.0f, new Color4(0.95f, 0.98f, 1.0f, alpha)),
            new(0.6f, new Color4(0.86f, 0.95f, 1.0f, alpha * 0.35f)),
            new(1.0f, new Color4(0.86f, 0.95f, 1.0f, 0.0f))
        };
        using var stopCol = ctx.CreateGradientStopCollection(stops);
        using var brush = ctx.CreateRadialGradientBrush(
            new RadialGradientBrushProperties(new Vector2(cx, cy), Vector2.Zero, radius, radius),
            stopCol);
        ctx.FillEllipse(new Ellipse(new Vector2(cx, cy), radius, radius), brush);
    }

    private static void DrawHexagon(ID2D1DeviceContext ctx, float cx, float cy, float radius, ID2D1Brush brush, float strokeWidth)
    {
        for (int i = 0; i < 6; i++)
        {
            float a1 = i * MathF.PI / 3f;
            float a2 = (i + 1) * MathF.PI / 3f;
            ctx.DrawLine(
                new Vector2(cx + MathF.Cos(a1) * radius, cy + MathF.Sin(a1) * radius),
                new Vector2(cx + MathF.Cos(a2) * radius, cy + MathF.Sin(a2) * radius),
                brush, strokeWidth);
        }
    }

    private static ID2D1Bitmap1 CreateSnowballBitmap(ID2D1DeviceContext ctx)
    {
        var props = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target);

        const int sz = SnowballSpriteSize;
        var bmp = ctx.CreateBitmap(new SizeI(sz, sz), props);
        var prevTarget = ctx.Target;
        ctx.Target = bmp;

        ctx.BeginDraw();
        ctx.Clear(new Color4(0, 0, 0, 0));

        float cx = sz * 0.5f;
        float cy = sz * 0.5f;
        float r = sz * 0.46f;

        // Clean, simple, realistic snowball with soft directional top-left shading
        var stops = new GradientStop[]
        {
            new(0.0f, new Color4(1.0f, 1.0f, 1.0f, 1.0f)),
            new(0.58f, new Color4(0.96f, 0.98f, 1.0f, 0.99f)),
            new(0.86f, new Color4(0.84f, 0.90f, 0.96f, 0.98f)),
            new(0.96f, new Color4(0.75f, 0.83f, 0.92f, 0.90f)),
            new(1.0f, new Color4(0.75f, 0.83f, 0.92f, 0.0f))
        };

        using var stopCol = ctx.CreateGradientStopCollection(stops);
        using var sphereBrush = ctx.CreateRadialGradientBrush(
            new RadialGradientBrushProperties(
                new Vector2(cx, cy),
                new Vector2(-r * 0.25f, -r * 0.25f),
                r, r),
            stopCol);

        ctx.FillEllipse(new Ellipse(new Vector2(cx, cy), r, r), sphereBrush);

        // Just 3 ultra-subtle soft smudges so rolling rotation is gently visible without clutter
        using var softTint = ctx.CreateSolidColorBrush(new Color4(0.82f, 0.89f, 0.96f, 0.16f));
        ctx.FillEllipse(new Ellipse(new Vector2(cx + 28f, cy + 18f), 22f, 15f), softTint);
        ctx.FillEllipse(new Ellipse(new Vector2(cx - 24f, cy + 32f), 18f, 12f), softTint);
        ctx.FillEllipse(new Ellipse(new Vector2(cx + 18f, cy - 30f), 16f, 11f), softTint);

        ctx.EndDraw();
        ctx.Target = prevTarget;
        return bmp;
    }

    private static ID2D1Bitmap1 CreateShovelBitmap(ID2D1DeviceContext ctx)
    {
        var props = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target);

        const int sz = 128;
        var bmp = ctx.CreateBitmap(new SizeI(sz, sz), props);
        var prevTarget = ctx.Target;
        ctx.Target = bmp;

        ctx.BeginDraw();
        ctx.Clear(new Color4(0, 0, 0, 0));

        // Subtle drop shadow
        using var shadowBrush = ctx.CreateSolidColorBrush(new Color4(0.05f, 0.08f, 0.14f, 0.36f));
        // Warm matte wood handle
        using var woodDark = ctx.CreateSolidColorBrush(new Color4(0.54f, 0.36f, 0.21f, 1.0f));
        using var woodLight = ctx.CreateSolidColorBrush(new Color4(0.72f, 0.52f, 0.34f, 1.0f));
        // Dark grip D-handle
        using var gripBrush = ctx.CreateSolidColorBrush(new Color4(0.18f, 0.21f, 0.27f, 1.0f));
        // Brushed ice-steel snow shovel blade
        using var bladeBody = ctx.CreateSolidColorBrush(new Color4(0.26f, 0.34f, 0.44f, 0.98f));
        using var bladeHighlight = ctx.CreateSolidColorBrush(new Color4(0.68f, 0.80f, 0.92f, 0.92f));
        using var bladeEdge = ctx.CreateSolidColorBrush(new Color4(0.92f, 0.97f, 1.0f, 0.96f));

        // Shovel oriented diagonally: blade at bottom-left (cursor hotspot near blade), handle going up-right
        // 1. Wooden shaft
        ctx.DrawLine(new Vector2(46, 82), new Vector2(96, 32), shadowBrush, 10f);
        ctx.DrawLine(new Vector2(45, 80), new Vector2(95, 30), woodDark, 7.5f);
        ctx.DrawLine(new Vector2(44, 79), new Vector2(94, 29), woodLight, 2.5f);

        // 2. D-Grip at top-right
        ctx.DrawRoundedRectangle(
            new RoundedRectangle(new System.Drawing.RectangleF(91, 14, 22, 16), 5f, 5f),
            gripBrush, 4.2f);

        // 3. Curved snow-shovel scoop blade at bottom-left
        ctx.Transform = Matrix3x2.CreateRotation(-0.785f, new Vector2(38, 88));
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(14, 72, 48, 36), 6f, 6f), shadowBrush);
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(13, 70, 48, 36), 6f, 6f), bladeBody);
        // Metallic ribs on blade
        ctx.DrawLine(new Vector2(26, 74), new Vector2(26, 102), bladeHighlight, 1.8f);
        ctx.DrawLine(new Vector2(37, 74), new Vector2(37, 102), bladeHighlight, 1.8f);
        ctx.DrawLine(new Vector2(48, 74), new Vector2(48, 102), bladeHighlight, 1.8f);
        // Crisp bright steel scraping lip at front edge
        ctx.DrawLine(new Vector2(15, 105), new Vector2(59, 105), bladeEdge, 3.2f);
        ctx.DrawRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(13, 70, 48, 36), 6f, 6f), bladeHighlight, 1.5f);
        ctx.Transform = Matrix3x2.Identity;

        ctx.EndDraw();
        ctx.Target = prevTarget;
        return bmp;
    }

    /// <summary>
    /// Renders a highly detailed 256x160 winter snow-vacuum rover facing RIGHT:
    /// tank treads with 4 bogie wheels, brushed titanium/crimson armor chassis,
    /// front steel snow-auger intake chute, translucent snow hopper, LiDAR dome,
    /// warm headlight housing, and angled rear snow-blower cannon.
    /// </summary>
    private static ID2D1Bitmap1 CreateRobotBitmap(ID2D1DeviceContext ctx)
    {
        var props = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target);

        var bmp = ctx.CreateBitmap(new SizeI(RobotWidth, RobotHeight), props);
        var prevTarget = ctx.Target;
        ctx.Target = bmp;

        ctx.BeginDraw();
        ctx.Clear(new Color4(0, 0, 0, 0));

        using var shadow = ctx.CreateSolidColorBrush(new Color4(0.03f, 0.05f, 0.09f, 0.45f));
        using var treadRubber = ctx.CreateSolidColorBrush(new Color4(0.11f, 0.13f, 0.17f, 1.0f));
        using var treadRim = ctx.CreateSolidColorBrush(new Color4(0.24f, 0.28f, 0.35f, 1.0f));
        using var wheelHub = ctx.CreateSolidColorBrush(new Color4(0.62f, 0.69f, 0.78f, 1.0f));
        using var wheelCore = ctx.CreateSolidColorBrush(new Color4(0.18f, 0.21f, 0.27f, 1.0f));

        using var chassisDark = ctx.CreateSolidColorBrush(new Color4(0.16f, 0.20f, 0.26f, 1.0f));
        using var chassisMid = ctx.CreateSolidColorBrush(new Color4(0.26f, 0.31f, 0.39f, 1.0f));
        using var armorRed = ctx.CreateSolidColorBrush(new Color4(0.76f, 0.19f, 0.23f, 1.0f));
        using var armorRedHi = ctx.CreateSolidColorBrush(new Color4(0.92f, 0.34f, 0.36f, 0.90f));
        using var goldTrim = ctx.CreateSolidColorBrush(new Color4(0.93f, 0.76f, 0.38f, 0.95f));
        using var chrome = ctx.CreateSolidColorBrush(new Color4(0.84f, 0.90f, 0.96f, 0.95f));
        using var glassBg = ctx.CreateSolidColorBrush(new Color4(0.10f, 0.16f, 0.24f, 0.88f));
        using var glassGlint = ctx.CreateSolidColorBrush(new Color4(0.82f, 0.94f, 1.0f, 0.38f));
        using var ledCyan = ctx.CreateSolidColorBrush(new Color4(0.45f, 0.86f, 1.0f, 0.98f));
        using var ledAmber = ctx.CreateSolidColorBrush(new Color4(1.0f, 0.84f, 0.42f, 0.98f));

        // 1. Contact ground shadow
        ctx.FillEllipse(new Ellipse(new Vector2(126, 149), 96, 7), shadow);

        // 2. Rear angled Snow-Blower Cannon / Exhaust Chute (top-left, angled up & back/forward)
        ctx.Transform = Matrix3x2.CreateRotation(-0.42f, new Vector2(78, 52));
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(64, 16, 28, 46), 6, 6), chassisDark);
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(68, 20, 20, 38), 4, 4), chassisMid);
        // Cannon deflector hood & chrome nozzle rim
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(58, 10, 38, 13), 5, 5), armorRed);
        ctx.DrawLine(new Vector2(61, 13), new Vector2(93, 13), goldTrim, 2.0f);
        ctx.Transform = Matrix3x2.Identity;

        // 3. Top LiDAR / Navigation Sensor Turret Dome
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(126, 40, 36, 22), 9, 9), chassisDark);
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(130, 46, 28, 9), 4, 4), glassBg);
        ctx.DrawLine(new Vector2(134, 50.5f), new Vector2(154, 50.5f), ledCyan, 2.8f);
        ctx.DrawRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(126, 40, 36, 22), 9, 9), chrome, 1.2f);

        // 4. Main Low-Profile Armored Chassis Body
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(46, 58, 152, 62), 20, 20), chassisDark);
        // Upper winter-crimson armored shell
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(52, 61, 140, 34), 16, 16), armorRed);
        // Specular highlight along top shell
        ctx.DrawLine(new Vector2(72, 65), new Vector2(172, 65), armorRedHi, 2.5f);
        // Crisp festive gold trim line
        ctx.DrawLine(new Vector2(54, 93), new Vector2(190, 93), goldTrim, 2.4f);

        // 5. Translucent Snow-Hopper Window (center-left of body)
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(74, 70, 50, 20), 6, 6), glassBg);
        ctx.DrawLine(new Vector2(79, 74), new Vector2(118, 74), glassGlint, 2.2f);
        ctx.DrawRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(74, 70, 50, 20), 6, 6), chrome, 1.3f);

        // Side ventilation louvers (rear)
        for (int i = 0; i < 3; i++)
            ctx.DrawLine(new Vector2(56, 72 + i * 6), new Vector2(67, 72 + i * 6), chassisDark, 2.2f);

        // 6. Front Sensor Eye & Warm Headlight Housing (right side)
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(178, 70, 22, 16), 5, 5), chassisDark);
        ctx.FillEllipse(new Ellipse(new Vector2(193, 78), 5.5f, 5.5f), ledAmber);
        ctx.DrawEllipse(new Ellipse(new Vector2(193, 78), 5.5f, 5.5f), chrome, 1.2f);

        // 7. Heavy Front Steel Snow-Intake Scoop / Auger Housing (far right)
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(188, 94, 42, 46), 8, 8), chassisMid);
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(196, 100, 32, 34), 6, 6), treadRubber);
        // Chrome scraper lip at bottom front
        ctx.DrawLine(new Vector2(194, 139), new Vector2(236, 139), chrome, 4.0f);
        ctx.DrawLine(new Vector2(226, 98), new Vector2(236, 139), chrome, 2.6f);
        // Side armor plate bolt accents
        ctx.FillEllipse(new Ellipse(new Vector2(194, 102), 2.2f, 2.2f), chrome);
        ctx.FillEllipse(new Ellipse(new Vector2(194, 130), 2.2f, 2.2f), chrome);

        // 8. Heavy Rubber Tank-Tread Track Unit (bottom)
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(40, 108, 152, 38), 19, 19), treadRubber);
        ctx.DrawRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(42, 110, 148, 34), 17, 17), treadRim, 2.5f);

        // 4 Bogie Wheels inside the track
        float[] wheelXs = { 62f, 98f, 134f, 170f };
        for (int i = 0; i < wheelXs.Length; i++)
        {
            float wx = wheelXs[i];
            float wy = 127f;
            ctx.FillEllipse(new Ellipse(new Vector2(wx, wy), 12.5f, 12.5f), wheelHub);
            ctx.FillEllipse(new Ellipse(new Vector2(wx, wy), 6.0f, 6.0f), wheelCore);
            ctx.FillEllipse(new Ellipse(new Vector2(wx, wy), 2.4f, 2.4f), goldTrim);
        }

        ctx.EndDraw();
        ctx.Target = prevTarget;
        return bmp;
    }

    public void Dispose()
    {
        FlakeAtlas.Dispose();
        SnowballBitmap.Dispose();
        ShovelBitmap.Dispose();
        RobotBitmap.Dispose();
    }
}
