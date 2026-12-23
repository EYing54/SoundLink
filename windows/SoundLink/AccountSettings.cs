using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SoundLink.Providers;

namespace SoundLink;

public partial class MainWindow
{
    private readonly SpotifyLibrary _spotify;
    private readonly YouTubeLibrary _youtube;
    private readonly GooglePlaylists _google;
    private readonly LibraryRouter _library;
    private CancellationTokenSource? _authorizing;
    private Button? _pending;

    private async Task<string> HandleLibrary(JsonElement request, CancellationToken ct)
    {
        var response = await _library.HandleAsync(request, ct);
        if (!_exiting && _pending == null)
        {
            if (!_spotify.Connected && SpotifyForm.Visibility == Visibility.Collapsed) SpotifyStatus.Text = "请重新连接。";
            if (!_youtube.Connected && YoutubeForm.Visibility == Visibility.Collapsed) YoutubeStatus.Text = "请重新连接。";
            if (!_google.Connected && GoogleForm.Visibility == Visibility.Collapsed) GoogleStatus.Text = "请重新授权。";
            RefreshAccounts();
        }
        return response;
    }

    private void RefreshAccounts()
    {
        void Show(Button button, StackPanel form, bool connected)
        {
            button.Content = _pending == button ? "取消" : connected ? "断开连接" :
                button == GoogleAuth ? "导入并授权" : "连接";
            button.IsEnabled = _pending == null || _pending == button;
            form.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
            form.IsEnabled = _pending == null;
        }
        Show(SpotifyAuth, SpotifyForm, _spotify.Connected);
        Show(YoutubeAuth, YoutubeForm, _youtube.Connected);
        Show(GoogleAuth, GoogleForm, _google.Connected);
    }

    private void ProviderHelp(object sender, RoutedEventArgs e)
    {
        try
        {
            switch (((Button)sender).Tag)
            {
                case "copy":
                    Clipboard.SetText(SpotifyLogin.RedirectUri);
                    Toast("已复制 Spotify 回调地址");
                    break;
                case "spotify":
                    DesktopLogin.OpenBrowser(new Uri("https://developer.spotify.com/dashboard"));
                    break;
                case "google":
                    DesktopLogin.OpenBrowser(new Uri("https://console.cloud.google.com/apis/library/youtube.googleapis.com"));
                    break;
            }
        }
        catch (Exception) { Toast("无法打开浏览器或访问剪贴板"); }
    }

    private async void AccountClick(object sender, RoutedEventArgs e)
    {
        if (_exiting || sender is not Button button) return;
        if (_authorizing != null)
        {
            if (_pending == button) _authorizing.Cancel();
            return;
        }
        bool spotify = button == SpotifyAuth, youtube = button == YoutubeAuth;
        var status = spotify ? SpotifyStatus : youtube ? YoutubeStatus : GoogleStatus;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = lifetime.Token;
        _authorizing = lifetime;
        _pending = button;
        try
        {
            _library.Invalidate();
            if (spotify ? _spotify.Connected : youtube ? _youtube.Connected : _google.Connected)
            {
                if (spotify) _spotify.Disconnect();
                else if (youtube) _youtube.Disconnect();
                else _google.Disconnect();
                status.Text = "已清除本机授权。可在服务方的账号设置中撤销访问。";
                return;
            }
            RefreshAccounts();
            status.Text = youtube ? "请在 YouTube Music 中批准 SoundLink 连接。" : "请在系统浏览器中完成授权。";
            if (spotify)
                await _spotify.ConnectAsync(SpotifyId.Text, ct);
            else if (youtube)
            {
                if (!int.TryParse(YoutubePort.Text, out var port))
                    throw new LibraryException("INVALID_ARGUMENT", "请输入 API Server 的本机端口。");
                await _youtube.ConnectAsync(port, ct);
            }
            else
            {
                var dialog = new OpenFileDialog
                {
                    Title = "选择 Google 桌面应用 OAuth 客户端配置",
                    Filter = "OAuth 客户端 (*.json)|*.json", CheckFileExists = true
                };
                if (dialog.ShowDialog(this) != true) { status.Text = ""; return; }
                using var file = new FileStream(dialog.FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length is <= 0 or > 65536) throw new LibraryException("INVALID_ARGUMENT", "配置文件大小异常。");
                var bytes = new byte[(int)file.Length];
                try
                {
                    await file.ReadExactlyAsync(bytes, ct);
                    await _google.ConnectAsync(bytes, ct);
                }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            status.Text = "已连接。在手机选择音源，上滑查看播放列表。";
        }
        catch (OperationCanceledException) { status.Text = "已取消或等待超时，可重新连接。"; }
        catch (LibraryException ex) { status.Text = ex.Hint ?? (ex.Code switch
        {
            "OFFLINE" => "请检查播放器、插件和网络连接。",
            "DENIED" or "AUTH_REQUIRED" => "未获得权限，请重新授权。",
            "RATE_LIMIT" => "请求过于频繁，请稍后重试。",
            _ => "未能连接，请检查配置后重试。"
        }); }
        catch (HttpRequestException) { status.Text = "无法访问服务，请检查网络和播放器。"; }
        catch (Exception) { status.Text = "授权记录读写失败，请检查配置文件或当前账户权限。"; }
        finally
        {
            _pending = null;
            _authorizing = null;
            if (!_exiting)
            {
                _library.Invalidate();
                RefreshAccounts();
            }
        }
    }
}
