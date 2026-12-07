using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DisplayTinker.Models;

public sealed record ResolutionKey(int Width, int Height)
{
    public string Id => $"{Width}x{Height}";
    public string Label => $"{Width} × {Height}";
    public override string ToString() => Label;
}

public sealed record DisplayModeEntry(
    int Width,
    int Height,
    int BitsPerPel,
    int RefreshRate,
    uint FixedOutput,
    uint Orientation)
{
    public ResolutionKey ResolutionKey => new(Width, Height);
    public string RefreshRateLabel => $"{RefreshRate} Hz";
    public override string ToString() => RefreshRateLabel;
}

public enum BrightnessSourceKind
{
    Ddc,
    Wmi,
    HdrSdr,
    Unsupported
}

public static class BrightnessSourceKindExtensions
{
    public static string ToDisplayLabel(this BrightnessSourceKind source) => source switch
    {
        BrightnessSourceKind.Ddc => "DDC/CI (Monitor)",
        BrightnessSourceKind.Wmi => "Built-in (WMI)",
        BrightnessSourceKind.HdrSdr => "HDR (SDR Level)",
        _ => "Unavailable"
    };
}

public sealed record BrightnessReading(
    double Fraction,
    uint MinRaw,
    uint CurrentRaw,
    uint MaxRaw,
    BrightnessSourceKind Source,
    string? WmiInstanceName);

public sealed class MonitorInfo : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private bool _isMain;
    private bool _isBuiltin;
    private List<DisplayModeEntry> _modes = [];
    private List<ResolutionKey> _availableResolutions = [];
    private List<DisplayModeEntry> _availableRefreshRates = [];
    private ResolutionKey? _currentResolution;
    private int? _currentRefreshRate;
    private double? _brightnessFraction;
    private uint _brightnessMinRaw;
    private uint _brightnessCurrentRaw;
    private uint _brightnessMaxRaw = 100;
    private BrightnessSourceKind _brightnessSource = BrightnessSourceKind.Unsupported;
    private bool _isReadingBrightness;

    public required string DeviceName { get; init; }
    public IntPtr HMonitor { get; set; }
    public string? PnpInstanceId { get; set; }
    public string? WmiInstanceName { get; set; }
    public bool IsHdrEnabled { get; set; }
    internal Native.Win32DisplayApi.LUID AdapterId { get; set; }
    public uint TargetId { get; set; }

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    public bool IsMain
    {
        get => _isMain;
        set => SetField(ref _isMain, value);
    }

    public bool IsBuiltin
    {
        get => _isBuiltin;
        set => SetField(ref _isBuiltin, value);
    }

    public List<DisplayModeEntry> Modes
    {
        get => _modes;
        set
        {
            if (SetField(ref _modes, value))
            {
                RebuildAvailableResolutions();
                RebuildAvailableRefreshRates();
            }
        }
    }

    public List<ResolutionKey> AvailableResolutions
    {
        get => _availableResolutions;
        private set => SetField(ref _availableResolutions, value);
    }

    public List<DisplayModeEntry> AvailableRefreshRates
    {
        get => _availableRefreshRates;
        private set => SetField(ref _availableRefreshRates, value);
    }

    public ResolutionKey? CurrentResolution
    {
        get => _currentResolution;
        set
        {
            if (SetField(ref _currentResolution, value))
            {
                RebuildAvailableRefreshRates();
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    public int? CurrentRefreshRate
    {
        get => _currentRefreshRate;
        set
        {
            if (SetField(ref _currentRefreshRate, value))
            {
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CurrentRefreshRateMode));
            }
        }
    }

    public DisplayModeEntry? CurrentRefreshRateMode =>
        CurrentRefreshRate is int hz
            ? AvailableRefreshRates.FirstOrDefault(m => m.RefreshRate == hz)
            : null;

    public string SummaryText
    {
        get
        {
            if (CurrentResolution is null)
            {
                return string.Empty;
            }
            return CurrentRefreshRate is int hz
                ? $"{CurrentResolution.Label} • {hz} Hz"
                : CurrentResolution.Label;
        }
    }

    public double? BrightnessFraction
    {
        get => _brightnessFraction;
        set
        {
            if (SetField(ref _brightnessFraction, value))
            {
                NotifyBrightnessComputedProperties();
            }
        }
    }

    public uint BrightnessMinRaw
    {
        get => _brightnessMinRaw;
        set
        {
            if (SetField(ref _brightnessMinRaw, value))
            {
                OnPropertyChanged(nameof(BrightnessPercentText));
            }
        }
    }

    public uint BrightnessCurrentRaw
    {
        get => _brightnessCurrentRaw;
        set
        {
            if (SetField(ref _brightnessCurrentRaw, value))
            {
                OnPropertyChanged(nameof(BrightnessPercentText));
            }
        }
    }

    public uint BrightnessMaxRaw
    {
        get => _brightnessMaxRaw;
        set
        {
            if (SetField(ref _brightnessMaxRaw, value))
            {
                OnPropertyChanged(nameof(BrightnessPercentText));
            }
        }
    }

    public BrightnessSourceKind BrightnessSource
    {
        get => _brightnessSource;
        set
        {
            if (SetField(ref _brightnessSource, value))
            {
                OnPropertyChanged(nameof(BrightnessSourceLabel));
                OnPropertyChanged(nameof(ShowSourceBadge));
                OnPropertyChanged(nameof(BrightnessPercentText));
            }
        }
    }

    public bool IsReadingBrightness
    {
        get => _isReadingBrightness;
        set
        {
            if (SetField(ref _isReadingBrightness, value))
            {
                NotifyBrightnessComputedProperties();
            }
        }
    }

    public string BrightnessSourceLabel => BrightnessSource.ToDisplayLabel();
    public bool ShowSourceBadge => BrightnessSource != BrightnessSourceKind.Unsupported;
    public bool ShowReadingState => IsReadingBrightness && BrightnessFraction is null;
    public bool ShowSliderState => BrightnessFraction is not null;
    public bool ShowUnavailableState => !IsReadingBrightness && BrightnessFraction is null;
    public bool HasRefreshRates => AvailableRefreshRates.Count > 0;

    public string BrightnessPercentText
    {
        get
        {
            if (BrightnessFraction is not double fraction)
            {
                return string.Empty;
            }

            int pct = (int)Math.Round(Math.Clamp(fraction, 0.0, 1.0) * 100.0);
            if (BrightnessSource == BrightnessSourceKind.Ddc && (BrightnessMaxRaw != 100 || BrightnessMinRaw != 0))
            {
                return $"{pct}% ({BrightnessCurrentRaw}/{BrightnessMaxRaw})";
            }
            return $"{pct}%";
        }
    }

    public void RebuildAvailableResolutions()
    {
        AvailableResolutions = Modes
            .Select(m => m.ResolutionKey)
            .Distinct()
            .OrderByDescending(r => r.Width)
            .ThenByDescending(r => r.Height)
            .ToList();
    }

    public void RebuildAvailableRefreshRates()
    {
        if (CurrentResolution is null)
        {
            AvailableRefreshRates = [];
        }
        else
        {
            AvailableRefreshRates = Modes
                .Where(m => m.ResolutionKey == CurrentResolution)
                .GroupBy(m => m.RefreshRate)
                .Select(g => g.OrderBy(m => m.FixedOutput).First())
                .OrderByDescending(m => m.RefreshRate)
                .ToList();
        }

        OnPropertyChanged(nameof(HasRefreshRates));
        OnPropertyChanged(nameof(CurrentRefreshRateMode));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void NotifyBrightnessComputedProperties()
    {
        OnPropertyChanged(nameof(ShowReadingState));
        OnPropertyChanged(nameof(ShowSliderState));
        OnPropertyChanged(nameof(ShowUnavailableState));
        OnPropertyChanged(nameof(BrightnessPercentText));
    }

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
