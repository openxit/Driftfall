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
    public bool CanExitScreen; // True when flung by the Right-Shift shovel so snow can be cleared off-screen!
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
    public int StackedOnIndex; // -1 if on ground/air, >= 0 if stacked on another snowball (Snowman!)
    public float X;
    public float Y;
    public float Vx;
    public float Vy;
    public float Mass;       // Exact conserved snow mass (cell-height units)
    public float Radius;     // Derived directly from Mass
    public float Angle;
    public float Life;
}

public struct SnowRobot
{
    public bool Active;
    public bool HeldByMouse;
    public long AssignedSurfaceId; // 0 = airborne/falling, <0 = taskbar/floor, >0 = specific window HWND
    public float X;
    public float Y;
    public float Vy;
    public int Dir;                // +1 = driving right, -1 = driving left
    public float WheelPhase;       // Animates bogie wheels & front snow auger
    public float HopperMass;       // Snow currently inside the robot's snow tank
    public float BlastCooldown;
    public bool IsVacuuming;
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
    public const int MaxRobots = 3;

    public readonly Snowflake[] Flakes = new Snowflake[MaxFlakePool];
    public readonly LooseGrain[] Loose = new LooseGrain[MaxLoosePool];
    public readonly Snowball[] Snowballs = new Snowball[MaxSnowballs];
    public readonly SnowRobot[] Robots = new SnowRobot[MaxRobots];
    public readonly Dictionary<long, SnowSurface> Surfaces = new(32);

    public float RobotSpeedMultiplier { get; set; } = 1.0f;

    public int ActiveRobotCount
    {
        get
        {
            int c = 0;
            for (int i = 0; i < MaxRobots; i++)
                if (Robots[i].Active) c++;
            return c;
        }
    }

    private readonly List<long> _staleSurfaceIds = new(16);
    private readonly Random _rng = new();

    private int _looseCursor;
    private int _frameCounter;
    private float _spawnAccumulator;
    private float _width;
    private float _height;

    // Mouse snowball & Right-Shift shovel state
    private volatile bool _mouseDown;
    private volatile bool _mouseWasDown;
    private volatile bool _shovelDown;
    private float _mouseX;
    private float _mouseY;
    private float _prevMouseX;
    private float _prevMouseY;
    private float _mouseVelX;
    private float _mouseVelY;
    private int _heldSnowballIdx = -1;
    private int _heldRobotIdx = -1;

    // Public render & hit-test state
    public bool ShovelActive => _shovelDown;
    public float ShovelX => _mouseX;
    public float ShovelY => _mouseY;
    public float ShovelTilt { get; private set; }
    public bool IsHoldingSnowball => _heldSnowballIdx >= 0 && Snowballs[_heldSnowballIdx].Active && Snowballs[_heldSnowballIdx].HeldByMouse;
    public bool IsHoldingRobot => _heldRobotIdx >= 0 && Robots[_heldRobotIdx].Active && Robots[_heldRobotIdx].HeldByMouse;

    public bool IsPointOverRobot(float localX, float localY)
    {
        return FindRobotAt(localX, localY) >= 0;
    }

    private int FindRobotAt(float localX, float localY)
    {
        for (int i = 0; i < MaxRobots; i++)
        {
            ref readonly var r = ref Robots[i];
            if (!r.Active) continue;
            // Robot visual bounds: 96x60 anchored bottom-center at (r.X, r.Y)
            if (localX >= r.X - 50f && localX <= r.X + 50f &&
                localY >= r.Y - 62f && localY <= r.Y + 8f)
            {
                return i;
            }
        }
        return -1;
    }

    public bool IsPointOverSnowball(float localX, float localY)
    {
        for (int i = 0; i < MaxSnowballs; i++)
        {
            ref readonly var sb = ref Snowballs[i];
            if (!sb.Active) continue;
            float dx = sb.X - localX;
            float dy = sb.Y - localY;
            float hitR = sb.Radius + 6f;
            if (dx * dx + dy * dy <= hitR * hitR)
                return true;
        }
        return false;
    }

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

    public void OnMouseEvent(bool isDown, bool rightShiftDown, float localX, float localY)
    {
        _mouseX = localX;
        _mouseY = localY;
        _mouseDown = isDown;
        _shovelDown = rightShiftDown;
    }

    public bool SpawnRobot()
    {
        int slot = -1;
        for (int i = 0; i < MaxRobots; i++)
        {
            if (!Robots[i].Active) { slot = i; break; }
        }
        if (slot < 0) return false;

        // Find primary taskbar/floor surface to spawn on
        float spawnY = _height - 40f;
        float minX = 80f, maxX = MathF.Max(160f, _width - 80f);
        long floorId = 0;
        foreach (var s in Surfaces.Values)
        {
            if (s.IsTaskbarOrFloor)
            {
                spawnY = s.Y;
                minX = s.Left + 60f;
                maxX = s.Right - 60f;
                floorId = s.SurfaceId;
                break;
            }
        }

        Robots[slot] = new SnowRobot
        {
            Active = true,
            HeldByMouse = false,
            AssignedSurfaceId = floorId,
            X = minX + (float)_rng.NextDouble() * MathF.Max(10f, maxX - minX),
            Y = spawnY,
            Vy = 0f,
            Dir = _rng.Next(2) == 0 ? 1 : -1,
            WheelPhase = 0f,
            HopperMass = 0f,
            BlastCooldown = 0f,
            IsVacuuming = false
        };
        return true;
    }

    public void RemoveOneRobot()
    {
        for (int i = MaxRobots - 1; i >= 0; i--)
        {
            if (Robots[i].Active)
            {
                if (_heldRobotIdx == i) _heldRobotIdx = -1;
                Robots[i].Active = false;
                return;
            }
        }
    }

    public void RecallAllRobots()
    {
        _heldRobotIdx = -1;
        for (int i = 0; i < MaxRobots; i++)
            Robots[i].Active = false;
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

    public static float MassToSnowballRadius(float mass, bool noLimit = false)
    {
        // Exact 1:1 geometric 2D area conservation: π * R² = mass * CellSize (4 px²)
        // Snowball grows ONLY by the exact amount of snow scooped!
        float maxR = noLimit ? 280f : 160f;
        float exactR = MathF.Sqrt(MathF.Max(0f, mass) * (SnowSurface.CellSize / MathF.PI));
        return Math.Clamp(exactR, 4.5f, maxR);
    }

    private static float MassToClumpDiameter(float mass)
    {
        // Exact 1:1 visual diameter matching the chunk's real 2D snow area
        return Math.Clamp(2.0f * MathF.Sqrt(MathF.Max(0.2f, mass) * (SnowSurface.CellSize / MathF.PI)), 3.2f, 22f);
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

    private void SpawnLooseGrain(float x, float y, float vx, float vy, float visualSize, float mass, bool canExitScreen = false)
    {
        int idx = _looseCursor;
        _looseCursor = (_looseCursor + 1) % MaxLoosePool;
        Loose[idx] = new LooseGrain
        {
            Active = true,
            CanExitScreen = canExitScreen,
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

            if (g.CanExitScreen)
            {
                // Shoveled snow flies straight out of the screen and disappears!
                if (g.X < -30f || g.X > _width + 30f || g.Y < -40f || g.Y > _height + 40f)
                {
                    g.Active = false;
                    continue;
                }
            }
            else
            {
                // Normal falling/bouncing snow stays inside outer desktop edges so no mass is lost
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
                        // Spread larger snow chunks naturally across a broader radius (no ugly narrow vertical spikes!)
                        if (g.Mass > 6f)
                            surf.DepositWide(g.X, g.Mass, MathF.Max(14f, g.Size * 1.45f), maxPile);
                        else
                            surf.Deposit(g.X, g.Mass, maxPile);
                        g.Active = false;
                        break;
                    }
                }
            }
        }

        // 4. Interactive Snowball Rolling & Mass-Conserving Throw/Splat Physics
        UpdateMouseSnowballs(dt, settings, maxPile);

        // 4b. Autonomous Taskbar Snow-Vac Robots
        UpdateRobots(dt);

        // 5. Smooth angle-of-repose relaxation every frame (prevents tall spiky stripes) & optional Auto-Melt
        float melt = settings.AutoDespawn ? (float)settings.DespawnRate * dt : 0f;

        foreach (var surf in Surfaces.Values)
        {
            if (!surf.HasSnow) continue;

            bool anyLeft = false;
            var h = surf.Heights;
            int n = surf.CellCount;

            // Natural packed snow slope (2.0px per 4px cell ≈ 27° smooth snowbanks, never vertical spikes)
            const float maxSlope = 2.0f;
            for (int c = 0; c < n - 1; c++)
            {
                float diff = h[c] - h[c + 1];
                if (diff > maxSlope)
                {
                    float transfer = (diff - maxSlope) * 0.36f;
                    h[c] -= transfer;
                    if (surf.VisibleMask[c + 1]) h[c + 1] = MathF.Min(maxPile, h[c + 1] + transfer);
                }
                else if (diff < -maxSlope)
                {
                    float transfer = (-diff - maxSlope) * 0.36f;
                    h[c + 1] -= transfer;
                    if (surf.VisibleMask[c]) h[c] = MathF.Min(maxPile, h[c] + transfer);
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

    private void UpdateRobots(float dt)
    {
        float speedMult = Math.Clamp(RobotSpeedMultiplier, 0.4f, 3.0f);

        // Find overall taskbar/floor patrol span across monitors
        float floorMinX = 0f;
        float floorMaxX = _width;
        bool hasFloor = false;
        foreach (var s in Surfaces.Values)
        {
            if (!s.IsTaskbarOrFloor) continue;
            if (!hasFloor)
            {
                floorMinX = s.Left;
                floorMaxX = s.Right;
                hasFloor = true;
            }
            else
            {
                floorMinX = MathF.Min(floorMinX, s.Left);
                floorMaxX = MathF.Max(floorMaxX, s.Right);
            }
        }

        for (int i = 0; i < MaxRobots; i++)
        {
            ref var r = ref Robots[i];
            if (!r.Active) continue;

            // If currently dragged by the user, follow cursor smoothly!
            if (r.HeldByMouse)
            {
                r.X = r.X * 0.2f + _mouseX * 0.8f;
                r.Y = r.Y * 0.2f + (_mouseY + 26f) * 0.8f;
                r.Vy = 0f;
                r.IsVacuuming = false;
                continue;
            }

            // Look up the robot's assigned surface (window or taskbar)
            SnowSurface? assigned = null;
            if (r.AssignedSurfaceId != 0 && Surfaces.TryGetValue(r.AssignedSurfaceId, out var found))
            {
                assigned = found;
            }
            else if (r.AssignedSurfaceId < 0 && hasFloor)
            {
                // Taskbar robot across multi-monitor: pick whichever taskbar is under X
                foreach (var s in Surfaces.Values)
                {
                    if (s.IsTaskbarOrFloor && r.X >= s.Left - 24f && r.X <= s.Right + 24f)
                    {
                        assigned = s;
                        r.AssignedSurfaceId = s.SurfaceId;
                        break;
                    }
                }
            }

            // If airborne (dropped by user OR its window was closed/minimized!), fall with gravity until landing on a window or taskbar!
            if (assigned is null)
            {
                r.AssignedSurfaceId = 0;
                r.IsVacuuming = false;
                r.Vy += 680f * dt;
                float prevY = r.Y;
                r.Y += r.Vy * dt;

                // Check landing on ANY visible window top edge or taskbar beneath the robot
                foreach (var surf in Surfaces.Values)
                {
                    if (r.X < surf.Left + 20f || r.X > surf.Right - 20f) continue;
                    int cell = Math.Clamp((int)((r.X - surf.Left) / SnowSurface.CellSize), 0, surf.CellCount - 1);
                    if (!surf.VisibleMask[cell]) continue;

                    if (prevY <= surf.Y + 14f && r.Y >= surf.Y)
                    {
                        r.Y = surf.Y;
                        r.Vy = 0f;
                        r.AssignedSurfaceId = surf.SurfaceId;
                        assigned = surf;
                        break;
                    }
                }

                // Safety floor if no taskbar surface is enabled
                if (assigned is null && r.Y > _height)
                {
                    r.Y = _height;
                    r.Vy = 0f;
                }
                continue;
            }

            // Seated on assigned surface (window OR taskbar!): ride along if window moves
            if (!assigned.IsTaskbarOrFloor)
            {
                float winDx = assigned.Left - assigned.PrevLeft;
                if (MathF.Abs(winDx) > 0.01f && MathF.Abs(winDx) < 300f)
                    r.X += winDx;
            }
            r.Y = assigned.Y;

            // Vacuum snow directly in front of the intake auger!
            r.IsVacuuming = false;
            float intakeX = r.X + r.Dir * 36f;
            float snowAhead = assigned.SampleHeight(intakeX);

            if (assigned.HasSnow)
            {
                float scooped = assigned.Scoop(intakeX, 24f);
                if (scooped > 0.08f)
                {
                    r.HopperMass = MathF.Min(120f, r.HopperMass + scooped);
                    r.IsVacuuming = true;
                }
            }

            // Patrol back and forth along this window's top edge OR across the taskbar!
            float baseSpeed = (snowAhead > 12f ? 62f : 94f) * speedMult;
            r.X += r.Dir * baseSpeed * dt;
            r.WheelPhase += baseSpeed * dt * 0.18f;

            float leftBound = assigned.IsTaskbarOrFloor
                ? floorMinX + 54f
                : assigned.Left + 46f;
            float rightBound = assigned.IsTaskbarOrFloor
                ? MathF.Max(leftBound + 40f, floorMaxX - 54f)
                : MathF.Max(leftBound + 10f, assigned.Right - 46f);

            if (r.X <= leftBound)
            {
                r.X = leftBound;
                r.Dir = 1;
            }
            else if (r.X >= rightBound)
            {
                r.X = rightBound;
                r.Dir = -1;
            }

            // Launch collected snow out past the nearest monitor edge using the top snow-blower cannon!
            r.BlastCooldown -= dt;
            if (r.HopperMass >= 4.5f && r.BlastCooldown <= 0f)
            {
                r.BlastCooldown = 0.075f / MathF.Sqrt(speedMult);
                float blastMass = MathF.Min(r.HopperMass, 11f);
                r.HopperMass -= blastMass;

                float distLeft = r.X;
                float distRight = _width - r.X;
                float targetDir = distLeft < distRight ? -1f : 1f;
                float distEdge = MathF.Min(distLeft, distRight);

                float launchVx = targetDir * Math.Clamp(340f + distEdge * 0.92f, 360f, 1350f);
                float launchVy = -Math.Clamp(340f + distEdge * 0.36f, 340f, 760f);

                float nozzleX = r.X - r.Dir * 18f;
                float nozzleY = r.Y - 48f;

                int puffs = Math.Clamp((int)MathF.Ceiling(blastMass / 3.2f), 2, 5);
                float massPerPuff = blastMass / puffs;
                float visSize = MassToClumpDiameter(massPerPuff);

                for (int k = 0; k < puffs; k++)
                {
                    SpawnLooseGrain(
                        nozzleX + (float)(_rng.NextDouble() * 8 - 4),
                        nozzleY + (float)(_rng.NextDouble() * 6 - 3),
                        launchVx + (float)(_rng.NextDouble() * 80 - 40),
                        launchVy + (float)(_rng.NextDouble() * 70 - 35),
                        visSize,
                        massPerPuff,
                        canExitScreen: true);
                }
            }
        }
    }

    private void UpdateMouseSnowballs(float dt, SnowSettings settings, float maxPile)
    {
        float rawVx = (_mouseX - _prevMouseX) / dt;
        float rawVy = (_mouseY - _prevMouseY) / dt;
        _mouseVelX = _mouseVelX * 0.60f + Math.Clamp(rawVx, -2200f, 2200f) * 0.40f;
        _mouseVelY = _mouseVelY * 0.60f + Math.Clamp(rawVy, -2200f, 2200f) * 0.40f;
        _prevMouseX = _mouseX;
        _prevMouseY = _mouseY;

        bool noLimit = settings.NoSnowLimit;

        // 0. RIGHT-SHIFT SNOW SHOVEL MODE: scoop & fling snow straight off the monitor edges!
        if (_shovelDown)
        {
            // Release any held snowball if user switches to shovel
            if (_heldSnowballIdx >= 0)
            {
                Snowballs[_heldSnowballIdx].HeldByMouse = false;
                _heldSnowballIdx = -1;
            }
            if (_heldRobotIdx >= 0)
            {
                Robots[_heldRobotIdx].HeldByMouse = false;
                _heldRobotIdx = -1;
            }

            // Smooth natural shovel tilt based on horizontal flick velocity
            float targetTilt = Math.Clamp(_mouseVelX * 0.00055f, -0.55f, 0.55f);
            ShovelTilt = ShovelTilt * 0.72f + targetTilt * 0.28f;

            float mouseSpeed = MathF.Sqrt(_mouseVelX * _mouseVelX + _mouseVelY * _mouseVelY);

            // Shovel scoops snow from surfaces along cursor and flings it with CanExitScreen = true!
            foreach (var surf in Surfaces.Values)
            {
                if (!surf.HasSnow) continue;
                if (_mouseX < surf.Left - 36f || _mouseX > surf.Right + 36f) continue;

                float h = surf.SampleHeight(_mouseX);
                if (h < 0.8f)
                    h = MathF.Max(surf.SampleHeight(_mouseX - 18f), surf.SampleHeight(_mouseX + 18f));

                if (h >= 0.8f && _mouseY >= surf.Y - h - 26f && _mouseY <= surf.Y + 26f)
                {
                    float scooped = surf.Scoop(_mouseX, 34f);
                    if (scooped > 0.15f)
                    {
                        // Fling chunks strongly in cursor direction (with upward lift so they arc out of the screen!)
                        int chunks = Math.Clamp((int)(scooped * 0.45f), 4, 24);
                        float massPerChunk = scooped / chunks;
                        float flingVx = MathF.Abs(_mouseVelX) > 40f
                            ? _mouseVelX * 1.15f
                            : (_mouseX < _width * 0.5f ? -320f : 320f);
                        float flingVy = MathF.Min(-160f, _mouseVelY * 0.95f - 140f);

                        for (int k = 0; k < chunks; k++)
                        {
                            float vx = flingVx + (float)(_rng.NextDouble() * 140 - 70);
                            float vy = flingVy + (float)(_rng.NextDouble() * 110 - 55);
                            float visSize = Math.Clamp(3.8f + massPerChunk * 0.8f, 3.8f, 13.0f);
                            SpawnLooseGrain(
                                _mouseX + (float)(_rng.NextDouble() * 34 - 17),
                                MathF.Min(_mouseY, surf.Y - 4f) - (float)(_rng.NextDouble() * 12),
                                vx, vy, visSize, massPerChunk,
                                canExitScreen: true);
                        }
                    }
                }
            }

            // Shovel can also smack/fling snowballs away!
            if (mouseSpeed > 80f)
            {
                for (int i = 0; i < MaxSnowballs; i++)
                {
                    ref var sb = ref Snowballs[i];
                    if (!sb.Active || sb.HeldByMouse) continue;
                    float dx = sb.X - _mouseX;
                    float dy = sb.Y - _mouseY;
                    float reach = sb.Radius + 30f;
                    if (dx * dx + dy * dy <= reach * reach)
                    {
                        sb.StackedOnIndex = -1;
                        sb.Vx = _mouseVelX * 0.85f;
                        sb.Vy = MathF.Min(-180f, _mouseVelY * 0.85f - 120f);
                    }
                }
            }

            _mouseWasDown = _mouseDown;
        }
        else if (settings.InteractiveSnowballs || ActiveRobotCount > 0)
        {
            if (_mouseDown && !_mouseWasDown)
            {
                // 0. Check if user grabbed a Snow-Vac Robot to pick it up and place it on any window edge!
                int robotIdx = FindRobotAt(_mouseX, _mouseY);
                if (robotIdx >= 0)
                {
                    _heldRobotIdx = robotIdx;
                    ref var rob = ref Robots[robotIdx];
                    rob.HeldByMouse = true;
                    rob.AssignedSurfaceId = 0;
                    rob.Vy = 0f;
                }
                else if (settings.InteractiveSnowballs)
                {
                    // 1. Check if user clicked an existing intact snowball on the ground to pick it back up!
                    int pickedIdx = FindSnowballAt(_mouseX, _mouseY);
                    if (pickedIdx >= 0)
                    {
                        _heldSnowballIdx = pickedIdx;
                        ref var existing = ref Snowballs[pickedIdx];
                        existing.HeldByMouse = true;
                        existing.StackedOnIndex = -1;
                        existing.Vx = 0f;
                        existing.Vy = 0f;
                        existing.Life = 60f;
                        UnstackAbove(pickedIdx);
                    }
                    else if (IsNearAccumulatedSnow(_mouseX, _mouseY, out var surf))
                    {
                        // 2. Otherwise start rolling a brand-new snowball from accumulated snow
                        float initialScoop = surf.Scoop(_mouseX, 14f);
                        if (initialScoop > 0.2f)
                        {
                            _heldSnowballIdx = AllocateSnowball();
                            if (_heldSnowballIdx >= 0)
                            {
                                float startMass = initialScoop;
                                float startR = MassToSnowballRadius(startMass, noLimit);
                                Snowballs[_heldSnowballIdx] = new Snowball
                                {
                                    Active = true,
                                    HeldByMouse = true,
                                    StackedOnIndex = -1,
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
            }
            else if (!_mouseDown && _mouseWasDown && _heldRobotIdx >= 0)
            {
                // Drop the robot -> it will fall gently onto whichever window or taskbar is below!
                if (Robots[_heldRobotIdx].Active)
                {
                    Robots[_heldRobotIdx].HeldByMouse = false;
                    Robots[_heldRobotIdx].AssignedSurfaceId = 0;
                    Robots[_heldRobotIdx].Vy = 40f;
                }
                _heldRobotIdx = -1;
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
                        if (distY >= -24f && distY <= sb.Radius + 36f)
                        {
                            if (MathF.Abs(_mouseY - surf.Y) < sb.Radius + 30f)
                                sb.Y = MathF.Min(sb.Y, surf.Y - sb.Radius * 0.85f);

                            float scooped = surf.Scoop(sb.X, MathF.Max(12f, sb.Radius * 1.15f));
                            if (scooped > 0.05f)
                            {
                                sb.Mass += scooped;
                                sb.Radius = MassToSnowballRadius(sb.Mass, noLimit);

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
            _mouseWasDown = _mouseDown;
        }
        else if (_heldSnowballIdx >= 0)
        {
            Snowballs[_heldSnowballIdx].HeldByMouse = false;
            _heldSnowballIdx = -1;
            _mouseWasDown = _mouseDown;
        }
        else
        {
            _mouseWasDown = _mouseDown;
        }

        // Simulate free-flying / rolling / stacked snowballs
        for (int i = 0; i < MaxSnowballs; i++)
        {
            ref var sb = ref Snowballs[i];
            if (!sb.Active || sb.HeldByMouse) continue;

            if (settings.AutoDespawn)
                sb.Life -= dt;

            if (sb.Life <= 0f || sb.Y > _height + 240f || sb.X < -240f || sb.X > _width + 240f)
            {
                UnstackAbove(i);
                sb.Active = false;
                continue;
            }

            // If stacked on another snowball (Snowman!), stay cleanly seated unless base moves/disappears
            if (sb.StackedOnIndex >= 0)
            {
                int baseIdx = sb.StackedOnIndex;
                if (baseIdx >= MaxSnowballs || !Snowballs[baseIdx].Active || Snowballs[baseIdx].HeldByMouse ||
                    MathF.Abs(Snowballs[baseIdx].Vx) > 25f || MathF.Abs(Snowballs[baseIdx].Vy) > 25f)
                {
                    sb.StackedOnIndex = -1;
                }
                else
                {
                    ref readonly var baseBall = ref Snowballs[baseIdx];
                    float targetY = baseBall.Y - (baseBall.Radius + sb.Radius) * 0.84f;
                    sb.Y = targetY;
                    // Gently center slightly for stable snowman look without teleporting
                    sb.X = sb.X * 0.94f + baseBall.X * 0.06f;
                    sb.Vx = 0f;
                    sb.Vy = 0f;
                    continue;
                }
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
                    ChipSnowballOnEdge(ref sb, normalX: 1f, normalY: 0f, noLimit);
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
                    ChipSnowballOnEdge(ref sb, normalX: -1f, normalY: 0f, noLimit);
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
                    ChipSnowballOnEdge(ref sb, normalX: 0f, normalY: 1f, noLimit);
                    sb.Vy = -sb.Vy * 0.45f;
                }
            }

            // SNOWMAN STACKING: Check if this snowball lands gently on top of another resting snowball!
            bool landedOnBall = false;
            if (sb.Vy >= 0f)
            {
                for (int j = 0; j < MaxSnowballs; j++)
                {
                    if (j == i) continue;
                    ref var other = ref Snowballs[j];
                    if (!other.Active || other.HeldByMouse) continue;

                    float dx = sb.X - other.X;
                    float stackDistY = (other.Radius + sb.Radius) * 0.84f;
                    float targetY = other.Y - stackDistY;

                    // Horizontally aligned above the other snowball and touching its top
                    if (MathF.Abs(dx) <= other.Radius * 0.82f &&
                        prevY <= targetY + 24f &&
                        sb.Y >= targetY &&
                        sb.Y < other.Y)
                    {
                        if (sb.Vy > 320f)
                        {
                            // Hard smash knocks the snowman apart!
                            other.Vx += sb.Vx * 0.35f + (dx >= 0 ? -90f : 90f);
                            other.StackedOnIndex = -1;
                            UnstackAbove(j);
                            ShatterSnowballAgainstEdge(ref sb, normalX: 0f, normalY: -1f);
                        }
                        else
                        {
                            // Gentle placement -> stacks cleanly into a Snowman!
                            sb.Y = targetY;
                            sb.Vx = 0f;
                            sb.Vy = 0f;
                            sb.StackedOnIndex = j;
                        }
                        landedOnBall = true;
                        break;
                    }
                }
            }
            if (landedOnBall) continue;

            foreach (var surf in Surfaces.Values)
            {
                if (sb.X < surf.Left || sb.X > surf.Right) continue;
                int cell = (int)((sb.X - surf.Left) / SnowSurface.CellSize);
                if (cell < 0 || cell >= surf.CellCount || !surf.VisibleMask[cell]) continue;

                float groundY = surf.Y - surf.Heights[cell] * 0.45f - sb.Radius * 0.85f;
                if (prevY <= groundY + 24f && sb.Y >= groundY && sb.Vy > 0f)
                {
                    float impactSpeed = sb.Vy;
                    sb.Y = groundY;

                    if (impactSpeed > 260f)
                    {
                        float directMass = sb.Mass * 0.55f;
                        float burstTotalMass = sb.Mass * 0.45f;

                        surf.DepositWide(sb.X, directMass, sb.Radius * 1.45f, maxPile);

                        int chunks = Math.Clamp((int)MathF.Ceiling(burstTotalMass / 7.0f), 14, 180);
                        float massPerChunk = burstTotalMass / chunks;
                        float visSize = MassToClumpDiameter(massPerChunk);
                        for (int k = 0; k < chunks; k++)
                        {
                            float ang = (float)(_rng.NextDouble() * Math.PI);
                            float spd = (float)(_rng.NextDouble() * (140f + sb.Radius * 2.4f) + 35f);
                            SpawnLooseGrain(
                                sb.X + (float)(_rng.NextDouble() * sb.Radius * 1.4f - sb.Radius * 0.7f),
                                surf.Y - (float)(_rng.NextDouble() * sb.Radius * 0.8f),
                                MathF.Cos(ang) * spd + sb.Vx * 0.25f,
                                -MathF.Sin(ang) * spd,
                                visSize * (0.85f + (float)_rng.NextDouble() * 0.35f),
                                massPerChunk);
                        }
                        UnstackAbove(i);
                        sb.Active = false;
                    }
                    else
                    {
                        sb.Vy = -impactSpeed * 0.26f;
                        if (MathF.Abs(sb.Vy) < 28f) sb.Vy = 0f;
                        sb.Vx *= MathF.Pow(0.24f, dt);

                        if (MathF.Abs(sb.Vx) > 30f && surf.HasSnow)
                        {
                            float scooped = surf.Scoop(sb.X, sb.Radius * 0.9f);
                            if (scooped > 0.05f)
                            {
                                sb.Mass += scooped;
                                sb.Radius = MassToSnowballRadius(sb.Mass, noLimit);
                            }
                        }
                        else if (MathF.Abs(sb.Vx) < 10f && sb.Vy == 0f)
                        {
                            if (settings.AutoDespawn)
                            {
                                sb.Mass -= (float)settings.DespawnRate * 3.0f * dt;
                                if (sb.Mass <= 0.5f) { UnstackAbove(i); sb.Active = false; }
                                else sb.Radius = MassToSnowballRadius(sb.Mass, noLimit);
                            }
                        }
                    }
                    break;
                }
            }
        }
    }

    private void UnstackAbove(int baseIdx)
    {
        for (int k = 0; k < MaxSnowballs; k++)
        {
            if (Snowballs[k].Active && Snowballs[k].StackedOnIndex == baseIdx)
                Snowballs[k].StackedOnIndex = -1;
        }
    }

    private void ShatterSnowballAgainstEdge(ref Snowball sb, float normalX, float normalY)
    {
        // Spawn a realistic dense cloud of chunks proportional to the snowball's real Mass (up to 240 chunks!)
        // so big snowballs visibly burst into lots of real snow and land evenly instead of spiky stripes!
        int chunks = Math.Clamp((int)MathF.Ceiling(sb.Mass / 7.5f), 16, 240);
        float massPerChunk = sb.Mass / chunks;
        float baseVisSize = MassToClumpDiameter(massPerChunk);
        float impactSpeed = MathF.Sqrt(sb.Vx * sb.Vx + sb.Vy * sb.Vy);

        for (int k = 0; k < chunks; k++)
        {
            // Scatter chunks throughout the snowball's actual circular volume so it visually disintegrates!
            float rAng = (float)(_rng.NextDouble() * Math.PI * 2.0);
            float rDist = MathF.Sqrt((float)_rng.NextDouble()) * sb.Radius * 0.92f;
            float spawnX = Math.Clamp(sb.X + MathF.Cos(rAng) * rDist, 4f, _width - 4f);
            float spawnY = Math.Clamp(sb.Y + MathF.Sin(rAng) * rDist, 4f, _height - 4f);

            // Wide inward spray fan so landed snow spreads out naturally across the taskbar/windows
            float spread = (float)(_rng.NextDouble() * 2.4 - 1.2);
            float baseAng = MathF.Atan2(normalY, normalX) + spread;
            float spd = (float)(_rng.NextDouble() * Math.Clamp(impactSpeed * 0.55f, 110f, 380f) + 45f);
            float visSize = baseVisSize * (0.80f + (float)_rng.NextDouble() * 0.45f);

            SpawnLooseGrain(
                spawnX,
                spawnY,
                MathF.Cos(baseAng) * spd,
                MathF.Sin(baseAng) * spd + (float)(_rng.NextDouble() * 60 - 30),
                visSize,
                massPerChunk);
        }
        sb.Active = false;
    }

    private void ChipSnowballOnEdge(ref Snowball sb, float normalX, float normalY, bool noLimit)
    {
        float chipTotal = sb.Mass * 0.14f;
        if (chipTotal < 0.4f) return;

        sb.Mass = MathF.Max(0.5f, sb.Mass - chipTotal);
        sb.Radius = MassToSnowballRadius(sb.Mass, noLimit);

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
