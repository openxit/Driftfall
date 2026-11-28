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
    public const int SpriteCount = 8;

    public ID2D1Bitmap1 FlakeAtlas { get; }
    public ID2D1Bitmap1 SnowballBitmap { get; }

    public SnowflakeAtlas(ID2D1DeviceContext ctx)
    {
        FlakeAtlas = CreateFlakeAtlas(ctx);
        SnowballBitmap = CreateSnowballBitmap(ctx);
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
        float r = sz * 0.41f;

        // Soft outer snow-fuzz rim (gives organic hand-packed silhouette instead of a hard CG circle)
        var rng = new Random(4219);
        using var edgeLight = ctx.CreateSolidColorBrush(new Color4(0.95f, 0.98f, 1.0f, 0.55f));
        using var edgeShadow = ctx.CreateSolidColorBrush(new Color4(0.70f, 0.81f, 0.92f, 0.45f));

        for (int i = 0; i < 36; i++)
        {
            float ang = i * (MathF.PI * 2f / 36f) + (float)(rng.NextDouble() * 0.14 - 0.07);
            float dist = r * (0.84f + (float)rng.NextDouble() * 0.14f);
            float pr = 10f + (float)rng.NextDouble() * 11f;
            float px = cx + MathF.Cos(ang) * dist;
            float py = cy + MathF.Sin(ang) * dist;
            // Top-left lumps are sunlit, bottom-right lumps are shaded
            var brush = (MathF.Cos(ang) + MathF.Sin(ang) < 0.2f) ? edgeLight : edgeShadow;
            ctx.FillEllipse(new Ellipse(new Vector2(px, py), pr, pr * 0.92f), brush);
        }

        // Main volumetric packed-snow body with directional top-left lighting
        var stops = new GradientStop[]
        {
            new(0.0f, new Color4(1.0f, 1.0f, 1.0f, 1.0f)),
            new(0.48f, new Color4(0.95f, 0.98f, 1.0f, 0.99f)),
            new(0.78f, new Color4(0.80f, 0.88f, 0.96f, 0.98f)),
            new(0.95f, new Color4(0.64f, 0.76f, 0.89f, 0.94f)),
            new(1.0f, new Color4(0.60f, 0.72f, 0.86f, 0.0f))
        };

        using var stopCol = ctx.CreateGradientStopCollection(stops);
        using var sphereBrush = ctx.CreateRadialGradientBrush(
            new RadialGradientBrushProperties(
                new Vector2(cx, cy),
                new Vector2(-r * 0.30f, -r * 0.30f),
                r * 1.04f, r * 1.04f),
            stopCol);

        ctx.FillEllipse(new Ellipse(new Vector2(cx, cy), r * 1.02f, r * 1.02f), sphereBrush);

        // Organic packed-snow surface lumps, crevices, and crystalline speckles
        using var clumpLight = ctx.CreateSolidColorBrush(new Color4(1.0f, 1.0f, 1.0f, 0.42f));
        using var clumpMid = ctx.CreateSolidColorBrush(new Color4(0.76f, 0.85f, 0.95f, 0.30f));
        using var clumpDeep = ctx.CreateSolidColorBrush(new Color4(0.58f, 0.71f, 0.86f, 0.24f));
        using var sparkle = ctx.CreateSolidColorBrush(new Color4(1.0f, 1.0f, 1.0f, 0.82f));

        for (int i = 0; i < 42; i++)
        {
            float ang = (float)(rng.NextDouble() * Math.PI * 2.0);
            float dist = MathF.Sqrt((float)rng.NextDouble()) * r * 0.78f;
            float px = cx + MathF.Cos(ang) * dist;
            float py = cy + MathF.Sin(ang) * dist;
            float rx = 6f + (float)rng.NextDouble() * 14f;
            float ry = 5f + (float)rng.NextDouble() * 11f;
            var b = (i % 3 == 0) ? clumpLight : (i % 3 == 1 ? clumpMid : clumpDeep);
            ctx.FillEllipse(new Ellipse(new Vector2(px, py), rx, ry), b);
        }

        // Tiny crisp ice-crystal glints so rotation is super clear and tactile
        for (int i = 0; i < 24; i++)
        {
            float ang = (float)(rng.NextDouble() * Math.PI * 2.0);
            float dist = MathF.Sqrt((float)rng.NextDouble()) * r * 0.72f;
            float px = cx + MathF.Cos(ang) * dist;
            float py = cy + MathF.Sin(ang) * dist;
            float sr = 1.4f + (float)rng.NextDouble() * 2.2f;
            ctx.FillEllipse(new Ellipse(new Vector2(px, py), sr, sr), sparkle);
        }

        ctx.EndDraw();
        ctx.Target = prevTarget;
        return bmp;
    }

    public void Dispose()
    {
        FlakeAtlas.Dispose();
        SnowballBitmap.Dispose();
    }
}
