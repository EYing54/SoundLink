using System;
using System.Linq;
using System.Windows;

namespace SoundLink;

public partial class MainWindow
{
    private void RenderDevices((string Id, bool Online)[] devices, string? active)
    {
        EmptyDevices.Visibility = devices.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Forget.Visibility = devices.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        PairedLabel.Text = $"{devices.Count(x => x.Online)} 在线  /  共 {devices.Length} 台";

        // Reuse cards so a command from another device cannot erase an edit.
        var rows = DeviceRows.Children.Cast<DeviceCard>().ToDictionary(row => row.DeviceId);
        foreach (var (id, online) in devices)
        {
            if (!rows.Remove(id, out var row))
            {
                _options.Labels.TryGetValue(id, out var label);
                row = new DeviceCard(id, label);
                row.Renamed += name =>
                {
                    if (name.Length == 0) _options.Labels.Remove(id);
                    else _options.Labels[id] = name;
                    Save();
                };
                row.RemovalRequested += name => RemoveDevice(id, name);
                DeviceRows.Children.Add(row);
            }
            row.ShowStatus(online, active);
        }
        foreach (var row in rows.Values) DeviceRows.Children.Remove(row);
    }

    private void RemoveDevice(string id, string name)
    {
        if (MessageBox.Show(this, "这台手机将断开连接。下次连接需要重新输入配对码。",
            $"取消与「{name}」的配对？", MessageBoxButton.OKCancel, MessageBoxImage.Question,
            MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try
        {
            _server?.Forget(id);
            _options.Labels.Remove(id);
            Save();
            ShowConnection();
        }
        catch (Exception) { Toast("暂时无法取消配对，请重试"); }
    }
}
