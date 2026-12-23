using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SoundLink.Media;
using SoundLink.Providers;
using SoundLink.Transport;
using Forms = System.Windows.Forms;
using MediaState = SoundLink.Media.MediaState;

namespace SoundLink;

public partial class MainWindow : Window
{
    private readonly Preferences _options;
    private readonly MediaEngine _media = new();
    private readonly Protocol _protocol;
    private readonly DispatcherTimer _notice = new() { Interval = TimeSpan.FromSeconds(3) };
    private LinkServer? _server;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _icon;
    private PinWindow? _pinWindow;
    private bool _exiting, _listening, _linkBusy, _sending;
    private MediaState? _outgoing;

    internal MainWindow(Preferences options)
    {
        _options = options;
        InitializeComponent();
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 32));
        Accept.IsChecked = options.AcceptPhones;
        RecoveryNote.Visibility = options.Recovery ? Visibility.Visible : Visibility.Collapsed;
        StartHidden.IsChecked = options.StartHidden;
        CloseToTray.IsChecked = options.CloseToTray;
        UpdateCloseHint();
        ApplyTheme();
        _notice.Tick += (_, _) => { _notice.Stop(); Snackbar.Visibility = Visibility.Collapsed; };
        var store = new LibraryStore();
        _spotify = new SpotifyLibrary(store);
        _youtube = new YouTubeLibrary(store);
        _google = new GooglePlaylists(store, _youtube.PlayVideoAsync);
        _library = new LibraryRouter(() => _media.State, _spotify, _youtube, _google);
        _protocol = new Protocol(() => _media.State, _media.GetArt, _media.ExecuteAsync, HandleLibrary);
        SpotifyId.Text = _spotify.ClientId ?? "";
        CallbackUrl.Text = SpotifyLogin.RedirectUri;
        YoutubePort.Text = _youtube.Port.ToString();
        RefreshAccounts();
        _media.Changed += StateUpdated;
        AddHandler(Button.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(PressFeedback), true);
        AddHandler(CheckBox.ClickEvent, new RoutedEventHandler(SwitchFeedback), true);
    }

    private void WindowKey(object sender, KeyEventArgs e)
    {
        if (!Settings.IsVisible || e.Key != Key.Escape || Keyboard.FocusedElement is TextBox) return;
        CloseSettings();
        e.Handled = true;
    }

    internal async void InitializeServices()
    {
        try
        {
            using var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/SoundLink.ico")).Stream;
            using var trayIcon = new System.Drawing.Icon(resource, 32, 32);
            _icon = (System.Drawing.Icon)trayIcon.Clone();
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开 SoundLink", null, (_, _) => Restore());
            menu.Items.Add("设置", null, (_, _) => { Restore(); OpenSettings(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出", null, (_, _) => Quit());
            _tray = new Forms.NotifyIcon { Icon = _icon, Text = "SoundLink", ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Restore(); };
        }
        catch (Exception)
        {
            _tray?.Dispose();
            _tray = null;
            if (!IsVisible) Show();
            Toast("系统托盘不可用，将使用任务栏");
        }
        var initialization = _media.StartAsync();
        if (_options.Recovery) Toast("未能读取设置，手机连接已暂停");
        await ChangeListening(_options.AcceptPhones);
        try { await initialization; }
        catch (Exception) { Toast("暂时无法读取系统媒体，请检查播放器"); }
    }

    internal void Restore()
    {
        if (_exiting) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.Handled) return;
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void HideToTray(object sender, RoutedEventArgs e)
    {
        if (_tray == null) WindowState = WindowState.Minimized;
        else { Hide(); CloseSettings(); }
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_exiting || e.Cancel) return;
        e.Cancel = true;
        if (DesktopPolicy.HideOnClose(_options.CloseToTray, _tray != null))
            Dispatcher.BeginInvoke(() => HideToTray(this, new RoutedEventArgs()));
        else Dispatcher.BeginInvoke(Quit);
    }

    private async void Quit()
    {
        if (_exiting) return;
        _exiting = true;
        Hide();
        _notice.Stop();
        _pinWindow?.Dismiss();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _icon?.Dispose();
        _authorizing?.Cancel();
        _library.Dispose();
        _google.Dispose();
        _youtube.Dispose();
        _spotify.Dispose();
        _media.Dispose();
        if (_server != null)
        {
            _server.ClientsChanged -= ConnectionChanged;
            _server.OnMessage = null;
            try { await _server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (Exception) { /* Shutdown also closes all process handles. */ }
        }
        Application.Current.Shutdown();
    }

    private void Toast(string message)
    {
        Notice.Text = message;
        Snackbar.Visibility = Visibility.Visible;
        Reveal(Snackbar);
        _notice.Stop(); _notice.Start();
    }

    private void StateUpdated(MediaState state)
    {
        if (_exiting) return;
        _library.Selected(state.Selected);
        if (_server?.ConnectedCount > 0)
        {
            _outgoing = state;
            if (!_sending) SendUpdates();
        }
    }
    private async void SendUpdates()
    {
        _sending = true;
        try
        {
            // Bound the queue when network throughput is lower than the event rate.
            while (!_exiting && _outgoing is { } state && _server != null)
            {
                _outgoing = null;
                await _server.BroadcastAsync(Protocol.Encode(state));
            }
        }
        catch (Exception) { if (!_exiting) ShowConnection(); }
        finally { _sending = false; }
    }

}
