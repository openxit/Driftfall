using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Threading;
using Driftfall.Engine;
using Driftfall.Models;
using Driftfall.Native;
using Driftfall.Services;
using Forms = System.Windows.Forms;

namespace Driftfall;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private SnowSettings _settings = null!;
    private SnowOverlayEngine _engine = null!;
    private TelemetryService _telemetry = null!;
    private MainWindow? _mainWindow;
    private ChristmasFleetWindow? _fleetWindow;
    private DispatcherTimer? _hotkeyTimer;
    private bool _rCtrlWasDown;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _trayToggleItem;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "Driftfall_SingleInstance_Mutex", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        _settings = SnowSettings.Load();
        _settings.AutostartWithWindows = AutostartService.IsEnabled();

        _engine = new SnowOverlayEngine(_settings);
        _telemetry = new TelemetryService();

        SetupTrayIcon();

        _mainWindow = new MainWindow(_settings, _engine, _telemetry, UpdateTrayStatus);
        _fleetWindow = new ChristmasFleetWindow(_engine);

        // Lightweight Right-Ctrl hotkey watcher (toggles Christmas Snow-Vac Fleet panel anytime!)
        _hotkeyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
        _hotkeyTimer.Tick += (_, _) =>
        {
            bool down = (Win32.GetAsyncKeyState(Win32.VK_RCONTROL) & 0x8000) != 0;
            if (down && !_rCtrlWasDown)
            {
                _fleetWindow?.TogglePopup();
            }
            _rCtrlWasDown = down;
        };
        _hotkeyTimer.Start();

        bool autostarted = e.Args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        if (autostarted)
        {
            _engine.Start();
            UpdateTrayStatus();
        }
        else
        {
            _mainWindow.Show();
        }
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "Driftfall",
            Icon = CreateSnowflakeIcon(),
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        var openItem = new Forms.ToolStripMenuItem("Open Settings", null, (_, _) => ShowSettingsWindow());
        _trayToggleItem = new Forms.ToolStripMenuItem("Start Snow", null, (_, _) =>
        {
            if (_engine.IsRunning) _engine.Stop();
            else _engine.Start();
            UpdateTrayStatus();
            _mainWindow?.RefreshRunningState();
        });
        var clearItem = new Forms.ToolStripMenuItem("Clear Accumulated Snow", null, (_, _) => _engine.ClearSnow());
        var exitItem = new Forms.ToolStripMenuItem("Exit Driftfall", null, (_, _) => ExitApp());

        menu.Items.Add(openItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_trayToggleItem);
        menu.Items.Add(clearItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ShowSettingsWindow();
    }

    private void UpdateTrayStatus()
    {
        if (_trayToggleItem is not null)
            _trayToggleItem.Text = _engine.IsRunning ? "Stop Snow" : "Start Snow";
        if (_trayIcon is not null)
            _trayIcon.Text = _engine.IsRunning ? "Driftfall — Running" : "Driftfall — Paused";
    }

    private void ShowSettingsWindow()
    {
        if (_mainWindow is null) return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private void ExitApp()
    {
        _hotkeyTimer?.Stop();
        _settings.Save();
        _engine.Dispose();
        _telemetry.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    private static Icon CreateSnowflakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var pen = new Pen(Color.FromArgb(240, 140, 205, 255), 2.0f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        float cx = 16f, cy = 16f, r = 12f;
        for (int i = 0; i < 6; i++)
        {
            double a = i * Math.PI / 3.0;
            float ex = cx + (float)Math.Cos(a) * r;
            float ey = cy + (float)Math.Sin(a) * r;
            g.DrawLine(pen, cx, cy, ex, ey);

            float mx = cx + (float)Math.Cos(a) * r * 0.58f;
            float my = cy + (float)Math.Sin(a) * r * 0.58f;
            float br = 4.2f;
            g.DrawLine(pen, mx, my, mx + (float)Math.Cos(a + 0.85) * br, my + (float)Math.Sin(a + 0.85) * br);
            g.DrawLine(pen, mx, my, mx + (float)Math.Cos(a - 0.85) * br, my + (float)Math.Sin(a - 0.85) * br);
        }

        return Icon.FromHandle(bmp.GetHicon());
    }
}
