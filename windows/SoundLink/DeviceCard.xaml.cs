using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;

namespace SoundLink;

internal partial class DeviceCard : UserControl
{
    internal string DeviceId { get; }
    internal event Action<string>? Renamed;
    internal event Action<string>? RemovalRequested;

    internal DeviceCard(string id, string? name)
    {
        InitializeComponent();
        DeviceId = id;
        SetLabel(name);
    }

    private string Suffix => DeviceId[..6].ToUpperInvariant();
    private string? _customName;

    private void SetLabel(string? name)
    {
        _customName = string.IsNullOrWhiteSpace(name) ? null : name;
        var label = _customName ?? ("手机 " + Suffix);
        DisplayName.Text = label;
        DisplayName.ToolTip = label;
        AutomationProperties.SetName(Remove, "取消与 " + label + " 的配对");
        AutomationProperties.SetName(Edit, "备注 " + label);
    }

    internal void ShowStatus(bool online, string? active)
    {
        bool current = online && DeviceId == active;
        Status.Text = DesktopPolicy.DeviceStatus(DeviceId, online, active) + "   ·   " + Suffix;
        Card.SetResourceReference(Border.BackgroundProperty, current ? "Soft" : "Panel");
        Badge.SetResourceReference(Border.BackgroundProperty, current ? "Accent" : "High");
        PhoneGlyph.SetResourceReference(Shape.StrokeProperty, current ? "OnAccent" : "Muted");
        SetResourceReference(ForegroundProperty, current ? "OnSoft" : "Text");
        Status.SetResourceReference(ForegroundProperty, current ? "OnSoft" : online ? "Accent" : "Muted");
        Edit.SetResourceReference(ForegroundProperty, current ? "OnSoft" : "Text");
        Remove.SetResourceReference(ForegroundProperty, current ? "OnSoft" : "Accent");
    }

    private void EditClick(object sender, RoutedEventArgs e)
    {
        if (Editor.Visibility == Visibility.Visible) { EndEdit(true); return; }
        Edit.Content = "保存";
        AutomationProperties.SetName(Edit, "保存手机备注");
        Editor.Text = _customName ?? "";
        Editor.Visibility = Visibility.Visible;
        DisplayName.Visibility = Visibility.Collapsed;
        Editor.Focus();
        Editor.SelectAll();
    }

    private void EndEdit(bool save)
    {
        string name = Editor.Text.Trim();
        SetLabel(save ? name : _customName);
        Edit.Content = "备注";
        Editor.Visibility = Visibility.Collapsed;
        DisplayName.Visibility = Visibility.Visible;
        Edit.Focus();
        if (save) Renamed?.Invoke(name);
    }

    private void EditorKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        EndEdit(e.Key == Key.Enter);
        e.Handled = true;
    }

    private void RemoveClick(object sender, RoutedEventArgs e) => RemovalRequested?.Invoke(DisplayName.Text);
}
