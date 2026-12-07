using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using DisplayTinker.Models;
using DisplayTinker.Native;

namespace DisplayTinker.Services;

public sealed class DisplayManager : INotifyPropertyChanged
{
    private readonly Dispatcher? _dispatcher;
    private readonly Dictionary<string, CancellationTokenSource> _brightnessCts = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _hotPlugCts;

    private string? _lastError;
    private bool _launchAtLogin;

    public ObservableCollection<MonitorInfo> Monitors { get; } = [];

    public string? LastError
    {
        get => _lastError;
        set
        {
            if (SetField(ref _lastError, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(LastError);

    public bool LaunchAtLogin
    {
        get => _launchAtLogin;
        private set => SetField(ref _launchAtLogin, value);
    }

    public string DisplayCountText => Monitors.Count == 1 ? "1 display" : $"{Monitors.Count} displays";
    public bool HasMonitors => Monitors.Count > 0;
    public bool HasNoMonitors => Monitors.Count == 0;
    public bool UseScrollViewer => Monitors.Count > 3;

    public event EventHandler? LaunchAtLoginChanged;

    public DisplayManager(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher;
        _launchAtLogin = StartupService.IsEnabled();
    }

    public void RefreshAll()
    {
        LastError = null;
        LaunchAtLogin = StartupService.IsEnabled();

        var existingByDevice = Monitors.ToDictionary(m => m.DeviceName, StringComparer.OrdinalIgnoreCase);
        var discovered = DiscoverMonitors(existingByDevice);

        Monitors.Clear();
        foreach (MonitorInfo monitor in discovered)
        {
            Monitors.Add(monitor);
        }

        OnPropertyChanged(nameof(DisplayCountText));
        OnPropertyChanged(nameof(HasMonitors));
        OnPropertyChanged(nameof(HasNoMonitors));
        OnPropertyChanged(nameof(UseScrollViewer));

        foreach (MonitorInfo monitor in Monitors.ToList())
        {
            _ = ReadBrightnessFromMonitorAsync(monitor);
        }
    }

    public async Task ReadBrightnessFromMonitorAsync(MonitorInfo monitor)
    {
        monitor.IsReadingBrightness = true;

        BrightnessReading? reading = await BrightnessService.Shared
            .ReadBrightnessAsync(
                monitor.DeviceName,
                monitor.HMonitor,
                monitor.PnpInstanceId,
                monitor.IsBuiltin,
                monitor.IsHdrEnabled,
                monitor.AdapterId,
                monitor.TargetId)
            .ConfigureAwait(false);

        void Apply()
        {
            monitor.IsReadingBrightness = false;
            if (reading is not null)
            {
                monitor.BrightnessFraction = reading.Fraction;
                monitor.BrightnessMinRaw = reading.MinRaw;
                monitor.BrightnessCurrentRaw = reading.CurrentRaw;
                monitor.BrightnessMaxRaw = reading.MaxRaw;
                monitor.BrightnessSource = reading.Source;
                monitor.WmiInstanceName = reading.WmiInstanceName;
            }
            else
            {
                monitor.BrightnessFraction = null;
                monitor.BrightnessMinRaw = 0;
                monitor.BrightnessCurrentRaw = 0;
                monitor.BrightnessMaxRaw = 100;
                monitor.BrightnessSource = BrightnessSourceKind.Unsupported;
                monitor.WmiInstanceName = null;
            }
        }

        if (_dispatcher is not null && !_dispatcher.CheckAccess())
        {
            _dispatcher.Invoke(Apply);
        }
        else
        {
            Apply();
        }
    }

    public void SetResolution(MonitorInfo monitor, ResolutionKey resolution)
    {
        List<DisplayModeEntry> candidates = monitor.Modes
            .Where(m => m.ResolutionKey == resolution)
            .GroupBy(m => m.RefreshRate)
            .Select(g => g.OrderBy(m => m.FixedOutput).First())
            .OrderByDescending(m => m.RefreshRate)
            .ToList();

        if (candidates.Count == 0)
        {
            return;
        }

        DisplayModeEntry targetMode = monitor.CurrentRefreshRate is int currentHz
            ? candidates.FirstOrDefault(m => m.RefreshRate == currentHz) ?? candidates[0]
            : candidates[0];

        ApplyDisplayMode(monitor, targetMode);
    }

    public void SetRefreshRate(MonitorInfo monitor, DisplayModeEntry mode)
    {
        ApplyDisplayMode(monitor, mode);
    }

    public void SetBrightness(MonitorInfo monitor, double fraction)
    {
        double clamped = Math.Clamp(fraction, 0.0, 1.0);
        BrightnessSourceKind source = monitor.BrightnessSource;
        uint minRaw = monitor.BrightnessMinRaw;
        uint maxRaw = monitor.BrightnessMaxRaw > minRaw ? monitor.BrightnessMaxRaw : minRaw + 100;

        monitor.BrightnessFraction = clamped;
        if (source == BrightnessSourceKind.Ddc)
        {
            monitor.BrightnessCurrentRaw = minRaw + (uint)Math.Round(clamped * (maxRaw - minRaw));
        }
        else if (source == BrightnessSourceKind.Wmi)
        {
            monitor.BrightnessCurrentRaw = (uint)Math.Clamp((int)Math.Round(clamped * 100.0), 0, 100);
        }
        else if (source == BrightnessSourceKind.HdrSdr)
        {
            monitor.BrightnessCurrentRaw = (uint)Math.Clamp(1000 + (Math.Round(clamped * 100.0) * 50), 1000, 6000);
        }

        if (_brightnessCts.TryGetValue(monitor.DeviceName, out CancellationTokenSource? prevCts))
        {
            prevCts.Cancel();
            prevCts.Dispose();
        }

        var cts = new CancellationTokenSource();
        _brightnessCts[monitor.DeviceName] = cts;

        _ = DebouncedWriteBrightnessAsync(monitor, clamped, source, minRaw, maxRaw, cts.Token);
    }

    private async Task DebouncedWriteBrightnessAsync(
        MonitorInfo monitor,
        double clamped,
        BrightnessSourceKind source,
        uint minRaw,
        uint maxRaw,
        CancellationToken token)
    {
        try
        {
            await Task.Delay(45, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        uint? writtenRaw = await BrightnessService.Shared
            .WriteBrightnessAsync(
                monitor.DeviceName,
                monitor.HMonitor,
                clamped,
                source,
                minRaw,
                maxRaw,
                monitor.WmiInstanceName,
                monitor.AdapterId,
                monitor.TargetId)
            .ConfigureAwait(false);

        if (writtenRaw is uint raw && !token.IsCancellationRequested)
        {
            void UpdateRaw() => monitor.BrightnessCurrentRaw = raw;
            if (_dispatcher is not null && !_dispatcher.CheckAccess())
            {
                _ = _dispatcher.BeginInvoke(UpdateRaw);
            }
            else
            {
                UpdateRaw();
            }
        }
    }

    public void SetLaunchAtLogin(bool enabled)
    {
        try
        {
            StartupService.SetEnabled(enabled);
            LaunchAtLogin = StartupService.IsEnabled();
            LastError = null;
            LaunchAtLoginChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            LaunchAtLogin = StartupService.IsEnabled();
            LastError = $"Launch at Login failed: {ex.Message}";
            LaunchAtLoginChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ScheduleHotPlugRefresh()
    {
        _hotPlugCts?.Cancel();
        _hotPlugCts?.Dispose();
        var cts = new CancellationTokenSource();
        _hotPlugCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(600, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (cts.Token.IsCancellationRequested)
            {
                return;
            }

            if (_dispatcher is not null)
            {
                await _dispatcher.InvokeAsync(RefreshAll);
            }
            else
            {
                RefreshAll();
            }
        });
    }

    public async Task<string> RunCliProbeAsync(bool includeSafeWriteRoundTrip = false)
    {
        var sb = new StringBuilder();
        var discovered = DiscoverMonitors(new Dictionary<string, MonitorInfo>());

        sb.AppendLine($"DisplayTinker Windows Probe ({discovered.Count} active monitors)");
        sb.AppendLine($"LaunchAtLogin={StartupService.IsEnabled()}");
        sb.AppendLine();

        foreach (MonitorInfo mon in discovered)
        {
            BrightnessReading? reading = await BrightnessService.Shared
                .ReadBrightnessAsync(
                    mon.DeviceName,
                    mon.HMonitor,
                    mon.PnpInstanceId,
                    mon.IsBuiltin,
                    mon.IsHdrEnabled,
                    mon.AdapterId,
                    mon.TargetId)
                .ConfigureAwait(false);

            sb.AppendLine($"Monitor: {mon.Name}");
            sb.AppendLine($"  DeviceName   : {mon.DeviceName}");
            sb.AppendLine($"  Main         : {mon.IsMain}");
            sb.AppendLine($"  Built-in     : {mon.IsBuiltin}");
            sb.AppendLine($"  HDR Enabled  : {mon.IsHdrEnabled}");
            sb.AppendLine($"  PnP ID       : {mon.PnpInstanceId ?? "(none)"}");
            sb.AppendLine($"  Current Mode : {mon.SummaryText}");
            sb.AppendLine($"  Resolutions  : {mon.AvailableResolutions.Count} unique");
            foreach (ResolutionKey res in mon.AvailableResolutions.Take(6))
            {
                var rates = mon.Modes
                    .Where(m => m.ResolutionKey == res)
                    .Select(m => m.RefreshRate)
                    .Distinct()
                    .OrderByDescending(r => r);
                sb.AppendLine($"    - {res.Label}: {string.Join(", ", rates.Select(r => $"{r} Hz"))}");
            }

            if (reading is not null)
            {
                int pct = (int)Math.Round(reading.Fraction * 100.0);
                sb.AppendLine($"  Brightness   : {pct}% (raw {reading.CurrentRaw}/{reading.MaxRaw}, min={reading.MinRaw}) via {reading.Source.ToDisplayLabel()}");

                if (includeSafeWriteRoundTrip)
                {
                    uint step = reading.Source == BrightnessSourceKind.HdrSdr ? 50u : 1u;
                    uint testRaw = reading.CurrentRaw >= reading.MinRaw + step
                        ? reading.CurrentRaw - step
                        : reading.CurrentRaw + step;
                    double denom = reading.MaxRaw > reading.MinRaw ? (reading.MaxRaw - reading.MinRaw) : 100.0;
                    double testFraction = (testRaw - reading.MinRaw) / denom;
                    uint? wroteTest = await BrightnessService.Shared
                        .WriteBrightnessAsync(mon.DeviceName, mon.HMonitor, testFraction, reading.Source, reading.MinRaw, reading.MaxRaw, reading.WmiInstanceName, mon.AdapterId, mon.TargetId)
                        .ConfigureAwait(false);
                    await Task.Delay(350).ConfigureAwait(false);
                    BrightnessReading? afterTest = await BrightnessService.Shared
                        .ReadBrightnessAsync(mon.DeviceName, mon.HMonitor, mon.PnpInstanceId, mon.IsBuiltin, mon.IsHdrEnabled, mon.AdapterId, mon.TargetId)
                        .ConfigureAwait(false);
                    uint? restored = await BrightnessService.Shared
                        .WriteBrightnessAsync(mon.DeviceName, mon.HMonitor, reading.Fraction, reading.Source, reading.MinRaw, reading.MaxRaw, reading.WmiInstanceName, mon.AdapterId, mon.TargetId)
                        .ConfigureAwait(false);
                    await Task.Delay(350).ConfigureAwait(false);
                    BrightnessReading? afterRestore = await BrightnessService.Shared
                        .ReadBrightnessAsync(mon.DeviceName, mon.HMonitor, mon.PnpInstanceId, mon.IsBuiltin, mon.IsHdrEnabled, mon.AdapterId, mon.TargetId)
                        .ConfigureAwait(false);

                    sb.AppendLine($"  WriteTest    : wrote={wroteTest}, readBack={afterTest?.CurrentRaw}, restored={restored}, finalRead={afterRestore?.CurrentRaw}");
                }
            }
            else
            {
                sb.AppendLine("  Brightness   : DDC/CI unavailable");
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private void ApplyDisplayMode(MonitorInfo monitor, DisplayModeEntry mode)
    {
        var devMode = new Win32DisplayApi.DEVMODE
        {
            dmSize = (ushort)Marshal.SizeOf<Win32DisplayApi.DEVMODE>()
        };

        if (!Win32DisplayApi.EnumDisplaySettingsEx(monitor.DeviceName, Win32DisplayApi.ENUM_CURRENT_SETTINGS, ref devMode, 0))
        {
            LastError = $"Unable to read current display settings for {monitor.Name}.";
            return;
        }

        devMode.dmPelsWidth = (uint)mode.Width;
        devMode.dmPelsHeight = (uint)mode.Height;
        devMode.dmBitsPerPel = (uint)mode.BitsPerPel;
        devMode.dmDisplayFrequency = (uint)mode.RefreshRate;
        devMode.dmDisplayFixedOutput = mode.FixedOutput;
        devMode.dmFields = Win32DisplayApi.DM_PELSWIDTH
            | Win32DisplayApi.DM_PELSHEIGHT
            | Win32DisplayApi.DM_BITSPERPEL
            | Win32DisplayApi.DM_DISPLAYFREQUENCY
            | Win32DisplayApi.DM_DISPLAYFIXEDOUTPUT;

        int result = Win32DisplayApi.ChangeDisplaySettingsEx(
            monitor.DeviceName,
            ref devMode,
            IntPtr.Zero,
            Win32DisplayApi.CDS_UPDATEREGISTRY,
            IntPtr.Zero);

        if (result == Win32DisplayApi.DISP_CHANGE_SUCCESSFUL)
        {
            LastError = null;
            monitor.CurrentResolution = mode.ResolutionKey;
            monitor.CurrentRefreshRate = mode.RefreshRate;
        }
        else
        {
            LastError = Win32DisplayApi.DescribeChangeDisplayError(result);
            // Re-sync UI with actual current mode
            var actual = ReadCurrentMode(monitor.DeviceName);
            if (actual is not null)
            {
                monitor.CurrentResolution = actual.ResolutionKey;
                monitor.CurrentRefreshRate = actual.RefreshRate;
            }
        }
    }

    private static List<MonitorInfo> DiscoverMonitors(Dictionary<string, MonitorInfo> existingByDevice)
    {
        var configMetadata = Win32DisplayApi.QueryActiveDisplayConfigMetadata();
        var wmiFriendlyNames = BrightnessService.Shared.GetWmiFriendlyNames();
        var list = new List<MonitorInfo>();

        Win32DisplayApi.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref Win32DisplayApi.RECT rect, IntPtr data) =>
        {
            var mi = new Win32DisplayApi.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<Win32DisplayApi.MONITORINFOEX>()
            };

            if (!Win32DisplayApi.GetMonitorInfo(hMonitor, ref mi) || string.IsNullOrWhiteSpace(mi.szDevice))
            {
                return true;
            }

            string deviceName = mi.szDevice;
            bool isMain = (mi.dwFlags & Win32DisplayApi.MONITORINFOF_PRIMARY) != 0;

            var monDevInterface = new Win32DisplayApi.DISPLAY_DEVICE
            {
                cb = Marshal.SizeOf<Win32DisplayApi.DISPLAY_DEVICE>()
            };
            Win32DisplayApi.EnumDisplayDevices(deviceName, 0, ref monDevInterface, Win32DisplayApi.EDD_GET_DEVICE_INTERFACE_NAME);

            var monDevLegacy = new Win32DisplayApi.DISPLAY_DEVICE
            {
                cb = Marshal.SizeOf<Win32DisplayApi.DISPLAY_DEVICE>()
            };
            Win32DisplayApi.EnumDisplayDevices(deviceName, 0, ref monDevLegacy, 0);

            string? pnpId = Win32DisplayApi.NormalizePnpInstanceId(monDevInterface.DeviceID);
            configMetadata.TryGetValue(deviceName, out Win32DisplayApi.DisplayConfigMonitorMetadata? meta);
            if (string.IsNullOrWhiteSpace(pnpId) && meta?.MonitorDevicePath is not null)
            {
                pnpId = Win32DisplayApi.NormalizePnpInstanceId(meta.MonitorDevicePath);
            }

            bool isBuiltin = meta?.IsBuiltin ?? false;
            string name = ResolveFriendlyName(meta?.FriendlyName, pnpId, wmiFriendlyNames, monDevLegacy.DeviceString, isBuiltin, list.Count + 1);

            DisplayModeEntry? currentMode = ReadCurrentMode(deviceName);
            List<DisplayModeEntry> modes = EnumerateModes(deviceName, currentMode?.Orientation);

            existingByDevice.TryGetValue(deviceName, out MonitorInfo? existing);

            var info = new MonitorInfo
            {
                DeviceName = deviceName,
                HMonitor = hMonitor,
                PnpInstanceId = pnpId,
                WmiInstanceName = existing?.WmiInstanceName,
                IsHdrEnabled = meta?.IsHdrEnabled ?? false,
                AdapterId = meta?.AdapterId ?? default,
                TargetId = meta?.TargetId ?? 0,
                Name = name,
                IsMain = isMain,
                IsBuiltin = isBuiltin,
                Modes = modes,
                CurrentResolution = currentMode?.ResolutionKey,
                CurrentRefreshRate = currentMode?.RefreshRate,
                BrightnessFraction = existing?.BrightnessFraction,
                BrightnessMinRaw = existing?.BrightnessMinRaw ?? 0,
                BrightnessCurrentRaw = existing?.BrightnessCurrentRaw ?? 0,
                BrightnessMaxRaw = existing?.BrightnessMaxRaw ?? 100,
                BrightnessSource = existing?.BrightnessSource ?? BrightnessSourceKind.Unsupported,
                IsReadingBrightness = true
            };

            list.Add(info);
            return true;
        }, IntPtr.Zero);

        return list
            .OrderByDescending(m => m.IsMain)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ResolveFriendlyName(
        string? displayConfigName,
        string? pnpId,
        Dictionary<string, string> wmiNames,
        string? legacyDeviceString,
        bool isBuiltin,
        int fallbackIndex)
    {
        if (!string.IsNullOrWhiteSpace(displayConfigName))
        {
            return displayConfigName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(pnpId) && wmiNames.TryGetValue(pnpId, out string? wmiName) && !string.IsNullOrWhiteSpace(wmiName))
        {
            return wmiName;
        }

        if (!string.IsNullOrWhiteSpace(legacyDeviceString)
            && !legacyDeviceString.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase)
            && !legacyDeviceString.Equals("Generic Non-PnP Monitor", StringComparison.OrdinalIgnoreCase))
        {
            return legacyDeviceString.Trim();
        }

        return isBuiltin ? "Built-in Display" : $"External Display {fallbackIndex}";
    }

    private static DisplayModeEntry? ReadCurrentMode(string deviceName)
    {
        var dm = new Win32DisplayApi.DEVMODE
        {
            dmSize = (ushort)Marshal.SizeOf<Win32DisplayApi.DEVMODE>()
        };

        if (!Win32DisplayApi.EnumDisplaySettingsEx(deviceName, Win32DisplayApi.ENUM_CURRENT_SETTINGS, ref dm, 0))
        {
            return null;
        }

        return new DisplayModeEntry(
            (int)dm.dmPelsWidth,
            (int)dm.dmPelsHeight,
            (int)dm.dmBitsPerPel,
            dm.dmDisplayFrequency > 0 ? (int)dm.dmDisplayFrequency : 60,
            dm.dmDisplayFixedOutput,
            dm.dmDisplayOrientation);
    }

    private static List<DisplayModeEntry> EnumerateModes(string deviceName, uint? targetOrientation)
    {
        var rawModes = new List<DisplayModeEntry>();
        var dm = new Win32DisplayApi.DEVMODE
        {
            dmSize = (ushort)Marshal.SizeOf<Win32DisplayApi.DEVMODE>()
        };

        int modeIndex = 0;
        while (Win32DisplayApi.EnumDisplaySettingsEx(deviceName, modeIndex, ref dm, 0))
        {
            modeIndex++;

            if (dm.dmBitsPerPel != 32 || dm.dmPelsWidth < 640 || dm.dmPelsHeight < 480 || dm.dmDisplayFrequency == 0)
            {
                continue;
            }

            if (targetOrientation is uint ori && dm.dmDisplayOrientation != ori)
            {
                continue;
            }

            rawModes.Add(new DisplayModeEntry(
                (int)dm.dmPelsWidth,
                (int)dm.dmPelsHeight,
                (int)dm.dmBitsPerPel,
                (int)dm.dmDisplayFrequency,
                dm.dmDisplayFixedOutput,
                dm.dmDisplayOrientation));
        }

        return rawModes
            .GroupBy(m => (m.Width, m.Height, m.RefreshRate))
            .Select(g => g.OrderBy(m => m.FixedOutput == Win32DisplayApi.DMDFO_DEFAULT ? 0 : 1).ThenBy(m => m.FixedOutput).First())
            .ToList();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
