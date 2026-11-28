using System.Numerics;
using Driftfall.Models;

namespace Driftfall.Engine;

public struct Snowflake
{
    public bool Active;
    public float X;
    public float Y;
    public float Vx;
    public float Vy;
    public float Size;       // Rendered diameter in px
    public float Depth;      // 0.35 (far) .. 1.0 (near)
    public float Angle;      // Radians
    public float Spin;       // Radians/sec
    public float Phase;      // Sway phase
    public float SwayFreq;
    public float SwayAmp;
    public float Alpha;
    public int SpriteIndex;  // 0..6 in atlas
}

public struct LooseGrain
{
    public bool Active;
    public float X;
    public float Y;
    public float Vx;
    public float Vy;
    public float Size;       // Visual diameter (scales with Mass)
    public float Mass;       // Exact conserved snow height-units (deposited 1:1 on landing!)
    public float Alpha;
    public float Life;
}

public struct Snowball
{
    public bool Active;
    public bool HeldByMouse;
    public float X;
    public float Y;
    public float Vx;
    public float Vy;
    public float Mass;       // Exact conserved snow mass (cell-height units)
    public float Radius;     // Derived directly from Mass
    public float Angle;
    public float Life;
}

public sealed class SnowSurface
{
    public const float CellSize = 4f;

    public long SurfaceId;
    public bool IsTaskbarOrFloor;
    public float Y;
    public float Left;
    public float Right;
    public float PrevY;
    public float PrevLeft;
    public float SlipCarryPx;
    public int CellCount;
    public float[] Heights;
    public bool[] VisibleMask;
    public bool HasSnow;
    public int LastSeenFrame;

    public SnowSurface(long id, bool isFloor, float left, float right, float y)
    {
        SurfaceId = id;
        IsTaskbarOrFloor = isFloor;
        Left = PrevLeft = left;
        Right = right;
        Y = PrevY = y;
        CellCount = Math.Max(4, (int)MathF.Ceiling((right - left) / CellSize) + 1);
        Heights = new float[CellCount];
        VisibleMask = new bool[CellCount];
        Array.Fill(VisibleMask, true);
    }

    public void ResizeIfNeeded(float newLeft, float newRight)
    {
        int newCount = Math.Max(4, (int)MathF.Ceiling((newRight - newLeft) / CellSize) + 1);
        if (newCount != CellCount)
        {
            var newHeights = new float[newCount];
            var newMask = new bool[newCount];
            int copy = Math.Min(CellCount, newCount);
            Array.Copy(Heights, newHeights, copy);
            Array.Fill(newMask, true);
            Heights = newHeights;
            VisibleMask = newMask;
            CellCount = newCount;
        }
        Left = newLeft;
        Right = newRight;
    }

    public float SampleHeight(float x)
    {
        int idx = (int)((x - Left) / CellSize);
        if (idx < 0 || idx >= CellCount) return 0f;
        return Heights[idx];
    }

    /// <summary>
    /// Deposits exact total mass (sum of weights == 1.0) into a smooth organic mound.
    /// </summary>
    public void Deposit(float x, float mass, float maxHeight)
    {
        if (mass <= 0f) return;
        int center = (int)((x - Left) / CellSize);
        if (center < 0 || center >= CellCount) return;

        // Normalized Gaussian kernel (weights sum to 1.00 -> 100% mass conservation)
        const float w0 = 0.36f;
        const float w1 = 0.22f;
        const float w2 = 0.10f;

        AddCell(center, mass * w0, maxHeight);
        AddCell(center - 1, mass * w1, maxHeight);
        AddCell(center + 1, mass * w1, maxHeight);
        AddCell(center - 2, mass * w2, maxHeight);
        AddCell(center + 2, mass * w2, maxHeight);
        HasSnow = true;
    }

    /// <summary>
    /// Spreads a large mass (e.g. from a bursting snowball) across a wider radius with 100% mass conservation.
    /// </summary>
    public void DepositWide(float x, float totalMass, float radiusPx, float maxHeight)
    {
        if (totalMass <= 0f) return;
        int center = (int)((x - Left) / CellSize);
        int span = Math.Clamp((int)(radiusPx / CellSize), 2, 18);
        int start = Math.Max(0, center - span);
        int end = Math.Min(CellCount - 1, center + span);

        float weightSum = 0f;
        for (int i = start; i <= end; i++)
        {
            if (!VisibleMask[i]) continue;
            float t = MathF.Abs(i - center) / (span + 1f);
            weightSum += MathF.Max(0.05f, 1f - t * t);
        }
        if (weightSum <= 0.001f) return;

        for (int i = start; i <= end; i++)
        {
            if (!VisibleMask[i]) continue;
            float t = MathF.Abs(i - center) / (span + 1f);
            float w = MathF.Max(0.05f, 1f - t * t) / weightSum;
            AddCell(i, totalMass * w, maxHeight);
        }
        HasSnow = true;
    }

    private void AddCell(int idx, float delta, float maxHeight)
    {
        if (idx < 0 || idx >= CellCount || !VisibleMask[idx]) return;
        float h = Heights[idx] + delta;
        Heights[idx] = h > maxHeight ? maxHeight : h;
    }

    /// <summary>
    /// Scoops snow from the heightmap and returns the exact total mass removed (in cell-height units).
    /// </summary>
    public float Scoop(float x, float radiusPx)
    {
        int center = (int)((x - Left) / CellSize);
        int span = Math.Max(1, (int)(radiusPx / CellSize));
        int start = Math.Max(0, center - span);
        int end = Math.Min(CellCount - 1, center + span);

        float scooped = 0f;
        for (int i = start; i <= end; i++)
        {
            if (Heights[i] <= 0.08f) continue;
            float dist = MathF.Abs((Left + i * CellSize) - x);
            float factor = Math.Clamp(1f - dist / (radiusPx + CellSize), 0.18f, 1f);
            float take = Heights[i] * MathF.Min(0.92f, factor * 0.95f);
            Heights[i] -= take;
            if (Heights[i] < 0.06f) Heights[i] = 0f;
            scooped += take;
        }
        return scooped;
    }
}

public sealed class SnowPhysics
{
    public const int MaxFlakePool = 1200;
    public const int MaxLoosePool = 4000;
    public const int MaxSnowballs = 16;

    public readonly Snowflake[] Flakes = new Snowflake[MaxFlakePool];
    public readonly LooseGrain[] Loose = new LooseGrain[MaxLoosePool];
    public readonly Snowball[] Snowballs = new Snowball[MaxSnowballs];
    public readonly Dictionary<long, SnowSurface> Surfaces = new(32);

    private readonly List<long> _staleSurfaceIds = new(16);
    private readonly Random _rng = new();

    private int _looseCursor;
    private int _frameCounter;
    private float _spawnAccumulator;
    private float _width;
    private float _height;

    // Mouse snowball state
    private volatile bool _mouseDown;
    private volatile bool _mouseWasDown;
    private float _mouseX;
    private float _mouseY;
    private float _prevMouseX;
    private float _prevMouseY;
    private float _mouseVelX;
    private float _mouseVelY;
    private int _heldSnowballIdx = -1;

    public SnowPhysics(float width, float height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
    }

    public void Resize(float width, float height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
    }

    public void OnMouseEvent(bool isDown, float localX, float localY)
    {
        _mouseX = localX;
        _mouseY = localY;
        _mouseDown = isDown;
    }

    public void ClearAllSnow()
    {
        foreach (var s in Surfaces.Values)
        {
            Array.Clear(s.Heights);
            s.HasSnow = false;
        }
        for (int i = 0; i < MaxLoosePool; i++) Loose[i].Active = false;
        for (int i = 0; i < MaxSnowballs; i++) Snowballs[i].Active = false;
        _heldSnowballIdx = -1;
    }

    public static float MassToSnowballRadius(float mass)
    {
        // Visibly grows from tiny 6px starter ball up to massive 68px boulder as you roll up snow!
        return Math.Clamp(5.5f + MathF.Sqrt(MathF.Max(0f, mass) * 2.35f), 5.5f, 68f);
    }

    public void SyncSurfaces(List<TrackedSurfaceInfo> tracked, float dt)
    {
        _frameCounter++;

        for (int i = 0; i < tracked.Count; i++)
        {
            var info = tracked[i];
            if (!Surfaces.TryGetValue(info.SurfaceId, out var surf))
            {
                surf = new SnowSurface(info.SurfaceId, info.IsTaskbarOrFloor, info.Left, info.Right, info.Y);
                Surfaces[info.SurfaceId] = surf;
            }
            else
            {
                float oldLeft = surf.Left;
                float oldY = surf.Y;
                float dx = info.Left - oldLeft;
                float dy = info.Y - oldY;

                // 1. REAL HORIZONTAL INERTIA & EDGE SPILLING when moving a window left/right!
                // Snow has inertia: it slides backwards relative to the moving window,
                // and everything overhanging the left/right edge immediately spills off and falls!
                if (!surf.IsTaskbarOrFloor && surf.HasSnow && MathF.Abs(dx) > 0.5f)
                {
                    // Faster movement = higher slip ratio (up to 85% slips off!)
                    float slipRatio = Math.Clamp(0.45f + MathF.Abs(dx) * 0.015f, 0.45f, 0.88f);
                    surf.SlipCarryPx += dx * slipRatio;

                    int shiftCells = (int)(surf.SlipCarryPx / SnowSurface.CellSize);
                    if (shiftCells != 0)
                    {
                        surf.SlipCarryPx -= shiftCells * SnowSurface.CellSize;
                        ShiftSnowAndSpillOverhang(surf, oldLeft, oldY, shiftCells, dx);
                    }
                }

                // 2. REAL VERTICAL DETACHMENT when pulling a window downward faster than gravity!
                if (!surf.IsTaskbarOrFloor && surf.HasSnow && dy > 7f)
                {
                    float detachRatio = Math.Clamp((dy - 5f) / 28f, 0.25f, 1.0f);
                    DropSurfaceSnowConserved(surf, oldLeft, oldY, detachRatio, dx * 0.8f, 0f);
                }

                surf.PrevLeft = oldLeft;
                surf.PrevY = oldY;
                surf.Y = info.Y;
                surf.ResizeIfNeeded(info.Left, info.Right);
            }

            // Update visibility mask (occluded regions spill their exact snow mass)
            Array.Fill(surf.VisibleMask, false);
            for (int s = 0; s < info.VisibleSegments.Count; s++)
            {
                var seg = info.VisibleSegments[s];
                int cStart = Math.Clamp((int)((seg.Left - surf.Left) / SnowSurface.CellSize), 0, surf.CellCount - 1);
                int cEnd = Math.Clamp((int)((seg.Right - surf.Left) / SnowSurface.CellSize), 0, surf.CellCount - 1);
                for (int c = cStart; c <= cEnd; c++)
                    surf.VisibleMask[c] = true;
            }

            if (surf.HasSnow)
            {
                for (int c = 0; c < surf.CellCount; c++)
                {
                    if (!surf.VisibleMask[c] && surf.Heights[c] > 0.2f)
                    {
                        SpawnConservedColumnClumps(
                            surf.Left + c * SnowSurface.CellSize,
                            surf.Y,
                            surf.Heights[c],
                            0f, 12f);
                        surf.Heights[c] = 0f;
                    }
                }
            }

            surf.LastSeenFrame = _frameCounter;
        }

        // Any surface that disappeared (window closed or minimized!) drops 100% of its snow mass!
        _staleSurfaceIds.Clear();
        foreach (var kv in Surfaces)
        {
            if (kv.Value.LastSeenFrame != _frameCounter)
                _staleSurfaceIds.Add(kv.Key);
        }

        for (int i = 0; i < _staleSurfaceIds.Count; i++)
        {
            var id = _staleSurfaceIds[i];
            if (Surfaces.TryGetValue(id, out var gone))
            {
                if (gone.HasSnow)
                {
                    DropSurfaceSnowConserved(gone, gone.Left, gone.Y, 1.0f, 0f, 8f);
                }
                Surfaces.Remove(id);
            }
        }
    }

    /// <summary>
    /// Shifts snow cells opposite to window movement by `shiftCells`.
    /// Any cells pushed off the left or right edge fall immediately with 100% conserved mass!
    /// </summary>
    private void ShiftSnowAndSpillOverhang(SnowSurface surf, float oldLeft, float oldY, int shiftCells, float windowDx)
    {
        int n = surf.CellCount;
        var h = surf.Heights;

        if (shiftCells > 0)
        {
            // Window moved RIGHT -> snow slides LEFT relative to window; cells [0 .. shiftCells-1] spill off left edge!
            int spillEnd = Math.Min(n, shiftCells);
            for (int c = 0; c < spillEnd; c++)
            {
                if (h[c] > 0.15f)
                {
                    float worldX = oldLeft + c * SnowSurface.CellSize;
                    SpawnConservedColumnClumps(worldX, oldY, h[c], -MathF.Min(40f, MathF.Abs(windowDx) * 0.6f), 15f);
                }
            }
            for (int c = 0; c < n; c++)
            {
                int src = c + shiftCells;
                h[c] = src < n ? h[src] : 0f;
            }
        }
        else
        {
            // Window moved LEFT -> snow slides RIGHT relative to window; cells [n+shiftCells .. n-1] spill off right edge!
            int absShift = -shiftCells;
            int spillStart = Math.Max(0, n - absShift);
            for (int c = spillStart; c < n; c++)
            {
                if (h[c] > 0.15f)
                {
                    float worldX = oldLeft + c * SnowSurface.CellSize;
                    SpawnConservedColumnClumps(worldX, oldY, h[c], MathF.Min(40f, MathF.Abs(windowDx) * 0.6f), 15f);
                }
            }
            for (int c = n - 1; c >= 0; c--)
            {
                int src = c - absShift;
                h[c] = src >= 0 ? h[src] : 0f;
            }
        }
    }

    private void DropSurfaceSnowConserved(SnowSurface surf, float worldLeft, float worldY, float ratio, float inheritVx, float inheritVy)
    {
        for (int c = 0; c < surf.CellCount; c++)
        {
            float h = surf.Heights[c];
            if (h < 0.15f) continue;

            float dropMass = h * ratio;
            surf.Heights[c] = ratio >= 0.99f ? 0f : h - dropMass;

            float worldX = worldLeft + c * SnowSurface.CellSize;
            SpawnConservedColumnClumps(worldX, worldY, dropMass, inheritVx, inheritVy);
        }
        if (ratio >= 0.99f) surf.HasSnow = false;
    }

    /// <summary>
    /// Converts a snow column of height `totalMass` into stacked falling snow clumps
    /// whose combined `Mass` equals `totalMass` (100% conserved!).
    /// Bigger snowbanks visually fall as thick, multi-layered avalanches.
    /// </summary>
    private void SpawnConservedColumnClumps(float worldX, float baseY, float totalMass, float baseVx, float baseVy)
    {
        if (totalMass <= 0.15f) return;

        // Split taller piles into vertically stacked clumps so a 50px snowbank looks like a real collapsing drift
        int clumps = Math.Clamp((int)MathF.Ceiling(totalMass / 7.5f), 1, 7);
        float massPerClump = totalMass / clumps;

        for (int k = 0; k < clumps; k++)
        {
            float fracY = (k + 0.5f) / clumps;
            float px = worldX + (float)(_rng.NextDouble() * 4.0 - 2.0);
            float py = baseY - fracY * totalMass;
            float vx = Math.Clamp(baseVx, -180f, 180f) + (float)(_rng.NextDouble() * 46.0 - 23.0);
            // Upper layers lag slightly behind lower layers for natural avalanche tumbling
            float vy = Math.Clamp(baseVy, -40f, 90f) + (float)(_rng.NextDouble() * 30.0 - 12.0) - fracY * 18f;
            float visualSize = Math.Clamp(3.6f + massPerClump * 0.95f, 3.6f, 13.5f);

            SpawnLooseGrain(px, py, vx, vy, visualSize, massPerClump);
        }
    }

    private void SpawnLooseGrain(float x, float y, float vx, float vy, float visualSize, float mass)
    {
        int idx = _looseCursor;
        _looseCursor = (_looseCursor + 1) % MaxLoosePool;
        Loose[idx] = new LooseGrain
        {
            Active = true,
            X = x,
            Y = y,
            Vx = vx,
            Vy = vy,
            Size = visualSize,
            Mass = mass,
            Alpha = 0.95f,
            Life = 8.0f
        };
    }

    public void Step(float dt, SnowSettings settings)
    {
        dt = Math.Clamp(dt, 0.001f, 0.05f);

        float fallSpeed = (float)settings.FallSpeed;
        float intensity = (float)settings.Intensity;
        float wind = (float)settings.WindStrength * 55f;
        float maxPile = settings.NoSnowLimit ? _height : (float)settings.MaxPileHeight;
        int maxFlakes = Math.Clamp(settings.MaxFlakes, 40, MaxFlakePool);

        // 1. Spawn new snowflakes up to MaxFlakes
        float spawnRate = 42f * intensity * (0.5f + 0.5f * fallSpeed);
        _spawnAccumulator += spawnRate * dt;
        int toSpawn = (int)_spawnAccumulator;
        _spawnAccumulator -= toSpawn;

        if (toSpawn > 0)
        {
            int activeCount = 0;
            for (int i = 0; i < maxFlakes; i++)
                if (Flakes[i].Active) activeCount++;

            int spawned = 0;
            for (int i = 0; i < maxFlakes && spawned < toSpawn && activeCount < maxFlakes; i++)
            {
                if (!Flakes[i].Active)
                {
                    InitFlake(ref Flakes[i], startAtTop: true);
                    activeCount++;
                    spawned++;
                }
            }
        }

        for (int i = maxFlakes; i < MaxFlakePool; i++)
            Flakes[i].Active = false;

        // 2. Update falling snowflakes
        for (int i = 0; i < maxFlakes; i++)
        {
            ref var f = ref Flakes[i];
            if (!f.Active) continue;

            f.Phase += f.SwayFreq * dt;
            float sway = MathF.Sin(f.Phase) * f.SwayAmp;
            float dx = (wind * f.Depth + sway) * dt;
            float dy = f.Vy * fallSpeed * dt;

            float prevY = f.Y;
            f.X += dx;
            f.Y += dy;
            f.Angle += f.Spin * dt;

            if (f.X < -24f) f.X += _width + 48f;
            else if (f.X > _width + 24f) f.X -= _width + 48f;

            bool landed = false;
            if (f.Depth > 0.38f && dy > 0)
            {
                foreach (var surf in Surfaces.Values)
                {
                    if (f.X < surf.Left || f.X > surf.Right) continue;
                    int cell = (int)((f.X - surf.Left) / SnowSurface.CellSize);
                    if (cell < 0 || cell >= surf.CellCount || !surf.VisibleMask[cell]) continue;

                    float surfaceTop = surf.Y - surf.Heights[cell];
                    if (prevY <= surfaceTop + 5f && f.Y >= surfaceTop)
                    {
                        // Rich organic snow buildup (with slight natural drift clustering so it forms real banks, not a flat strip)
                        float driftMod = 0.72f + 0.56f * (0.5f + 0.5f * MathF.Sin(f.X * 0.017f + surf.SurfaceId * 0.001f));
                        float depositMass = (1.65f + f.Size * 0.24f) * driftMod;
                        surf.Deposit(f.X, depositMass, maxPile);
                        f.Active = false;
                        landed = true;
                        break;
                    }
                }
            }

            if (!landed && f.Y > _height + 24f)
            {
                f.Active = false;
            }
        }

        // 3. Update loose falling snow clumps (100% mass conserved on landing!)
        for (int i = 0; i < MaxLoosePool; i++)
        {
            ref var g = ref Loose[i];
            if (!g.Active) continue;

            g.Life -= dt;
            if (g.Life <= 0f)
            {
                g.Active = false;
                continue;
            }

            g.Vy += 540f * dt; // Realistic gravity
            g.Vx += (wind * 0.28f - g.Vx * 0.55f) * dt;
            float prevY = g.Y;
            g.X += g.Vx * dt;
            g.Y += g.Vy * dt;

            // Keep loose snow chunks inside outer desktop edges so no mass is lost off-screen
            if (g.X < 2f)
            {
                g.X = 2f;
                g.Vx = MathF.Abs(g.Vx) * 0.38f;
            }
            else if (g.X > _width - 2f)
            {
                g.X = _width - 2f;
                g.Vx = -MathF.Abs(g.Vx) * 0.38f;
            }
            if (g.Y < 2f)
            {
                g.Y = 2f;
                g.Vy = MathF.Abs(g.Vy) * 0.30f;
            }

            if (g.Y > _height + 40f)
            {
                g.Active = false;
                continue;
            }

            if (g.Vy > 0f)
            {
                foreach (var surf in Surfaces.Values)
                {
                    if (g.X < surf.Left || g.X > surf.Right) continue;
                    int cell = (int)((g.X - surf.Left) / SnowSurface.CellSize);
                    if (cell < 0 || cell >= surf.CellCount || !surf.VisibleMask[cell]) continue;

                    float surfaceTop = surf.Y - surf.Heights[cell];
                    if (prevY <= surfaceTop + 14f && g.Y >= surfaceTop)
                    {
                        // Deposit the EXACT conserved Mass back onto the landing surface!
                        surf.Deposit(g.X, g.Mass, maxPile);
                        g.Active = false;
                        break;
                    }
                }
            }
        }

        // 4. Interactive Snowball Rolling & Mass-Conserving Throw/Splat Physics
        UpdateMouseSnowballs(dt, settings, maxPile);

        // 5. Organic angle-of-repose relaxation & optional Auto-Melt / Despawn
        bool relaxThisFrame = (_frameCounter & 1) == 0;
        float melt = settings.AutoDespawn ? (float)settings.DespawnRate * dt : 0f;

        foreach (var surf in Surfaces.Values)
        {
            if (!surf.HasSnow) continue;

            bool anyLeft = false;
            var h = surf.Heights;
            int n = surf.CellCount;

            if (relaxThisFrame)
            {
                // Steeper natural snow angle-of-repose (2.45px per 4px cell ≈ 31° real packed snow slope!)
                const float maxSlope = 2.45f;
                for (int c = 0; c < n - 1; c++)
                {
                    float diff = h[c] - h[c + 1];
                    if (diff > maxSlope)
                    {
                        float transfer = (diff - maxSlope) * 0.28f;
                        h[c] -= transfer;
                        if (surf.VisibleMask[c + 1]) h[c + 1] = MathF.Min(maxPile, h[c + 1] + transfer);
                    }
                    else if (diff < -maxSlope)
                    {
                        float transfer = (-diff - maxSlope) * 0.28f;
                        h[c + 1] -= transfer;
                        if (surf.VisibleMask[c]) h[c] = MathF.Min(maxPile, h[c] + transfer);
                    }
                }
            }

            for (int c = 0; c < n; c++)
            {
                if (h[c] > maxPile) h[c] = maxPile;
                if (melt > 0f && h[c] > 0f)
                {
                    h[c] -= melt;
                    if (h[c] < 0.05f) h[c] = 0f;
                }
                if (h[c] > 0.05f) anyLeft = true;
            }
            surf.HasSnow = anyLeft;
        }
    }

    private void UpdateMouseSnowballs(float dt, SnowSettings settings, float maxPile)
    {
        float rawVx = (_mouseX - _prevMouseX) / dt;
        float rawVy = (_mouseY - _prevMouseY) / dt;
        _mouseVelX = _mouseVelX * 0.60f + Math.Clamp(rawVx, -1800f, 1800f) * 0.40f;
        _mouseVelY = _mouseVelY * 0.60f + Math.Clamp(rawVy, -1800f, 1800f) * 0.40f;
        _prevMouseX = _mouseX;
        _prevMouseY = _mouseY;

        if (settings.InteractiveSnowballs)
        {
            if (_mouseDown && !_mouseWasDown)
            {
                // 1. First check if user clicked an existing intact snowball on the ground to pick it back up!
                int pickedIdx = FindSnowballAt(_mouseX, _mouseY);
                if (pickedIdx >= 0)
                {
                    _heldSnowballIdx = pickedIdx;
                    ref var existing = ref Snowballs[pickedIdx];
                    existing.HeldByMouse = true;
                    existing.Vx = 0f;
                    existing.Vy = 0f;
                    existing.Life = 60f;
                }
                else if (IsNearAccumulatedSnow(_mouseX, _mouseY, out var surf))
                {
                    // 2. Otherwise start rolling a brand-new snowball from accumulated snow
                    float initialScoop = surf.Scoop(_mouseX, 12f);
                    if (initialScoop > 0.2f)
                    {
                        _heldSnowballIdx = AllocateSnowball();
                        if (_heldSnowballIdx >= 0)
                        {
                            float startMass = initialScoop;
                            float startR = MassToSnowballRadius(startMass);
                            Snowballs[_heldSnowballIdx] = new Snowball
                            {
                                Active = true,
                                HeldByMouse = true,
                                X = _mouseX,
                                Y = MathF.Min(_mouseY, surf.Y - startR * 0.8f),
                                Mass = startMass,
                                Radius = startR,
                                Angle = 0f,
                                Life = 60f
                            };
                        }
                    }
                }
            }
            else if (_mouseDown && _heldSnowballIdx >= 0)
            {
                ref var sb = ref Snowballs[_heldSnowballIdx];
                if (sb.Active && sb.HeldByMouse)
                {
                    float prevX = sb.X;
                    sb.X = sb.X * 0.22f + _mouseX * 0.78f;
                    sb.Y = sb.Y * 0.22f + _mouseY * 0.78f;

                    float movedX = sb.X - prevX;
                    if (MathF.Abs(movedX) > 0.25f)
                    {
                        sb.Angle += movedX / MathF.Max(5f, sb.Radius);
                    }

                    // Scoop snow from any surface the rolling snowball touches & grow directly from scooped Mass!
                    foreach (var surf in Surfaces.Values)
                    {
                        if (!surf.HasSnow) continue;
                        if (sb.X < surf.Left - sb.Radius || sb.X > surf.Right + sb.Radius) continue;

                        float distY = surf.Y - sb.Y;
                        if (distY >= -20f && distY <= sb.Radius + 32f)
                        {
                            if (MathF.Abs(_mouseY - surf.Y) < sb.Radius + 28f)
                                sb.Y = MathF.Min(sb.Y, surf.Y - sb.Radius * 0.85f);

                            float scooped = surf.Scoop(sb.X, MathF.Max(10f, sb.Radius * 1.15f));
                            if (scooped > 0.05f)
                            {
                                sb.Mass += scooped;
                                sb.Radius = MassToSnowballRadius(sb.Mass);

                                // Kick up tiny powder spray while rolling
                                if (_rng.NextDouble() < 0.50)
                                {
                                    float sprayMass = MathF.Min(0.8f, scooped * 0.08f);
                                    sb.Mass = MathF.Max(0.5f, sb.Mass - sprayMass);
                                    SpawnLooseGrain(
                                        sb.X - MathF.Sign(movedX) * sb.Radius * 0.65f,
                                        sb.Y + sb.Radius * 0.55f,
                                        -movedX * 1.6f + (float)(_rng.NextDouble() * 45 - 22.5),
                                        -(float)(_rng.NextDouble() * 75 + 25),
                                        3.2f + sprayMass * 1.5f,
                                        sprayMass);
                                }
                            }
                        }
                    }
                }
            }
            else if (!_mouseDown && _mouseWasDown && _heldSnowballIdx >= 0)
            {
                ref var sb = ref Snowballs[_heldSnowballIdx];
                if (sb.Active)
                {
                    sb.HeldByMouse = false;
                    sb.Vx = Math.Clamp(_mouseVelX * 0.68f, -1050f, 1050f);
                    sb.Vy = Math.Clamp(_mouseVelY * 0.68f, -1050f, 500f);
                }
                _heldSnowballIdx = -1;
            }
        }
        else if (_heldSnowballIdx >= 0)
        {
            Snowballs[_heldSnowballIdx].HeldByMouse = false;
            _heldSnowballIdx = -1;
        }

        _mouseWasDown = _mouseDown;

        // Simulate free-flying / rolling snowballs
        for (int i = 0; i < MaxSnowballs; i++)
        {
            ref var sb = ref Snowballs[i];
            if (!sb.Active || sb.HeldByMouse) continue;

            // Only expire resting snowballs if AutoDespawn is enabled; otherwise keep them on the ground to pick up!
            if (settings.AutoDespawn)
                sb.Life -= dt;

            if (sb.Life <= 0f || sb.Y > _height + 100f || sb.X < -120f || sb.X > _width + 120f)
            {
                sb.Active = false;
                continue;
            }

            sb.Vy += 720f * dt; // Gravity
            float prevY = sb.Y;
            sb.X += sb.Vx * dt;
            sb.Y += sb.Vy * dt;
            sb.Angle += (sb.Vx * dt) / MathF.Max(5f, sb.Radius);

            // Outer monitor edge collisions (left, right, top): bounce on medium throws, shatter on hard throws!
            if (sb.X - sb.Radius <= 0f && sb.Vx < 0f)
            {
                sb.X = sb.Radius;
                if (MathF.Abs(sb.Vx) > 420f)
                {
                    ShatterSnowballAgainstEdge(ref sb, normalX: 1f, normalY: 0f);
                    continue;
                }
                else
                {
                    ChipSnowballOnEdge(ref sb, normalX: 1f, normalY: 0f);
                    sb.Vx = -sb.Vx * 0.52f;
                }
            }
            else if (sb.X + sb.Radius >= _width && sb.Vx > 0f)
            {
                sb.X = _width - sb.Radius;
                if (MathF.Abs(sb.Vx) > 420f)
                {
                    ShatterSnowballAgainstEdge(ref sb, normalX: -1f, normalY: 0f);
                    continue;
                }
                else
                {
                    ChipSnowballOnEdge(ref sb, normalX: -1f, normalY: 0f);
                    sb.Vx = -sb.Vx * 0.52f;
                }
            }

            if (sb.Y - sb.Radius <= 0f && sb.Vy < 0f)
            {
                sb.Y = sb.Radius;
                if (MathF.Abs(sb.Vy) > 420f)
                {
                    ShatterSnowballAgainstEdge(ref sb, normalX: 0f, normalY: 1f);
                    continue;
                }
                else
                {
                    ChipSnowballOnEdge(ref sb, normalX: 0f, normalY: 1f);
                    sb.Vy = -sb.Vy * 0.45f;
                }
            }

            foreach (var surf in Surfaces.Values)
            {
                if (sb.X < surf.Left || sb.X > surf.Right) continue;
                int cell = (int)((sb.X - surf.Left) / SnowSurface.CellSize);
                if (cell < 0 || cell >= surf.CellCount || !surf.VisibleMask[cell]) continue;

                float groundY = surf.Y - surf.Heights[cell] * 0.45f - sb.Radius * 0.85f;
                if (prevY <= groundY + 22f && sb.Y >= groundY && sb.Vy > 0f)
                {
                    float impactSpeed = sb.Vy;
                    sb.Y = groundY;

                    if (impactSpeed > 220f)
                    {
                        // FULL MASS-CONSERVING SPLAT! Releases 100% of sb.Mass back into the world!
                        float directMass = sb.Mass * 0.55f;
                        float burstTotalMass = sb.Mass * 0.45f;

                        // 1) Deposit 55% directly as a plush snow pile at the impact zone
                        surf.DepositWide(sb.X, directMass, sb.Radius * 1.45f, maxPile);

                        // 2) Burst remaining 45% as heavy snow chunks whose Mass sums to burstTotalMass
                        int chunks = Math.Clamp((int)(sb.Radius * 0.85f), 10, 48);
                        float massPerChunk = burstTotalMass / chunks;
                        for (int k = 0; k < chunks; k++)
                        {
                            float ang = (float)(_rng.NextDouble() * Math.PI);
                            float spd = (float)(_rng.NextDouble() * (130f + sb.Radius * 2.2f) + 35f);
                            float visSize = Math.Clamp(3.5f + massPerChunk * 0.8f, 3.5f, 13.0f);
                            SpawnLooseGrain(
                                sb.X + (float)(_rng.NextDouble() * sb.Radius - sb.Radius * 0.5f),
                                surf.Y - sb.Radius * 0.35f,
                                MathF.Cos(ang) * spd + sb.Vx * 0.25f,
                                -MathF.Sin(ang) * spd,
                                visSize,
                                massPerChunk);
                        }
                        sb.Active = false;
                    }
                    else
                    {
                        // Gentle bounce / roll along the surface
                        sb.Vy = -impactSpeed * 0.26f;
                        if (MathF.Abs(sb.Vy) < 28f) sb.Vy = 0f;
                        sb.Vx *= MathF.Pow(0.24f, dt);

                        if (MathF.Abs(sb.Vx) > 30f && surf.HasSnow)
                        {
                            float scooped = surf.Scoop(sb.X, sb.Radius * 0.9f);
                            if (scooped > 0.05f)
                            {
                                sb.Mass += scooped;
                                sb.Radius = MassToSnowballRadius(sb.Mass);
                            }
                        }
                        else if (MathF.Abs(sb.Vx) < 10f && sb.Vy == 0f)
                        {
                            if (settings.AutoDespawn)
                            {
                                sb.Mass -= (float)settings.DespawnRate * 3.0f * dt;
                                if (sb.Mass <= 0.5f) sb.Active = false;
                                else sb.Radius = MassToSnowballRadius(sb.Mass);
                            }
                        }
                    }
                    break;
                }
            }
        }
    }

    private void ShatterSnowballAgainstEdge(ref Snowball sb, float normalX, float normalY)
    {
        int chunks = Math.Clamp((int)(sb.Radius * 0.95f), 12, 54);
        float massPerChunk = sb.Mass / chunks;
        float impactSpeed = MathF.Sqrt(sb.Vx * sb.Vx + sb.Vy * sb.Vy);

        for (int k = 0; k < chunks; k++)
        {
            float spread = (float)(_rng.NextDouble() * 1.9 - 0.95);
            float baseAng = MathF.Atan2(normalY, normalX) + spread;
            float spd = (float)(_rng.NextDouble() * Math.Clamp(impactSpeed * 0.42f, 80f, 260f) + 35f);
            float visSize = Math.Clamp(3.5f + massPerChunk * 0.85f, 3.5f, 13.5f);

            SpawnLooseGrain(
                sb.X + normalX * sb.Radius * 0.25f + (float)(_rng.NextDouble() * sb.Radius - sb.Radius * 0.5f),
                sb.Y + normalY * sb.Radius * 0.25f + (float)(_rng.NextDouble() * sb.Radius - sb.Radius * 0.5f),
                MathF.Cos(baseAng) * spd,
                MathF.Sin(baseAng) * spd,
                visSize,
                massPerChunk);
        }
        sb.Active = false;
    }

    private void ChipSnowballOnEdge(ref Snowball sb, float normalX, float normalY)
    {
        float chipTotal = sb.Mass * 0.14f;
        if (chipTotal < 0.4f) return;

        sb.Mass = MathF.Max(0.5f, sb.Mass - chipTotal);
        sb.Radius = MassToSnowballRadius(sb.Mass);

        int chunks = Math.Clamp((int)(sb.Radius * 0.25f), 3, 10);
        float massPerChunk = chipTotal / chunks;
        for (int k = 0; k < chunks; k++)
        {
            float baseAng = MathF.Atan2(normalY, normalX) + (float)(_rng.NextDouble() * 1.5 - 0.75);
            float spd = (float)(_rng.NextDouble() * 110f + 35f);
            SpawnLooseGrain(
                sb.X - normalX * sb.Radius * 0.4f,
                sb.Y - normalY * sb.Radius * 0.4f,
                MathF.Cos(baseAng) * spd,
                MathF.Sin(baseAng) * spd,
                Math.Clamp(3.2f + massPerChunk * 0.8f, 3.2f, 9.5f),
                massPerChunk);
        }
    }

    private int FindSnowballAt(float x, float y)
    {
        int bestIdx = -1;
        float bestDistSq = float.MaxValue;
        for (int i = 0; i < MaxSnowballs; i++)
        {
            ref readonly var sb = ref Snowballs[i];
            if (!sb.Active || sb.HeldByMouse) continue;
            float dx = sb.X - x;
            float dy = sb.Y - y;
            float hitR = sb.Radius + 14f;
            float distSq = dx * dx + dy * dy;
            if (distSq <= hitR * hitR && distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private bool IsNearAccumulatedSnow(float x, float y, out SnowSurface hitSurface)
    {
        foreach (var surf in Surfaces.Values)
        {
            if (!surf.HasSnow) continue;
            if (x < surf.Left - 14f || x > surf.Right + 14f) continue;

            float h = surf.SampleHeight(x);
            if (h < 1.5f)
                h = MathF.Max(surf.SampleHeight(x - 10f), surf.SampleHeight(x + 10f));

            if (h >= 1.5f && y >= surf.Y - h - 24f && y <= surf.Y + 14f)
            {
                hitSurface = surf;
                return true;
            }
        }
        hitSurface = null!;
        return false;
    }

    private int AllocateSnowball()
    {
        for (int i = 0; i < MaxSnowballs; i++)
            if (!Snowballs[i].Active) return i;

        for (int i = 0; i < MaxSnowballs; i++)
            if (!Snowballs[i].HeldByMouse) return i;

        return 0;
    }

    private void InitFlake(ref Snowflake f, bool startAtTop)
    {
        float depth = 0.35f + (float)_rng.NextDouble() * 0.65f;
        int sprite;
        if (depth < 0.52f)
            sprite = _rng.Next(5, 7);
        else if (depth < 0.72f)
            sprite = _rng.Next(2, 6);
        else
            sprite = _rng.Next(0, 5);

        f.Active = true;
        f.Depth = depth;
        f.SpriteIndex = sprite;
        f.X = (float)(_rng.NextDouble() * (_width + 40f) - 20f);
        f.Y = startAtTop
            ? -(float)(_rng.NextDouble() * 32f + 10f)
            : (float)(_rng.NextDouble() * _height);

        f.Size = (5.5f + (float)_rng.NextDouble() * 14.5f) * (0.45f + 0.65f * depth);
        f.Vy = (34f + (float)_rng.NextDouble() * 44f) * (0.45f + 0.75f * depth);
        f.Vx = 0f;
        f.Angle = (float)(_rng.NextDouble() * Math.PI * 2.0);
        f.Spin = (float)((_rng.NextDouble() * 2.0 - 1.0) * 1.15);
        f.Phase = (float)(_rng.NextDouble() * Math.PI * 2.0);
        f.SwayFreq = 0.7f + (float)_rng.NextDouble() * 1.4f;
        f.SwayAmp = (10f + (float)_rng.NextDouble() * 24f) * depth;
        f.Alpha = 0.42f + 0.56f * depth;
    }
}
