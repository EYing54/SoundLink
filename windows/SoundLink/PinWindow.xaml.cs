using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace SoundLink;

internal partial class PinWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    internal long ExpiresAt { get; }
    internal bool Rejected { get; private set; } = true;

    internal PinWindow(string code, long expiresAt, string phone, string computer)
    {
        InitializeComponent();
        Code.Text = code.Insert(3, " ");
        PhoneId.Text = "请求手机    " + phone[..6].ToUpperInvariant();
        ComputerId.Text = "电脑指纹    " + computer[..12].ToUpperInvariant();
        ExpiresAt = expiresAt;
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => { _timer.Start(); Tick(); };
        Closed += (_, _) => { _timer.Stop(); Code.Text = ""; };
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        int seconds = DesktopPolicy.SecondsLeft(ExpiresAt, now);
        if (seconds <= 0) { Dismiss(); return; }
        TimeLeft.Text = $"剩余 {seconds} 秒";
        Remaining.ScaleX = Math.Clamp((ExpiresAt - now) / 15_000d, 0, 1);
    }

    // A completed or timed-out request must never reject a subsequent request.
    internal void Dismiss()
    {
        Rejected = false;
        Close();
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void RejectClick(object sender, RoutedEventArgs e) => Close();

    private void WindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
