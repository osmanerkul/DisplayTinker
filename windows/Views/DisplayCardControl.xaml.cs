using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DisplayTinker.Models;

namespace DisplayTinker.Views;

public partial class DisplayCardControl : System.Windows.Controls.UserControl
{
    private bool _suppressSelectionEvents;
    private bool _suppressSliderEvents;
    private bool _userDraggingSlider;
    private MonitorInfo? _currentMonitor;

    public event EventHandler<(MonitorInfo Monitor, ResolutionKey Resolution)>? ResolutionSelected;
    public event EventHandler<(MonitorInfo Monitor, DisplayModeEntry Mode)>? RefreshRateSelected;
    public event EventHandler<(MonitorInfo Monitor, double Fraction)>? BrightnessChanged;
    public event EventHandler<MonitorInfo>? RefreshBrightnessRequested;

    public DisplayCardControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => DetachMonitorHandler();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachMonitorHandler();
        _currentMonitor = DataContext as MonitorInfo;
        if (_currentMonitor is not null)
        {
            _currentMonitor.PropertyChanged += Monitor_PropertyChanged;
            SyncControlsFromMonitor();
        }
    }

    private void DetachMonitorHandler()
    {
        if (_currentMonitor is not null)
        {
            _currentMonitor.PropertyChanged -= Monitor_PropertyChanged;
            _currentMonitor = null;
        }
    }

    private void Monitor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MonitorInfo.CurrentResolution)
            or nameof(MonitorInfo.AvailableResolutions)
            or nameof(MonitorInfo.CurrentRefreshRate)
            or nameof(MonitorInfo.AvailableRefreshRates)
            or nameof(MonitorInfo.BrightnessFraction))
        {
            Dispatcher.BeginInvoke(SyncControlsFromMonitor);
        }
    }

    private void SyncControlsFromMonitor()
    {
        if (_currentMonitor is null)
        {
            return;
        }

        _suppressSelectionEvents = true;
        try
        {
            ResolutionComboBox.SelectedItem = _currentMonitor.CurrentResolution;
            RefreshRateComboBox.SelectedItem = _currentMonitor.CurrentRefreshRateMode;
        }
        finally
        {
            _suppressSelectionEvents = false;
        }

        if (!_userDraggingSlider && _currentMonitor.BrightnessFraction is double fraction)
        {
            _suppressSliderEvents = true;
            try
            {
                BrightnessSlider.Value = Math.Clamp(fraction, 0.0, 1.0);
            }
            finally
            {
                _suppressSliderEvents = false;
            }
        }
    }

    private void ResolutionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents || _currentMonitor is null)
        {
            return;
        }

        if (ResolutionComboBox.SelectedItem is ResolutionKey resolution
            && resolution != _currentMonitor.CurrentResolution)
        {
            ResolutionSelected?.Invoke(this, (_currentMonitor, resolution));
        }
    }

    private void RefreshRateComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents || _currentMonitor is null)
        {
            return;
        }

        if (RefreshRateComboBox.SelectedItem is DisplayModeEntry mode
            && mode.RefreshRate != _currentMonitor.CurrentRefreshRate)
        {
            RefreshRateSelected?.Invoke(this, (_currentMonitor, mode));
        }
    }

    private void BrightnessSlider_UserInteractStart(object sender, InputEventArgs e)
    {
        _userDraggingSlider = true;
    }

    private void BrightnessSlider_UserInteractEnd(object sender, MouseButtonEventArgs e)
    {
        _userDraggingSlider = false;
    }

    private void BrightnessSlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _userDraggingSlider = false;
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents || _currentMonitor is null)
        {
            return;
        }

        if (!_userDraggingSlider && !BrightnessSlider.IsMouseCaptureWithin && !BrightnessSlider.IsKeyboardFocusWithin)
        {
            return;
        }

        BrightnessChanged?.Invoke(this, (_currentMonitor, e.NewValue));
    }

    private void RefreshBrightnessButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentMonitor is not null)
        {
            RefreshBrightnessRequested?.Invoke(this, _currentMonitor);
        }
    }
}
