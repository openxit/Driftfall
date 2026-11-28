using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Driftfall.Models;
using Driftfall.Native;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DCommon;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Driftfall.Engine;

/// <summary>
/// Hardware-accelerated Direct3D11 + Direct2D 1.1 + DirectComposition desktop snow overlay.
/// Renders zero-copy per-pixel premultiplied alpha directly in Windows DWM with minimal CPU/GPU/RAM.
/// </summary>
public sealed class SnowOverlayEngine : IDisposable
{
    private const string OverlayClassName = "DriftfallOverlayClass";

    private readonly object _settingsLock = new();
    private SnowSettings _settings;

    private Thread? _renderThread;
    private volatile bool _running;
    private volatile bool _clearRequested;

    // Pinned delegates so GC never collects Win32 callbacks
    private Win32.WndProc? _wndProcDelegate;
    private Win32.LowLevelMouseProc? _mouseHookDelegate;

    private nint _hwnd;
    private nint _mouseHook;
    private int _virtX;
    private int _virtY;
    private int _virtW;
    private int _virtH;

    // DirectX / DirectComposition objects (owned strictly by render thread)
    private ID3D11Device? _d3dDevice;
    private IDXGIDevice? _dxgiDevice;
    private IDXGISwapChain1? _swapChain;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;
    private ID2D1Factory1? _d2dFactory;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _d2dContext;
    private ID2D1Bitmap1? _targetBitmap;
    private SnowflakeAtlas? _atlas;

    private ID2D1SolidColorBrush? _snowBodyBrush;
    private ID2D1SolidColorBrush? _snowRimBrush;
    private ID2D1SolidColorBrush? _snowShadowBrush;

    private SnowPhysics? _physics;
    private readonly WindowTracker _windowTracker = new();
    private readonly List<TrackedSurfaceInfo> _trackedSurfaces = new(32);

    public bool IsRunning => _running;

    public SnowOverlayEngine(SnowSettings initialSettings)
    {
        _settings = initialSettings.Clone();
    }

    public void UpdateSettings(SnowSettings newSettings)
    {
        lock (_settingsLock)
        {
            _settings = newSettings.Clone();
        }
    }

    public void ClearSnow()
    {
        _clearRequested = true;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _renderThread = new Thread(RenderLoop)
        {
            Name = "Driftfall.RenderLoop",
            IsBackground = true,
            Priority = ThreadPriority.Normal
        };
        _renderThread.Start();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _renderThread?.Join(2000);
        _renderThread = null;
    }

    private void RenderLoop()
    {
        try
        {
            CreateOverlayWindow();
            InitDirectComposition();
            InstallMouseHook();

            _physics = new SnowPhysics(_virtW, _virtH);

            // Release one-time startup/atlas initialization memory back to Windows
            GC.Collect(2, GCCollectionMode.Optimized, false);
            Win32.EmptyWorkingSet(Win32.GetCurrentProcess());

            var sw = Stopwatch.StartNew();
            double lastFrameTime = sw.Elapsed.TotalSeconds;
            double lastWindowPoll = -1.0;

            while (_running)
            {
                double frameStart = sw.Elapsed.TotalSeconds;

                // Drain Win32 messages (keeps overlay window & low-level mouse hook responsive)
                while (Win32.PeekMessage(out var msg, 0, 0, 0, Win32.PM_REMOVE))
                {
                    if (msg.message == Win32.WM_QUIT)
                    {
                        _running = false;
                        break;
                    }
                    Win32.TranslateMessage(ref msg);
                    Win32.DispatchMessage(ref msg);
                }

                if (!_running) break;

                SnowSettings cfg;
                lock (_settingsLock) cfg = _settings;

                double now = sw.Elapsed.TotalSeconds;
                float dt = (float)(now - lastFrameTime);
                if (dt < 0.001f) dt = 0.001f;
                lastFrameTime = now;

                if (_clearRequested)
                {
                    _clearRequested = false;
                    _physics.ClearAllSnow();
                }

                // Poll open windows & taskbar at ~16 Hz (negligible CPU)
                if (now - lastWindowPoll >= 0.06)
                {
                    lastWindowPoll = now;
                    _windowTracker.PollSurfaces(_hwnd, _virtX, _virtY, cfg.TaskbarMode, cfg.LandOnWindows, _trackedSurfaces);
                    _physics.SyncSurfaces(_trackedSurfaces, 0.06f);

                    // Keep overlay reliably topmost above taskbar/windows without stealing focus
                    Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                        Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                }

                _physics.Step(dt, cfg);
                RenderFrame();

                // DirectComposition swapchains do not always block on Present(), so we explicitly pace frames
                // to prevent high-FPS spin loops and keep CPU/GPU usage minimal.
                _swapChain!.Present(0, PresentFlags.None);

                double targetFrameSec = 1.0 / (cfg.TargetFps <= 30 ? 30.0 : 60.0);
                double frameElapsedSec = sw.Elapsed.TotalSeconds - frameStart;
                double remainingMs = (targetFrameSec - frameElapsedSec) * 1000.0;
                if (remainingMs >= 1.5)
                {
                    Thread.Sleep((int)remainingMs);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Driftfall] Render loop error: {ex}");
        }
        finally
        {
            Cleanup();
            _running = false;
        }
    }

    private void CreateOverlayWindow()
    {
        _virtX = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        _virtY = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        _virtW = Math.Max(640, Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN));
        _virtH = Math.Max(480, Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN));

        _wndProcDelegate = OverlayWndProc;
        nint hInst = Win32.GetModuleHandle(null);

        var wc = new Win32.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInst,
            lpszClassName = OverlayClassName
        };
        Win32.RegisterClassEx(ref wc);

        int exStyle = Win32.WS_EX_NOREDIRECTIONBITMAP
                    | Win32.WS_EX_TOPMOST
                    | Win32.WS_EX_TRANSPARENT
                    | Win32.WS_EX_TOOLWINDOW
                    | Win32.WS_EX_NOACTIVATE;

        _hwnd = Win32.CreateWindowEx(
            exStyle,
            OverlayClassName,
            "Driftfall Overlay",
            Win32.WS_POPUP | Win32.WS_VISIBLE,
            _virtX, _virtY, _virtW, _virtH,
            0, 0, hInst, 0);

        if (_hwnd == 0)
            throw new InvalidOperationException("Failed to create Driftfall overlay window.");
    }

    private nint OverlayWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        return Win32.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void InitDirectComposition()
    {
        // 1. Create D3D11 device with BGRA support for Direct2D interop
        var featureLevels = new[]
        {
            Vortice.Direct3D.FeatureLevel.Level_11_1,
            Vortice.Direct3D.FeatureLevel.Level_11_0,
            Vortice.Direct3D.FeatureLevel.Level_10_1
        };
        _d3dDevice = D3D11.D3D11CreateDevice(
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            featureLevels);

        _dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
        using var adapter = _dxgiDevice.GetAdapter();
        using var dxgiFactory = adapter.GetParent<IDXGIFactory2>();

        // 2. Create Premultiplied-Alpha Composition SwapChain
        var swapDesc = new SwapChainDescription1
        {
            Width = (uint)_virtW,
            Height = (uint)_virtH,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied
        };

        _swapChain = dxgiFactory.CreateSwapChainForComposition(_d3dDevice, swapDesc);

        // 3. Bind SwapChain to Win32 HWND via DirectComposition (zero CPU copy!)
        _dcompDevice = DComp.DCompositionCreateDevice<IDCompositionDevice>(_dxgiDevice);
        _dcompDevice.CreateTargetForHwnd(_hwnd, true, out _dcompTarget).CheckError();
        _dcompVisual = _dcompDevice.CreateVisual();
        _dcompVisual.SetContent(_swapChain);
        _dcompTarget.SetRoot(_dcompVisual);
        _dcompDevice.Commit();

        // 4. Create Direct2D 1.1 DeviceContext targeting the SwapChain backbuffer
        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>();
        _d2dDevice = _d2dFactory.CreateDevice(_dxgiDevice);
        _d2dContext = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _d2dContext.AntialiasMode = AntialiasMode.PerPrimitive;

        using var surface = _swapChain.GetBuffer<IDXGISurface>(0);
        var bmpProps = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target | BitmapOptions.CannotDraw);
        _targetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surface, bmpProps);
        _d2dContext.Target = _targetBitmap;

        // 5. Generate high-res procedural snowflake & snowball sprites once on GPU
        _atlas = new SnowflakeAtlas(_d2dContext);

        // Snowdrift brushes (cool subtle depth shadow + bright soft white snow + crisp top rim)
        _snowShadowBrush = _d2dContext.CreateSolidColorBrush(new Color4(0.76f, 0.86f, 0.96f, 0.72f));
        _snowBodyBrush = _d2dContext.CreateSolidColorBrush(new Color4(0.95f, 0.98f, 1.0f, 0.94f));
        _snowRimBrush = _d2dContext.CreateSolidColorBrush(new Color4(1.0f, 1.0f, 1.0f, 0.98f));
    }

    private void InstallMouseHook()
    {
        _mouseHookDelegate = MouseHookCallback;
        _mouseHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseHookDelegate, 0, 0);
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _physics is not null)
        {
            int msg = (int)wParam;
            if (msg == Win32.WM_MOUSEMOVE || msg == Win32.WM_LBUTTONDOWN || msg == Win32.WM_LBUTTONUP)
            {
                var info = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                float lx = info.pt.X - _virtX;
                float ly = info.pt.Y - _virtY;

                if (msg == Win32.WM_MOUSEMOVE)
                    _physics.OnMouseMove(lx, ly);
                else if (msg == Win32.WM_LBUTTONDOWN)
                    _physics.OnMouseEvent(true, lx, ly);
                else if (msg == Win32.WM_LBUTTONUP)
                    _physics.OnMouseEvent(false, lx, ly);
            }
        }
        // Always pass through so normal desktop/app clicking is NEVER blocked!
        return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void RenderFrame()
    {
        var ctx = _d2dContext!;
        var phys = _physics!;
        var atlas = _atlas!;

        ctx.BeginDraw();
        ctx.Clear(new Color4(0, 0, 0, 0));

        // 1. Render accumulated snowdrifts on taskbars & open windows
        RenderAccumulatedSnow(ctx, phys);

        // 2. Render loose falling snow chunks (from closed/moved windows & splashes)
        var grainSrc = atlas.GetSourceRect(7);
        for (int i = 0; i < SnowPhysics.MaxLoosePool; i++)
        {
            ref readonly var g = ref phys.Loose[i];
            if (!g.Active) continue;
            float half = g.Size * 0.5f;
            ctx.DrawBitmap(
                atlas.FlakeAtlas,
                new Rect(g.X - half, g.Y - half, g.Size, g.Size),
                g.Alpha,
                Vortice.Direct2D1.BitmapInterpolationMode.Linear,
                grainSrc);
        }

        // 3. Render interactive rolling / airborne snowballs
        var sbSrc = new Rect(0, 0, SnowflakeAtlas.SpriteSize, SnowflakeAtlas.SpriteSize);
        for (int i = 0; i < SnowPhysics.MaxSnowballs; i++)
        {
            ref readonly var sb = ref phys.Snowballs[i];
            if (!sb.Active) continue;

            // Subtle contact shadow underneath
            ctx.FillEllipse(
                new Ellipse(new Vector2(sb.X + 2f, sb.Y + sb.Radius * 0.85f), sb.Radius * 0.82f, sb.Radius * 0.24f),
                _snowShadowBrush!);

            // Rotated 3D-shaded snowball sprite
            ctx.Transform = Matrix3x2.CreateRotation(sb.Angle, new Vector2(sb.X, sb.Y));
            ctx.DrawBitmap(
                atlas.SnowballBitmap,
                new Rect(sb.X - sb.Radius, sb.Y - sb.Radius, sb.Radius * 2f, sb.Radius * 2f),
                0.98f,
                Vortice.Direct2D1.BitmapInterpolationMode.Linear,
                sbSrc);
            ctx.Transform = Matrix3x2.Identity;
        }

        // 4. Render falling high-resolution snowflakes
        for (int i = 0; i < SnowPhysics.MaxFlakePool; i++)
        {
            ref readonly var f = ref phys.Flakes[i];
            if (!f.Active) continue;

            float half = f.Size * 0.5f;
            var src = atlas.GetSourceRect(f.SpriteIndex);

            // Only apply rotation transform for crystalline sprites (0..4) to save matrix ops on round bokeh (5..6)
            if (f.SpriteIndex < 5)
            {
                ctx.Transform = Matrix3x2.CreateRotation(f.Angle, new Vector2(f.X, f.Y));
                ctx.DrawBitmap(
                    atlas.FlakeAtlas,
                    new Rect(f.X - half, f.Y - half, f.Size, f.Size),
                    f.Alpha,
                    Vortice.Direct2D1.BitmapInterpolationMode.Linear,
                    src);
                ctx.Transform = Matrix3x2.Identity;
            }
            else
            {
                ctx.DrawBitmap(
                    atlas.FlakeAtlas,
                    new Rect(f.X - half, f.Y - half, f.Size, f.Size),
                    f.Alpha,
                    Vortice.Direct2D1.BitmapInterpolationMode.Linear,
                    src);
            }
        }

        ctx.EndDraw();
    }

    private void RenderAccumulatedSnow(ID2D1DeviceContext ctx, SnowPhysics phys)
    {
        foreach (var surf in phys.Surfaces.Values)
        {
            if (!surf.HasSnow) continue;

            var h = surf.Heights;
            int n = surf.CellCount;
            float baseY = surf.Y;
            float left = surf.Left;

            // Find contiguous runs of snow (> 0.2px) and draw smooth shaded snowdrift ribbons
            int c = 0;
            while (c < n)
            {
                while (c < n && h[c] <= 0.2f) c++;
                if (c >= n) break;

                int start = Math.Max(0, c - 1);
                while (c < n && h[c] > 0.2f) c++;
                int end = Math.Min(n - 1, c);

                if (end - start < 2) continue;

                using var path = _d2dFactory!.CreatePathGeometry();
                using (var sink = path.Open())
                {
                    float startX = left + start * SnowSurface.CellSize;
                    sink.BeginFigure(new Vector2(startX, baseY + 1.5f), FigureBegin.Filled);

                    // Trace smooth upper snow crest (sample every 2 cells with gentle midpoint smoothing)
                    for (int i = start; i <= end; i++)
                    {
                        float x = left + i * SnowSurface.CellSize;
                        float y = baseY - h[i];
                        sink.AddLine(new Vector2(x, y));
                    }

                    float endX = left + end * SnowSurface.CellSize;
                    sink.AddLine(new Vector2(endX, baseY + 1.5f));
                    sink.EndFigure(FigureEnd.Closed);
                    sink.Close();
                }

                // Soft ice-blue base shadow offset slightly down for 3D depth
                ctx.Transform = Matrix3x2.CreateTranslation(0f, 1.5f);
                ctx.FillGeometry(path, _snowShadowBrush!);
                ctx.Transform = Matrix3x2.Identity;

                // Main bright soft snowdrift body
                ctx.FillGeometry(path, _snowBodyBrush!);

                // Crisp white sunlit highlight along the top edge
                ctx.DrawGeometry(path, _snowRimBrush!, 1.25f);
            }
        }
    }

    private void Cleanup()
    {
        if (_mouseHook != 0)
        {
            Win32.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }

        _snowRimBrush?.Dispose();
        _snowBodyBrush?.Dispose();
        _snowShadowBrush?.Dispose();
        _atlas?.Dispose();
        _targetBitmap?.Dispose();
        _d2dContext?.Dispose();
        _d2dDevice?.Dispose();
        _d2dFactory?.Dispose();
        _dcompVisual?.Dispose();
        _dcompTarget?.Dispose();
        _dcompDevice?.Dispose();
        _swapChain?.Dispose();
        _dxgiDevice?.Dispose();
        _d3dDevice?.Dispose();

        _snowRimBrush = null;
        _snowBodyBrush = null;
        _snowShadowBrush = null;
        _atlas = null;
        _targetBitmap = null;
        _d2dContext = null;
        _d2dDevice = null;
        _d2dFactory = null;
        _dcompVisual = null;
        _dcompTarget = null;
        _dcompDevice = null;
        _swapChain = null;
        _dxgiDevice = null;
        _d3dDevice = null;

        if (_hwnd != 0)
        {
            Win32.DestroyWindow(_hwnd);
            _hwnd = 0;
        }
        Win32.UnregisterClass(OverlayClassName, Win32.GetModuleHandle(null));
    }

    public void Dispose()
    {
        Stop();
    }
}
