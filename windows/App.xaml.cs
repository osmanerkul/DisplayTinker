using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using DisplayTinker.Native;
using DisplayTinker.Services;
using DisplayTinker.Views;

namespace DisplayTinker;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\DisplayTinker_Windows_SingleInstance";

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private Mutex? _singleInstanceMutex;
    private System.Windows.Forms.NotifyIcon? _notifyIcon;
    private System.Windows.Forms.ToolStripMenuItem? _launchAtLoginMenuItem;
    private DisplayChangeMessageWindow? _displayChangeWindow;
    private DisplayManager? _displayManager;
    private PopoverWindow? _popoverWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (HasArg(e.Args, "--probe"))
        {
            Task.Run(() => HandleProbeAsync(e.Args)).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        _displayManager = new DisplayManager(Dispatcher);
        _popoverWindow = new PopoverWindow(_displayManager, QuitApplication);

        SetupTrayIcon();
        SetupHotPlugListener();

        _displayManager.LaunchAtLoginChanged += (_, _) => UpdateTrayMenuState();
        _displayManager.RefreshAll();
        UpdateTrayMenuState();

        if (HasArg(e.Args, "--show"))
        {
            _popoverWindow.ShowNearTray(suppressAutoHide: true);
        }
    }

    private static async Task HandleProbeAsync(string[] args)
    {
        bool writeTest = HasArg(args, "--probe-write-test");
        string? outPath = GetArgValue(args, "--probe-out");

        var manager = new DisplayManager();
        string report = await manager.RunCliProbeAsync(writeTest);

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            await File.WriteAllTextAsync(outPath, report);
        }

        if (AttachConsole(-1))
        {
            Console.WriteLine(report);
        }
    }

    private void SetupTrayIcon()
    {
        Icon appIcon = LoadTrayIcon();

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open DisplayTinker", null, (_, _) => _popoverWindow?.ShowNearTray());
        menu.Items.Add("Refresh Displays", null, (_, _) => _displayManager?.RefreshAll());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        _launchAtLoginMenuItem = new System.Windows.Forms.ToolStripMenuItem("Launch at Login")
        {
            CheckOnClick = false
        };
        _launchAtLoginMenuItem.Click += (_, _) =>
        {
            if (_displayManager is not null)
            {
                _displayManager.SetLaunchAtLogin(!_displayManager.LaunchAtLogin);
            }
        };
        menu.Items.Add(_launchAtLoginMenuItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => QuitApplication());

        _notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = appIcon,
            Text = "DisplayTinker",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, mouseArgs) =>
        {
            if (mouseArgs.Button == System.Windows.Forms.MouseButtons.Left)
            {
                if (_popoverWindow is not null && !_popoverWindow.IsVisible && _popoverWindow.WasJustDeactivated)
                {
                    return;
                }
                _popoverWindow?.ToggleNearTray();
            }
        };
    }

    private void UpdateTrayMenuState()
    {
        if (_launchAtLoginMenuItem is not null && _displayManager is not null)
        {
            _launchAtLoginMenuItem.Checked = _displayManager.LaunchAtLogin;
        }
    }

    private void SetupHotPlugListener()
    {
        _displayChangeWindow = new DisplayChangeMessageWindow(() =>
        {
            _displayManager?.ScheduleHotPlugRefresh();
        });
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Resources/AppIcon.ico", UriKind.Absolute);
            var streamInfo = GetResourceStream(uri);
            if (streamInfo is not null)
            {
                using Stream stream = streamInfo.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
            // Fall through to executable icon.
        }

        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath) && File.Exists(processPath))
        {
            Icon? extracted = System.Drawing.Icon.ExtractAssociatedIcon(processPath);
            if (extracted is not null)
            {
                return extracted;
            }
        }

        return SystemIcons.Application;
    }

    private void QuitApplication()
    {
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _displayChangeWindow?.Dispose();
        _displayChangeWindow = null;

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        if (_singleInstanceMutex is not null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if not owned.
            }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    private static bool HasArg(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private sealed class DisplayChangeMessageWindow : System.Windows.Forms.NativeWindow, IDisposable
    {
        private readonly Action _onDisplayChange;

        public DisplayChangeMessageWindow(Action onDisplayChange)
        {
            _onDisplayChange = onDisplayChange;
            CreateHandle(new System.Windows.Forms.CreateParams
            {
                Caption = "DisplayTinkerDisplayChangeListener",
                X = 0,
                Y = 0,
                Width = 0,
                Height = 0,
                Style = 0
            });
        }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == Win32DisplayApi.WM_DISPLAYCHANGE)
            {
                _onDisplayChange();
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }
}
