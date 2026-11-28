using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Driftfall.Engine;
using Driftfall.Models;
using Driftfall.Native;
using Driftfall.Services;

namespace Driftfall;

public partial class MainWindow : Window
{
    private readonly SnowSettings _settings;
    private readonly SnowOverlayEngine _engine;
    private readonly TelemetryService _telemetry;
    private readonly Action _onStateChanged;
    private readonly DispatcherTimer _telemetryTimer;

    private bool _isLoadingUi = true;

    public MainWindow(
        SnowSettings settings,
        SnowOverlayEngine engine,
        TelemetryService telemetry,
        Action onStateChanged)
    {
        InitializeComponent();

        _settings = settings;
        _engine = engine;
        _telemetry = telemetry;
        _onStateChanged = onStateChanged;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32.EnableDarkTitleBar(hwnd);
        };

        LoadSettingsIntoUi();
        _isLoadingUi = false;

        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _telemetryTimer.Tick += (_, _) => UpdateTelemetry();

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RefreshRunningState();
                UpdateTelemetry();
                _telemetryTimer.Start();
            }
            else
            {
                _telemetryTimer.Stop();
            }
        };
    }

    private void LoadSettingsIntoUi()
    {
        FallSpeedSlider.Value = _settings.FallSpeed;
        IntensitySlider.Value = _settings.Intensity;
        WindSlider.Value = _settings.WindStrength;
        MaxFlakesSlider.Value = _settings.MaxFlakes;
        NoSnowLimitToggle.IsChecked = _settings.NoSnowLimit;
        MaxPileSlider.Value = _settings.MaxPileHeight;
        TaskbarModeCombo.SelectedIndex = (int)_settings.TaskbarMode;
        LandOnWindowsToggle.IsChecked = _settings.LandOnWindows;
        HideFullscreenToggle.IsChecked = _settings.HideInFullscreenApps;
        SnowballToggle.IsChecked = _settings.InteractiveSnowballs;
        AutoDespawnToggle.IsChecked = _settings.AutoDespawn;
        MeltRateSlider.Value = _settings.DespawnRate;
        FpsCombo.SelectedIndex = _settings.TargetFps <= 30 ? 1 : 0;
        AutostartToggle.IsChecked = _settings.AutostartWithWindows;

        UpdateLabels();
        RefreshRunningState();
    }

    private void UpdateLabels()
    {
        FallSpeedLabel.Text = $"{FallSpeedSlider.Value:0.00}×";
        IntensityLabel.Text = $"{IntensitySlider.Value:0.00}×";
        WindLabel.Text = $"{WindSlider.Value:+0.00;-0.00;0.00}";
        MaxFlakesLabel.Text = $"{(int)MaxFlakesSlider.Value}";
        bool noLimit = NoSnowLimitToggle.IsChecked == true;
        MaxPileLabel.Text = noLimit ? "No Limit" : $"{(int)MaxPileSlider.Value} px";
        MaxPilePanel.IsEnabled = !noLimit;
        MaxPilePanel.Opacity = noLimit ? 0.45 : 1.0;
        MeltRateLabel.Text = $"{MeltRateSlider.Value:0.00} px/s";
        MeltSpeedPanel.IsEnabled = AutoDespawnToggle.IsChecked == true;
        MeltSpeedPanel.Opacity = AutoDespawnToggle.IsChecked == true ? 1.0 : 0.45;
    }

    public void RefreshRunningState()
    {
        bool running = _engine.IsRunning;
        ToggleRunButton.Content = running ? "Stop Snow" : "Start Snow";
        ToggleRunButton.Background = running
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE0, 0x6C, 0x75))
            : (System.Windows.Media.Brush)FindResource("AccentBrush");
        StatusSubtitle.Text = running
            ? "Active — DirectComposition GPU overlay running"
            : "Stopped — click Start Snow to enable overlay";
    }

    private void UpdateTelemetry()
    {
        var snap = _telemetry.Sample();
        CpuValueText.Text = $"{snap.CpuPercent:0.0}%";
        RamValueText.Text = $"{snap.RamMegabytes:0.1} MB";
        GpuValueText.Text = $"{snap.GpuPercent:0.0}%";
    }

    private void PushSettings()
    {
        if (_isLoadingUi) return;

        _settings.FallSpeed = FallSpeedSlider.Value;
        _settings.Intensity = IntensitySlider.Value;
        _settings.WindStrength = WindSlider.Value;
        _settings.MaxFlakes = (int)MaxFlakesSlider.Value;
        _settings.NoSnowLimit = NoSnowLimitToggle.IsChecked == true;
        _settings.MaxPileHeight = MaxPileSlider.Value;
        _settings.TaskbarMode = (TaskbarBehavior)Math.Clamp(TaskbarModeCombo.SelectedIndex, 0, 2);
        _settings.LandOnWindows = LandOnWindowsToggle.IsChecked == true;
        _settings.HideInFullscreenApps = HideFullscreenToggle.IsChecked == true;
        _settings.InteractiveSnowballs = SnowballToggle.IsChecked == true;
        _settings.AutoDespawn = AutoDespawnToggle.IsChecked == true;
        _settings.DespawnRate = MeltRateSlider.Value;
        _settings.TargetFps = FpsCombo.SelectedIndex == 1 ? 30 : 60;

        UpdateLabels();
        _engine.UpdateSettings(_settings);
        _settings.Save();
    }

    private void ToggleRunButton_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsRunning) _engine.Stop();
        else _engine.Start();

        RefreshRunningState();
        _onStateChanged();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.ClearSnow();
    }

    private void SettingsSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        PushSettings();
    }

    private void SettingsToggle_Changed(object sender, RoutedEventArgs e)
    {
        PushSettings();
    }

    private void TaskbarModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PushSettings();
    }

    private void FpsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PushSettings();
    }

    private void AutostartToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        bool want = AutostartToggle.IsChecked == true;
        if (AutostartService.SetEnabled(want))
        {
            _settings.AutostartWithWindows = want;
            _settings.Save();
        }
        else
        {
            _isLoadingUi = true;
            AutostartToggle.IsChecked = !want;
            _isLoadingUi = false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Hide to system tray instead of exiting so snow continues running
        e.Cancel = true;
        Hide();
    }
}
