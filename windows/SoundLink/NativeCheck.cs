using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Windows.Storage.Streams;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoundLink.Media;
using SoundLink.Transport;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace SoundLink;

public partial class App
{
    // Explicit, offline smoke test. Only synthetic devices go into the renderings.
    private async void NativeCheck(bool sampleCover)
    {
        int result = 1;
        try
        {
            string dir = Path.Combine(Environment.CurrentDirectory, "SoundLink-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            using var log = new StreamWriter(Path.Combine(dir, "check.txt")) { AutoFlush = true };
            try
            {
                Options.AcceptPhones = false;
                Options.Apply(Resources);
                var window = new MainWindow(Options)
                {
                    ShowInTaskbar = false, ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -15000, Top = -15000
                };
                window.Show();
                await window.RunCheckAsync(dir, sampleCover);
                log.WriteLine("WPF=ok");
                log.WriteLine("OfflineDevices=ok");
                log.WriteLine("ActiveDevice=ok");
                log.WriteLine("PairingWindow=ok");
                if (sampleCover) log.WriteLine("Artwork=ok");
                try
                {
                    var manager = await Manager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                    _ = manager.GetSessions().Count;
                    log.WriteLine("GSMTC=available");
                }
                catch (Exception ex) { log.WriteLine($"GSMTC={ex.GetType().Name}"); }
                var reading = await Task.Run(SystemVolume.Read).WaitAsync(TimeSpan.FromSeconds(5));
                log.WriteLine("MasterVolume=" + (reading.Percent >= 0 ? "available" : "unavailable"));
                using (var engine = new MediaEngine())
                {
                    await engine.StartAsync().WaitAsync(TimeSpan.FromSeconds(8));
                    await Task.Delay(700);
                    _ = Protocol.Encode(engine.State);
                    log.WriteLine("MediaEngine=ok");
                }
                using (var certificate = LinkIdentity.CreateCertificate())
                {
                    byte[] exported = certificate.Export(X509ContentType.Pkcs12);
                    byte[] wrapped = ProtectedData.Protect(exported, null, DataProtectionScope.CurrentUser);
                    byte[] restored = ProtectedData.Unprotect(wrapped, null, DataProtectionScope.CurrentUser);
                    using var reloaded = X509CertificateLoader.LoadPkcs12(restored, null);
                    if (!reloaded.HasPrivateKey || certificate.Thumbprint != reloaded.Thumbprint)
                        throw new CryptographicException("Unable to restore a test identity.");
                    CryptographicOperations.ZeroMemory(exported);
                    CryptographicOperations.ZeroMemory(restored);
                    log.WriteLine("DPAPI=ok");
                }
                result = 0;
            }
            catch (Exception ex) { log.WriteLine(ex); }
        }
        catch (Exception) { result = 2; }
        Shutdown(result);
    }
}

public partial class MainWindow
{
    internal async Task RunCheckAsync(string directory, bool sampleCover)
    {
        async Task SaveFrame(string name, Window? popup = null)
        {
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var panel = popup ?? this;
            var root = (FrameworkElement)panel.Content;
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),
                (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var c = visual.RenderOpen())
            {
                var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
                c.DrawRectangle(panel.Background, null, area);
                c.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area }, null, area);
            }
            bmp.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            png.Save(file);
        }
        try
        {
            _suppressMotion = true;
            _options.Appearance = "light";
            ApplyTheme();
            ShowConnection();
            await SaveFrame("empty");
            Paused.Visibility = Visibility.Collapsed;
            const string first = "3e82bc00", second = "b615fe00", third = "1846c100";
            _options.Labels[first] = "小米 15";
            _options.Labels[second] = "Pixel 9";
            _options.Labels[third] = "平板电脑";
            (string Id, bool Online)[] devices = [(first, true), (second, true), (third, false)];
            RenderDevices(devices, first);
            if (DeviceRows.Children.Count != 3 || EmptyDevices.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Paired devices did not render");
            var card = (DeviceCard)DeviceRows.Children[0];
            if (!card.Status.Text.StartsWith("正在使用")) throw new InvalidOperationException("Missing active device");
            await SaveFrame("devices");
            RenderDevices(devices, second);
            if (DeviceRows.Children[0] != card || card.Status.Text.StartsWith("正在使用") ||
                !((DeviceCard)DeviceRows.Children[1]).Status.Text.StartsWith("正在使用"))
                throw new InvalidOperationException("Failed to change active device");
            if (sampleCover)
            {
                // The optional input is the JPEG generated by tests/preview.
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream))
                {
                    var input = new FileInfo("album.jpg");
                    if (input.Length is 0 or > 2_097_152) throw new InvalidDataException();
                    writer.WriteBytes(File.ReadAllBytes(input.FullName));
                    await writer.StoreAsync();
                    writer.DetachStream();
                }
                stream.Seek(0);
                var reference = RandomAccessStreamReference.CreateFromStream(stream);
                var picture = await ArtworkLoader.LoadAsync(reference, false, CancellationToken.None);
                if (picture == null) throw new InvalidDataException("Cover was not decoded");
                using var encoded = new MemoryStream(picture.Bytes);
                _ = BitmapFrame.Create(encoded, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
            for (int palette = 0; palette < Preferences.Schemes.Length; ++palette)
            {
                _options.Palette = palette;
                _options.Appearance = "dark";
                ApplyTheme();
                await SaveFrame("dark-" + palette);
            }
            OpenSettings();
            await SaveFrame("settings");
            if (Swatches.Children.Count != 9 || !CloseToTray.IsVisible || !StartHidden.IsVisible || !AutoStart.IsVisible)
                throw new InvalidOperationException("Missing settings");
            SettingsScroll.ScrollToEnd();
            await SaveFrame("themes");
            CloseSettings();
            Paused.Visibility = Visibility.Visible;
            RenderDevices([(third, false)], null);
            if (DeviceRows.Children.Count != 1 || Forget.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Offline pairing management unavailable");
            await SaveFrame("offline-devices");
            Paused.Visibility = Visibility.Collapsed;
            RenderDevices(devices, first);
            Width = 920;
            await SaveFrame("wide");
            Width = MinWidth;
            Height = MinHeight;
            await SaveFrame("compact");
            if (((DeviceCard)DeviceRows.Children[0]).DisplayName.ActualWidth < 60)
                throw new InvalidOperationException("Compact device layout is too small");
            var prompt = new PinWindow("123456", Environment.TickCount64 + 15_000, first, "abcdef012345")
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -15000, Top = -15000, Topmost = false
            };
            prompt.Show();
            await SaveFrame("pairing", prompt);
            if (prompt.Code.Text != "123 456" || !prompt.IsVisible || prompt.TimeLeft.Text.Length == 0)
                throw new InvalidOperationException("PIN dialog is not visible");
            prompt.Dismiss();
            if (prompt.Code.Text != "" || prompt.Rejected) throw new InvalidOperationException("PIN not cleared");
        }
        finally { _exiting = true; _media.Dispose(); }
    }
}
