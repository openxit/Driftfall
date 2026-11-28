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
    public float Size;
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
    public float Radius;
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

    public void Deposit(float x, float amount, float maxHeight)
    {
        int center = (int)((x - Left) / CellSize);
        if (center < 0 || center >= CellCount) return;

        // Smooth Gaussian kernel across 5 cells so snow forms soft natural mounds
        const float w0 = 0.40f;
        const float w1 = 0.22f;
        const float w2 = 0.08f;

        AddCell(center, amount * w0, maxHeight);
        AddCell(center - 1, amount * w1, maxHeight);
        AddCell(center + 1, amount * w1, maxHeight);
        AddCell(center - 2, amount * w2, maxHeight);
        AddCell(center + 2, amount * w2, maxHeight);
        HasSnow = true;
    }

    private void AddCell(int idx, float delta, float maxHeight)
    {
        if (idx < 0 || idx >= CellCount || !VisibleMask[idx]) return;
        float h = Heights[idx] + delta;
        Heights[idx] = h > maxHeight ? maxHeight : h;
    }

    public float Scoop(float x, float radiusPx)
    {
        int center = (int)((x - Left) / CellSize);
        int span = Math.Max(1, (int)(radiusPx / CellSize));
        int start = Math.Max(0, center - span);
        int end = Math.Min(CellCount - 1, center + span);

        float scooped = 0f;
        for (int i = start; i <= end; i++)
        {
            if (Heights[i] <= 0.1f) continue;
            float dist = MathF.Abs((Left + i * CellSize) - x);
            float factor = Math.Clamp(1f - dist / (radiusPx + CellSize), 0.15f, 1f);
            float take = Heights[i] * MathF.Min(0.88f, factor * 0.92f);
            Heights[i] -= take;
            if (Heights[i] < 0.08f) Heights[i] = 0f;
            scooped += take;
        }
        return scooped;
    }
}

public sealed class SnowPhysics
{
    public const int MaxFlakePool = 1200;
    public const int MaxLoosePool = 1800;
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

    // Mouse snowball state (updated from low-level mouse hook)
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

    public void OnMouseMove(float localX, float localY)
    {
        _mouseX = localX;
        _mouseY = localY;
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
                float dx = info.Left - surf.Left;
                float dy = info.Y - surf.Y;

                // If window moved abruptly/fast, shed a fraction of snow as falling loose grains!
                float speed = MathF.Sqrt(dx * dx + dy * dy);
                if (!surf.IsTaskbarOrFloor && surf.HasSnow && speed > 18f)
                {
                    float shedRatio = Math.Clamp((speed - 16f) / 70f, 0.15f, 0.85f);
                    ShedSurfaceSnow(surf, shedRatio, dx * 2.5f, dy * 1.5f);
                }

                surf.PrevLeft = surf.Left;
                surf.PrevY = surf.Y;
                surf.Y = info.Y;
                surf.ResizeIfNeeded(info.Left, info.Right);
            }

            // Update visibility mask for this surface (occluded regions release their snow!)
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
                    if (!surf.VisibleMask[c] && surf.Heights[c] > 0.3f)
                    {
                        if ((c & 1) == 0)
                        {
                            SpawnLooseGrain(
                                surf.Left + c * SnowSurface.CellSize,
                                surf.Y - surf.Heights[c] * 0.5f,
                                (float)(_rng.NextDouble() * 30 - 15),
                                (float)(_rng.NextDouble() * 20),
                                Math.Clamp(surf.Heights[c] * 0.45f, 2.2f, 6.5f));
                        }
                        surf.Heights[c] = 0f;
                    }
                }
            }

            surf.LastSeenFrame = _frameCounter;
        }

        // Any surface that disappeared (window closed or minimized!) drops ALL its snow!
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
                    ShedSurfaceSnow(gone, 1.0f, 0f, 10f);
                }
                Surfaces.Remove(id);
            }
        }
    }

    private void ShedSurfaceSnow(SnowSurface surf, float ratio, float inheritVx, float inheritVy)
    {
        for (int c = 0; c < surf.CellCount; c++)
        {
            float h = surf.Heights[c];
            if (h < 0.4f) continue;

            float drop = h * ratio;
            surf.Heights[c] = ratio >= 0.99f ? 0f : h - drop;

            // Spawn 1-3 falling chunks depending on pile height
            int chunks = h > 16f ? 2 : 1;
            if ((c & 1) == 0 || h > 8f)
            {
                for (int k = 0; k < chunks; k++)
                {
                    float px = surf.Left + c * SnowSurface.CellSize + (float)(_rng.NextDouble() * 4 - 2);
                    float py = surf.Y - (float)(_rng.NextDouble() * MathF.Min(h, 24f));
                    float vx = Math.Clamp(inheritVx, -160f, 160f) + (float)(_rng.NextDouble() * 56 - 28);
                    float vy = Math.Clamp(inheritVy, -40f, 80f) + (float)(_rng.NextDouble() * 35 - 10);
                    float size = Math.Clamp(2.5f + drop * 0.35f, 2.5f, 7.5f);
                    SpawnLooseGrain(px, py, vx, vy, size);
                }
            }
        }
        if (ratio >= 0.99f) surf.HasSnow = false;
    }

    private void SpawnLooseGrain(float x, float y, float vx, float vy, float size)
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
            Size = size,
            Alpha = 0.92f,
            Life = 7.0f
        };
    }

    public void Step(float dt, SnowSettings settings)
    {
        dt = Math.Clamp(dt, 0.001f, 0.05f);

        float fallSpeed = (float)settings.FallSpeed;
        float intensity = (float)settings.Intensity;
        float wind = (float)settings.WindStrength * 55f;
        float maxPile = (float)settings.MaxPileHeight;
        int maxFlakes = Math.Clamp(settings.MaxFlakes, 40, MaxFlakePool);

        // 1. Spawn new snowflakes up to MaxFlakes
        float spawnRate = 38f * intensity * (0.5f + 0.5f * fallSpeed);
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

        // Deactivate excess flakes if user lowered MaxFlakes slider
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

            // Wrap horizontally across virtual screen
            if (f.X < -24f) f.X += _width + 48f;
            else if (f.X > _width + 24f) f.X -= _width + 48f;

            // Check landing on any surface (only mid & near flakes or all flakes if depth > 0.42)
            bool landed = false;
            if (f.Depth > 0.40f && dy > 0)
            {
                foreach (var surf in Surfaces.Values)
                {
                    if (f.X < surf.Left || f.X > surf.Right) continue;
                    int cell = (int)((f.X - surf.Left) / SnowSurface.CellSize);
                    if (cell < 0 || cell >= surf.CellCount || !surf.VisibleMask[cell]) continue;

                    float surfaceTop = surf.Y - surf.Heights[cell];
                    if (prevY <= surfaceTop + 4f && f.Y >= surfaceTop)
                    {
                        float deposit = (0.55f + f.Size * 0.14f);
                        surf.Deposit(f.X, deposit, maxPile);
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

        // 3. Update loose falling snow grains (from moved/closed windows & snowball bursts)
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

            g.Vy += 480f * dt; // Gravity
            g.Vx += (wind * 0.35f - g.Vx * 0.6f) * dt; // Gentle air drag + wind
            float prevY = g.Y;
            g.X += g.Vx * dt;
            g.Y += g.Vy * dt;

            if (g.Y > _height + 30f)
            {
                g.Active = false;
                continue;
            }

            // Land on lower windows or taskbar
            if (g.Vy > 0f)
            {
                foreach (var surf in Surfaces.Values)
                {
                    if (g.X < surf.Left || g.X > surf.Right) continue;
                    int cell = (int)((g.X - surf.Left) / SnowSurface.CellSize);
                    if (cell < 0 || cell >= surf.CellCount || !surf.VisibleMask[cell]) continue;

                    float surfaceTop = surf.Y - surf.Heights[cell];
                    if (prevY <= surfaceTop + 10f && g.Y >= surfaceTop)
                    {
                        surf.Deposit(g.X, g.Size * 0.45f, maxPile);
                        g.Active = false;
                        break;
                    }
                }
            }
        }

        // 4. Interactive Snowball Rolling & Snowball Physics
        UpdateMouseSnowballs(dt, settings, maxPile);

        // 5. Smooth angle-of-repose relaxation & optional Auto-Melt / Despawn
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
                // Smooth steep slopes so snowdrifts always look natural and wind-sculpted
                const float maxSlope = 1.65f;
                for (int c = 0; c < n - 1; c++)
                {
                    float diff = h[c] - h[c + 1];
                    if (diff > maxSlope)
                    {
                        float transfer = (diff - maxSlope) * 0.32f;
                        h[c] -= transfer;
                        if (surf.VisibleMask[c + 1]) h[c + 1] = MathF.Min(maxPile, h[c + 1] + transfer);
                    }
                    else if (diff < -maxSlope)
                    {
                        float transfer = (-diff - maxSlope) * 0.32f;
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
        _mouseVelX = _mouseVelX * 0.65f + Math.Clamp(rawVx, -1600f, 1600f) * 0.35f;
        _mouseVelY = _mouseVelY * 0.65f + Math.Clamp(rawVy, -1600f, 1600f) * 0.35f;
        _prevMouseX = _mouseX;
        _prevMouseY = _mouseY;

        if (settings.InteractiveSnowballs)
        {
            if (_mouseDown && !_mouseWasDown)
            {
                // Check if user clicked on or right near accumulated snow
                if (IsNearAccumulatedSnow(_mouseX, _mouseY, out var surf))
                {
                    _heldSnowballIdx = AllocateSnowball();
                    if (_heldSnowballIdx >= 0)
                    {
                        Snowballs[_heldSnowballIdx] = new Snowball
                        {
                            Active = true,
                            HeldByMouse = true,
                            X = _mouseX,
                            Y = MathF.Min(_mouseY, surf.Y - 6f),
                            Radius = 7.5f,
                            Angle = 0f,
                            Life = 18f
                        };
                    }
                }
            }
            else if (_mouseDown && _heldSnowballIdx >= 0)
            {
                ref var sb = ref Snowballs[_heldSnowballIdx];
                if (sb.Active && sb.HeldByMouse)
                {
                    float prevX = sb.X;
                    sb.X = sb.X * 0.25f + _mouseX * 0.75f;
                    sb.Y = sb.Y * 0.25f + _mouseY * 0.75f;

                    float movedX = sb.X - prevX;
                    if (MathF.Abs(movedX) > 0.3f)
                    {
                        sb.Angle += movedX / MathF.Max(6f, sb.Radius);
                    }

                    // Scoop snow from any surface the rolling snowball touches!
                    foreach (var surf in Surfaces.Values)
                    {
                        if (!surf.HasSnow) continue;
                        if (sb.X < surf.Left - sb.Radius || sb.X > surf.Right + sb.Radius) continue;

                        float distY = surf.Y - sb.Y;
                        if (distY >= -16f && distY <= sb.Radius + 28f)
                        {
                            // Keep ball rolling smoothly along the surface if dragged horizontally near it
                            if (MathF.Abs(_mouseY - surf.Y) < sb.Radius + 24f)
                                sb.Y = MathF.Min(sb.Y, surf.Y - sb.Radius * 0.85f);

                            float scooped = surf.Scoop(sb.X, sb.Radius * 1.15f);
                            if (scooped > 0.05f)
                            {
                                // Area grows proportional to scooped snow volume
                                float area = sb.Radius * sb.Radius + scooped * 6.5f;
                                sb.Radius = MathF.Min(46f, MathF.Sqrt(area));

                                // Kick up a couple of tiny powder grains as it rolls
                                if (_rng.NextDouble() < 0.45)
                                {
                                    SpawnLooseGrain(
                                        sb.X - MathF.Sign(movedX) * sb.Radius * 0.6f,
                                        sb.Y + sb.Radius * 0.5f,
                                        -movedX * 1.5f + (float)(_rng.NextDouble() * 40 - 20),
                                        -(float)(_rng.NextDouble() * 65 + 20),
                                        (float)(_rng.NextDouble() * 2.5 + 2.0));
                                }
                            }
                        }
                    }
                }
            }
            else if (!_mouseDown && _mouseWasDown && _heldSnowballIdx >= 0)
            {
                // Release / throw the snowball with cursor momentum!
                ref var sb = ref Snowballs[_heldSnowballIdx];
                if (sb.Active)
                {
                    sb.HeldByMouse = false;
                    sb.Vx = Math.Clamp(_mouseVelX * 0.65f, -950f, 950f);
                    sb.Vy = Math.Clamp(_mouseVelY * 0.65f, -950f, 450f);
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

            sb.Life -= dt;
            if (sb.Life <= 0f || sb.Y > _height + 80f || sb.X < -100f || sb.X > _width + 100f)
            {
                sb.Active = false;
                continue;
            }

            sb.Vy += 680f * dt; // Gravity
            float prevY = sb.Y;
            sb.X += sb.Vx * dt;
            sb.Y += sb.Vy * dt;
            sb.Angle += (sb.Vx * dt) / MathF.Max(6f, sb.Radius);

            // Collide with surfaces
            foreach (var surf in Surfaces.Values)
            {
                if (sb.X < surf.Left || sb.X > surf.Right) continue;
                int cell = (int)((sb.X - surf.Left) / SnowSurface.CellSize);
                if (cell < 0 || cell >= surf.CellCount || !surf.VisibleMask[cell]) continue;

                float groundY = surf.Y - surf.Heights[cell] * 0.5f - sb.Radius * 0.85f;
                if (prevY <= groundY + 18f && sb.Y >= groundY && sb.Vy > 0f)
                {
                    float impactSpeed = sb.Vy;
                    sb.Y = groundY;

                    if (impactSpeed > 260f)
                    {
                        // Hard splat! Burst into powder and deposit snow onto the surface
                        int burst = Math.Clamp((int)(sb.Radius * 0.9f), 8, 28);
                        for (int k = 0; k < burst; k++)
                        {
                            float ang = (float)(_rng.NextDouble() * Math.PI);
                            float spd = (float)(_rng.NextDouble() * 140 + 30);
                            SpawnLooseGrain(
                                sb.X + (float)(_rng.NextDouble() * sb.Radius - sb.Radius * 0.5f),
                                surf.Y - sb.Radius * 0.3f,
                                MathF.Cos(ang) * spd + sb.Vx * 0.25f,
                                -MathF.Sin(ang) * spd,
                                (float)(_rng.NextDouble() * 3.5 + 2.5));
                        }
                        surf.Deposit(sb.X, sb.Radius * 0.75f, maxPile);
                        surf.Deposit(sb.X - sb.Radius * 0.5f, sb.Radius * 0.45f, maxPile);
                        surf.Deposit(sb.X + sb.Radius * 0.5f, sb.Radius * 0.45f, maxPile);
                        sb.Active = false;
                    }
                    else
                    {
                        // Gentle bounce / roll along the surface
                        sb.Vy = -impactSpeed * 0.28f;
                        if (MathF.Abs(sb.Vy) < 25f) sb.Vy = 0f;
                        sb.Vx *= MathF.Pow(0.25f, dt);

                        // While rolling fast enough, scoop a little more snow!
                        if (MathF.Abs(sb.Vx) > 35f && surf.HasSnow)
                        {
                            float scooped = surf.Scoop(sb.X, sb.Radius * 0.8f);
                            if (scooped > 0.05f)
                            {
                                sb.Radius = MathF.Min(46f, MathF.Sqrt(sb.Radius * sb.Radius + scooped * 4f));
                            }
                        }
                        else if (MathF.Abs(sb.Vx) < 12f && sb.Vy == 0f)
                        {
                            // Rests gently and eventually melts if AutoDespawn is on
                            if (settings.AutoDespawn)
                            {
                                sb.Radius -= (float)settings.DespawnRate * 0.4f * dt;
                                if (sb.Radius < 3f) sb.Active = false;
                            }
                        }
                    }
                    break;
                }
            }
        }
    }

    private bool IsNearAccumulatedSnow(float x, float y, out SnowSurface hitSurface)
    {
        foreach (var surf in Surfaces.Values)
        {
            if (!surf.HasSnow) continue;
            if (x < surf.Left - 12f || x > surf.Right + 12f) continue;

            float h = surf.SampleHeight(x);
            // Also check neighbors in case cursor is right at edge of a mound
            if (h < 2f)
                h = MathF.Max(surf.SampleHeight(x - 10f), surf.SampleHeight(x + 10f));

            if (h >= 2.0f && y >= surf.Y - h - 22f && y <= surf.Y + 14f)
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

        // Evict oldest non-held snowball
        for (int i = 0; i < MaxSnowballs; i++)
            if (!Snowballs[i].HeldByMouse) return i;

        return 0;
    }

    private void InitFlake(ref Snowflake f, bool startAtTop)
    {
        float depth = 0.35f + (float)_rng.NextDouble() * 0.65f; // 0.35..1.0
        int sprite;
        if (depth < 0.52f)
            sprite = _rng.Next(5, 7); // Soft distant bokeh / powder flakes
        else if (depth < 0.72f)
            sprite = _rng.Next(2, 6); // Mix of plates, stars, powder
        else
            sprite = _rng.Next(0, 5); // Crisp high-detail 6-fold dendritic crystals!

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
