using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace SoundLink;

public partial class App : Application
{
    internal Preferences Options { get; private set; } = new();
    private Mutex? _single;
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _listener;
    private UISettings? _colors;
    private bool _owns;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--self-test"))
        {
            NativeCheck(e.Args.Contains("--sample-cover"));
            return;
        }
        // A second launch must bring the tray window back instead of starting
        // another network listener. Keep instances isolated per desktop session.
        _single = new Mutex(true, @"Local\SoundLink.Desktop.Single", out _owns);
        if (!_owns)
        {
            try { using var evt = EventWaitHandle.OpenExisting(@"Local\SoundLink.Desktop.Restore"); evt.Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
            Shutdown();
            return;
        }
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SoundLink.Desktop.Restore");
        Options = Preferences.Load();
        Options.Apply(Resources);
        var window = new MainWindow(Options);
        MainWindow = window;
        _listener = ThreadPool.RegisterWaitForSingleObject(_activate,
            (_, _) => Dispatcher.BeginInvoke(window.Restore), null, Timeout.Infinite, false);
        SystemEvents.UserPreferenceChanged += UpdateTheme;
        try
        {
            _colors = new UISettings();
            _colors.ColorValuesChanged += ColorValuesChanged;
        }
        catch (Exception) { _colors = null; }
        if (!Options.StartHidden || e.Args.Contains("--show")) window.Show();
        window.InitializeServices();
    }

    private void ColorValuesChanged(UISettings sender, object args) => RefreshTheme();
    private void UpdateTheme(object sender, UserPreferenceChangedEventArgs e) => RefreshTheme();

    private void RefreshTheme()
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            if ((Options.Appearance == "system" || Options.Palette == -1) && MainWindow is MainWindow window)
                window.ApplyTheme();
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= UpdateTheme;
        if (_colors != null) _colors.ColorValuesChanged -= ColorValuesChanged;
        _listener?.Unregister(null);
        _activate?.Dispose();
        if (_owns) _single?.ReleaseMutex();
        _single?.Dispose();
        base.OnExit(e);
    }
}
