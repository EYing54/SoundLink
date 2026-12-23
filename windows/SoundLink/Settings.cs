using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SoundLink.Transport;

namespace SoundLink;

public partial class MainWindow
{
    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        if (Settings.Visibility == Visibility.Visible) CloseSettings();
        else OpenSettings();
    }

    private void OpenSettings()
    {
        Devices.Visibility = Visibility.Collapsed;
        Settings.Visibility = Visibility.Visible;
        Reveal(Settings);
        RefreshAccounts();
        UpdateLogin();
        SettingsScroll.ScrollToTop();
        ShowConnection();
        BackSettings.Focus();
    }
    private void CloseSettings()
    {
        Devices.Visibility = Visibility.Visible;
        Settings.Visibility = Visibility.Collapsed;
        Reveal(Devices);
        SettingsButton.Focus();
    }

    private void Save()
    {
        if (!_options.Save()) Toast("无法保存偏好设置，请检查本地文件权限");
        RecoveryNote.Visibility = _options.Recovery ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ApplyTheme()
    {
        _options.Apply(Application.Current.Resources);
        foreach (Button button in Appearances.Children)
            SelectStyle(button, (string)button.Tag == _options.Appearance);
        Swatches.Children.Clear();
        bool dark = _options.Dark;
        for (int i = -1; i < Preferences.Schemes.Length; ++i)
        {
            var scheme = i < 0 ? Preferences.SystemScheme() : Preferences.Schemes[i];
            var color = Preferences.Brush(dark ? scheme.Dark : scheme.Primary);
            var stack = new StackPanel { Orientation = Orientation.Horizontal };
            var tile = new Grid { Width = 26, Height = 26, Margin = new Thickness(0, 2, 6, 2) };
            tile.Children.Add(new Ellipse { Fill = color });
            if (i == _options.Palette)
                tile.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M6 13 L11 18 L20 8"), Stroke = dark ? Preferences.Brush(scheme.Ink) : Brushes.White,
                    StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                });
            stack.Children.Add(tile);
            stack.Children.Add(new TextBlock { Text = scheme.Name, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 });
            var button = new Button { Tag = i, Content = stack, Padding = new Thickness(2, 4, 2, 4) };
            AutomationProperties.SetName(button, scheme.Name + (i == _options.Palette ? "，已选中" : ""));
            button.Click += (_, _) =>
            {
                _options.Palette = (int)button.Tag;
                ApplyTheme();
                Save();
                Swatches.Children[_options.Palette + 1].Focus();
            };
            Swatches.Children.Add(button);
        }
    }

    private static void SelectStyle(Button b, bool active)
    {
        if (active) b.SetResourceReference(BackgroundProperty, "Soft");
        else b.Background = Brushes.Transparent;
        b.SetResourceReference(ForegroundProperty, active ? "OnSoft" : "Muted");
        b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void AppearanceClick(object sender, RoutedEventArgs e)
    {
        _options.Appearance = (string)((Button)sender).Tag;
        ApplyTheme();
        Save();
    }
    private void OptionsClick(object sender, RoutedEventArgs e)
    {
        _options.StartHidden = StartHidden.IsChecked == true;
        _options.CloseToTray = CloseToTray.IsChecked == true;
        UpdateCloseHint();
        Save();
    }
    private void UpdateCloseHint()
    {
        var hint = _options.CloseToTray ? "关闭并隐藏到系统托盘" : "退出 SoundLink";
        CloseButton.ToolTip = hint;
        AutomationProperties.SetName(CloseButton, hint);
    }

    private void LaunchClick(object sender, RoutedEventArgs e)
    {
        try { Preferences.SetLogin(sender == AutoStart && AutoStart.IsChecked == true); }
        catch (System.IO.PathTooLongException)
        {
            Toast("程序路径过长，请移至较短的路径后再开启自启动");
        }
        catch (Exception)
        {
            Toast("未能更新当前用户的启动设置");
        }
        UpdateLogin();
    }

    private void UpdateLogin()
    {
        var status = Preferences.LoginStatus;
        AutoStart.IsEnabled = status != StartupStatus.Unavailable;
        AutoStart.IsChecked = status == StartupStatus.Current;
        LoginWarning.Visibility = status is StartupStatus.Current or StartupStatus.Off
            ? Visibility.Collapsed : Visibility.Visible;
        LoginHint.Text = status == StartupStatus.Outdated
            ? "启动项指向旧位置。打开上方开关可改用当前版本。"
            : "暂时无法读取当前用户的启动设置。";
        RemoveStartup.Visibility = status == StartupStatus.Outdated ? Visibility.Visible : Visibility.Collapsed;
    }
    private async void AcceptClick(object sender, RoutedEventArgs e)
    {
        bool enable = Accept.IsChecked == true;
        if (!enable)
        {
            _pinWindow?.Dismiss();
            _options.AcceptPhones = false;
            Save();
        }
        await ChangeListening(enable);
        if (enable) Save();
    }
    private async Task ChangeListening(bool enable)
    {
        if (_linkBusy || _exiting) return;
        _linkBusy = true;
        Accept.IsEnabled = false;
        _options.AcceptPhones = enable;
        try
        {
            // Loading a persisted identity is separate from opening a listener.
            if (_server == null && (enable || LinkIdentity.HasSavedIdentity))
            {
                _server = await Task.Run(() => new LinkServer());
                if (_exiting) { await _server.DisposeAsync(); return; }
                _server.ClientsChanged += ConnectionChanged;
                _server.OnMessage = ReceiveAsync;
            }
            if (enable)
            {
                await _server!.StartAsync();
                _listening = true;
            }
            else
            {
                _listening = false;
                if (_server != null) await _server.StopAsync();
            }
        }
        catch (Exception)
        {
            _listening = false;
            _options.AcceptPhones = false;
            if (_server != null)
            {
                try { await _server.StopAsync(); } catch (Exception) { }
            }
            Toast(enable ? "手机连接服务无法启动，请检查网络后重新开启" : "暂时无法载入配对记录，手机接入已关闭");
        }
        finally
        {
            Accept.IsChecked = _options.AcceptPhones;
            Accept.IsEnabled = true;
            _linkBusy = false;
            ShowConnection();
        }
    }

    private Task<string> ReceiveAsync(string text, CancellationToken cancellation) =>
        Dispatcher.InvokeAsync(() => _listening && !_exiting && !cancellation.IsCancellationRequested
            ? _protocol.HandleAsync(text, cancellation) : Task.FromResult(string.Empty),
            System.Windows.Threading.DispatcherPriority.Normal, cancellation).Task.Unwrap();

    private void ConnectionChanged()
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(ShowConnection);
    }

    private static string LocalAddressList(int port)
    {
        try
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(a => a.OperationalStatus == OperationalStatus.Up &&
                    a.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .OrderByDescending(a => a.GetIPProperties().GatewayAddresses.Any())
                .SelectMany(a => a.GetIPProperties().UnicastAddresses)
                .Where(a => DesktopPolicy.LocalIPv4(a.Address))
                .Select(a => $"{a.Address}:{port}").Distinct();
            return string.Join("  ·  ", addresses);
        }
        catch (NetworkInformationException) { return ""; }
    }

    private void ShowConnection()
    {
        if (_exiting) return;
        bool live = _server != null && _listening;
        var devices = _server?.PairedDevices ?? [];
        // A phone can revoke its own pairing. Discard its local alias as well.
        if (_server != null && !_options.Recovery && _options.Labels.Count > 0)
        {
            var orphaned = _options.Labels.Keys.Except(devices.Select(d => d.Id)).ToArray();
            foreach (var id in orphaned) _options.Labels.Remove(id);
            if (orphaned.Length > 0) Save();
        }
        Paused.Visibility = live || _linkBusy ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Text = _linkBusy ? "正在更新连接…" : live ?
            "在同一局域网内打开手机版 SoundLink，选择这台电脑并输入弹窗中的 PIN 码。" :
            "在设置中开启手机连接后，即可从手机发起配对。";
        RenderDevices(devices, _server?.ActivePhone);
        if (Settings.Visibility == Visibility.Visible)
        {
            string addresses = live ? LocalAddressList(_server!.Port) : "";
            Address.Text = !live ? "开启后，可在同一局域网内用手机控制这台电脑。" :
                Environment.MachineName + (addresses.Length > 0 ? "\n" + addresses : "  ·  等待网络连接");
            Identity.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            Identity.Text = live ? $"电脑指纹  {_server!.Fingerprint[..12].ToUpperInvariant()}" : "";
        }

        // Do not tie requests to the visibility or lifetime of the settings page.
        // A hidden main window would also hide an owned dialog.
        var pending = live ? _server!.PendingPairing : null;
        if (_pinWindow?.ExpiresAt == pending?.ExpiresAt) return;
        _pinWindow?.Dismiss();
        if (pending is not { } request || request.ExpiresAt <= Environment.TickCount64) return;
        var prompt = new PinWindow(request.Code, request.ExpiresAt, request.Phone, _server!.Fingerprint);
        _pinWindow = prompt;
        prompt.Closed += (_, _) =>
        {
            if (_pinWindow == prompt) _pinWindow = null;
            if (prompt.Rejected) _server?.CancelPairing(request.ExpiresAt);
        };
        prompt.Show();
    }

    private void ForgetClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "已连接的手机将断开。下次连接需要重新输入配对码。", "取消全部设备的配对？",
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try { _server?.ForgetAll(); _options.Labels.Clear(); Save(); ShowConnection(); }
        catch (Exception) { Toast("未能移除设备，请稍后再试"); }
    }
}
