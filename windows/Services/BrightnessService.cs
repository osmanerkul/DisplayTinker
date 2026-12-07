using System.Management;
using DisplayTinker.Models;
using DisplayTinker.Native;

namespace DisplayTinker.Services;

public sealed class BrightnessService
{
    public static BrightnessService Shared { get; } = new();

    private readonly SemaphoreSlim _ioLock = new(1, 1);

    private BrightnessService() { }

    public Dictionary<string, string> GetWmiFriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, UserFriendlyName, Active FROM WmiMonitorID");
            foreach (ManagementObject obj in searcher.Get())
            {
                try
                {
                    if (obj["InstanceName"] is not string instanceName || string.IsNullOrWhiteSpace(instanceName))
                    {
                        continue;
                    }

                    if (obj["UserFriendlyName"] is ushort[] chars)
                    {
                        string decoded = new(chars.TakeWhile(c => c != 0).Select(c => (char)c).ToArray());
                        decoded = decoded.Trim();
                        if (!string.IsNullOrEmpty(decoded))
                        {
                            result[StripWmiSuffix(instanceName)] = decoded;
                        }
                    }
                }
                finally
                {
                    obj.Dispose();
                }
            }
        }
        catch
        {
            // WMI monitor metadata unavailable on some drivers/VMs.
        }

        return result;
    }

    internal async Task<BrightnessReading?> ReadBrightnessAsync(
        string deviceName,
        IntPtr hMonitor,
        string? pnpInstanceId,
        bool isBuiltin,
        bool isHdrEnabled,
        Win32DisplayApi.LUID adapterId,
        uint targetId)
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (isBuiltin)
                {
                    return TryReadWmi(pnpInstanceId)
                        ?? TryReadDdc(deviceName, hMonitor)
                        ?? (isHdrEnabled ? TryReadHdrSdr(adapterId, targetId) : null);
                }

                if (isHdrEnabled)
                {
                    return TryReadHdrSdr(adapterId, targetId)
                        ?? TryReadDdc(deviceName, hMonitor);
                }

                return TryReadDdc(deviceName, hMonitor) ?? TryReadWmi(pnpInstanceId);
            }).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    internal async Task<uint?> WriteBrightnessAsync(
        string deviceName,
        IntPtr hMonitor,
        double fraction,
        BrightnessSourceKind source,
        uint minRaw,
        uint maxRaw,
        string? wmiInstanceName,
        Win32DisplayApi.LUID adapterId,
        uint targetId)
    {
        double clamped = Math.Clamp(fraction, 0.0, 1.0);

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run<uint?>(() =>
            {
                switch (source)
                {
                    case BrightnessSourceKind.HdrSdr:
                    {
                        uint level = (uint)Math.Clamp(1000 + (Math.Round(clamped * 100.0) * 50), 1000, 6000);
                        return Win32DisplayApi.TrySetSdrWhiteLevel(adapterId, targetId, level) ? level : null;
                    }
                    case BrightnessSourceKind.Ddc:
                    {
                        uint effectiveMax = maxRaw > minRaw ? maxRaw : minRaw + 100;
                        uint raw = minRaw + (uint)Math.Round(clamped * (effectiveMax - minRaw));
                        raw = Math.Clamp(raw, minRaw, effectiveMax);
                        return TryWriteDdc(deviceName, hMonitor, raw) ? raw : null;
                    }
                    case BrightnessSourceKind.Wmi:
                    {
                        byte level = (byte)Math.Clamp((int)Math.Round(clamped * 100.0), 0, 100);
                        return TryWriteWmi(wmiInstanceName, level) ? level : null;
                    }
                    default:
                        return null;
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private static BrightnessReading? TryReadHdrSdr(Win32DisplayApi.LUID adapterId, uint targetId)
    {
        if (!Win32DisplayApi.TryGetSdrWhiteLevel(adapterId, targetId, out uint level))
        {
            return null;
        }

        double fraction = Math.Clamp((level - 1000.0) / 5000.0, 0.0, 1.0);
        return new BrightnessReading(fraction, 1000, level, 6000, BrightnessSourceKind.HdrSdr, null);
    }

    private static BrightnessReading? TryReadDdc(string deviceName, IntPtr cachedHMonitor)
    {
        IntPtr hMonitor = Win32DisplayApi.FindMonitorHandleByDeviceName(deviceName);
        if (hMonitor == IntPtr.Zero)
        {
            hMonitor = cachedHMonitor;
        }
        if (hMonitor == IntPtr.Zero)
        {
            return null;
        }

        if (!Dxva2Api.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
        {
            return null;
        }

        var physicalMonitors = new Dxva2Api.PHYSICAL_MONITOR[count];
        if (!Dxva2Api.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physicalMonitors))
        {
            return null;
        }

        try
        {
            for (int i = 0; i < count; i++)
            {
                IntPtr physHandle = physicalMonitors[i].hPhysicalMonitor;
                if (physHandle == IntPtr.Zero)
                {
                    continue;
                }

                bool ok = Dxva2Api.GetMonitorBrightness(physHandle, out uint min, out uint cur, out uint max);
                for (int attempt = 0; !ok && attempt < 2; attempt++)
                {
                    Thread.Sleep(attempt == 0 ? 80 : 160);
                    ok = Dxva2Api.GetMonitorBrightness(physHandle, out min, out cur, out max);
                }

                if (ok && max > min)
                {
                    double fraction = Math.Clamp((double)(cur - min) / (max - min), 0.0, 1.0);
                    return new BrightnessReading(fraction, min, cur, max, BrightnessSourceKind.Ddc, null);
                }
            }

            return null;
        }
        finally
        {
            Dxva2Api.DestroyPhysicalMonitors(count, physicalMonitors);
        }
    }

    private static bool TryWriteDdc(string deviceName, IntPtr cachedHMonitor, uint rawValue)
    {
        IntPtr hMonitor = Win32DisplayApi.FindMonitorHandleByDeviceName(deviceName);
        if (hMonitor == IntPtr.Zero)
        {
            hMonitor = cachedHMonitor;
        }
        if (hMonitor == IntPtr.Zero)
        {
            return false;
        }

        if (!Dxva2Api.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
        {
            return false;
        }

        var physicalMonitors = new Dxva2Api.PHYSICAL_MONITOR[count];
        if (!Dxva2Api.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physicalMonitors))
        {
            return false;
        }

        try
        {
            bool anySuccess = false;
            for (int i = 0; i < count; i++)
            {
                IntPtr physHandle = physicalMonitors[i].hPhysicalMonitor;
                if (physHandle == IntPtr.Zero)
                {
                    continue;
                }

                bool ok = Dxva2Api.SetMonitorBrightness(physHandle, rawValue);
                if (!ok)
                {
                    Thread.Sleep(40);
                    ok = Dxva2Api.SetMonitorBrightness(physHandle, rawValue)
                        || Dxva2Api.SetVCPFeature(physHandle, 0x10, rawValue);
                }

                if (ok)
                {
                    anySuccess = true;
                }
            }
            return anySuccess;
        }
        finally
        {
            Dxva2Api.DestroyPhysicalMonitors(count, physicalMonitors);
        }
    }

    private static BrightnessReading? TryReadWmi(string? pnpInstanceId)
    {
        if (string.IsNullOrWhiteSpace(pnpInstanceId))
        {
            return null;
        }

        string targetNormalized = StripWmiSuffix(pnpInstanceId);

        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, CurrentBrightness, Active FROM WmiMonitorBrightness");
            foreach (ManagementObject obj in searcher.Get())
            {
                try
                {
                    if (obj["Active"] is bool active && !active)
                    {
                        continue;
                    }

                    if (obj["InstanceName"] is not string instanceName || string.IsNullOrWhiteSpace(instanceName))
                    {
                        continue;
                    }

                    if (!IsPnpMatch(targetNormalized, instanceName))
                    {
                        continue;
                    }

                    uint current = Convert.ToUInt32(obj["CurrentBrightness"]);
                    double fraction = Math.Clamp(current / 100.0, 0.0, 1.0);
                    return new BrightnessReading(fraction, 0, current, 100, BrightnessSourceKind.Wmi, instanceName);
                }
                finally
                {
                    obj.Dispose();
                }
            }
        }
        catch
        {
            // WmiMonitorBrightness is not supported on desktops without internal panels.
        }

        return null;
    }

    private static bool TryWriteWmi(string? wmiInstanceName, byte level)
    {
        if (string.IsNullOrWhiteSpace(wmiInstanceName))
        {
            return false;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject obj in searcher.Get())
            {
                try
                {
                    if (obj["InstanceName"] is not string instanceName)
                    {
                        continue;
                    }

                    if (!string.Equals(instanceName, wmiInstanceName, StringComparison.OrdinalIgnoreCase)
                        && !IsPnpMatch(StripWmiSuffix(wmiInstanceName), instanceName))
                    {
                        continue;
                    }

                    obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, level });
                    return true;
                }
                finally
                {
                    obj.Dispose();
                }
            }
        }
        catch
        {
            // Ignore WMI write failure.
        }

        return false;
    }

    public static bool IsPnpMatch(string normalizedPnpId, string wmiInstanceName)
    {
        string strippedWmi = StripWmiSuffix(wmiInstanceName);
        return string.Equals(normalizedPnpId, strippedWmi, StringComparison.OrdinalIgnoreCase)
            || wmiInstanceName.StartsWith(normalizedPnpId, StringComparison.OrdinalIgnoreCase);
    }

    public static string StripWmiSuffix(string instanceName)
    {
        int underscore = instanceName.LastIndexOf('_');
        if (underscore > 0 && instanceName[(underscore + 1)..].All(char.IsDigit))
        {
            return instanceName[..underscore];
        }
        return instanceName;
    }
}
