using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using Driftfall.Engine;
using Driftfall.Native;

namespace Driftfall;

public partial class ChristmasFleetWindow : Window
{
    private readonly SnowOverlayEngine _engine;

    public ChristmasFleetWindow(SnowOverlayEngine engine)
    {
        InitializeComponent();
        _engine = engine;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32.EnableDarkTitleBar(hwnd);
        };

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) RefreshCounts();
        };
    }

    public void TogglePopup()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            RefreshCounts();
            Show();
            Activate();
        }
    }

    private void RefreshCounts()
    {
        ActiveCountText.Text = $"{_engine.ActiveRobotCount} / {SnowPhysics.MaxRobots}";
    }

    private void DeployBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_engine.IsRunning)
            _engine.Start();
        _engine.SpawnRobot();
        RefreshCounts();
    }

    private void RemoveOneBtn_Click(object sender, RoutedEventArgs e)
    {
        _engine.RemoveOneRobot();
        RefreshCounts();
    }

    private void RecallAllBtn_Click(object sender, RoutedEventArgs e)
    {
        _engine.RecallAllRobots();
        RefreshCounts();
    }

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedLabel is null) return;
        SpeedLabel.Text = $"{SpeedSlider.Value:0.0}×";
        _engine.SetRobotSpeed((float)SpeedSlider.Value);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }
}
