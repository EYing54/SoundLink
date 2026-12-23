using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace SoundLink;

internal sealed partial class Preferences
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static StartupStatus LoginStatus
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunPath);
                return DesktopPolicy.Startup(key?.GetValue("SoundLink") as string, Environment.ProcessPath);
            }
            catch (Exception) { return StartupStatus.Unavailable; }
        }
    }

    public static void SetLogin(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunPath);
        if (!enabled) { key.DeleteValue("SoundLink", false); return; }
        var command = DesktopPolicy.LoginCommand(Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位当前程序"));
        if (command.Length > 260) throw new PathTooLongException();
        key.SetValue("SoundLink", command);
    }

    public bool Dark
    {
        get
        {
            if (Appearance != "system") return Appearance == "dark";
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is 0;
            }
            catch { return false; }
        }
    }
    public static readonly (string Name, string Primary, string Ink, string Soft, string Dark, string Shade, string Neutral)[] Schemes =
    [
        ("紫藤","65558F","301D55","EADDFF","CFBDFE","47366F","655F73"),
        ("海蓝","1E6191","002E49","CDE5FF","9ACBFF","024B77","526679"),
        ("松绿","006B54","00382C","9AF5D3","7BD8B8","00513F","48675D"),
        ("琥珀","855300","452800","FFDDB1","FFB95C","663E00","745F47"),
        ("蔷薇","90476A","521436","FFD8E7","FFAFD3","723052","755865"),
        ("靛蓝","414FA3","112271","DFE1FF","BCC2FF","293789","575F79"),
        ("珊瑚","9B442F","5E1706","FFDBD2","FFB4A1","7C2D19","785E58"),
        ("青瓷","006972","00363B","9DF0FA","81D4DE","004F56","506569")
    ];
    public static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString("#" + hex));

    // Keep the hue of a custom Windows accent while reserving contrast for labels
    // and the white check mark, even when the user chooses a very pale accent.
    internal static (string Name, string Primary, string Ink, string Soft, string Dark, string Shade, string Neutral)
        SystemScheme()
    {
        var accent = SystemParameters.WindowGlassColor;
        try
        {
            var c = new UISettings().GetColorValue(UIColorType.Accent);
            accent = Color.FromRgb(c.R, c.G, c.B);
        }
        catch (Exception) { /* Windows glass color is also available without WinRT. */ }
        static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";
        static Color Mix(Color c, byte target, double fraction)
        {
            byte Channel(byte source) => (byte)Math.Round(source + (target - source) * fraction);
            return Color.FromRgb(Channel(c.R), Channel(c.G), Channel(c.B));
        }
        var primary = accent;
        while (.2126 * primary.ScR + .7152 * primary.ScG + .0722 * primary.ScB > .145)
            primary = Mix(primary, 0, .06);
        return ("系统色", Hex(primary), Hex(Mix(primary, 0, .6)), Hex(Mix(accent, 255, .82)),
            Hex(Mix(accent, 255, .66)), Hex(Mix(primary, 0, .24)), Hex(Mix(primary, 100, .8)));
    }

    public void Apply(ResourceDictionary resources)
    {
        bool dark = Dark;
        if (Palette < -1 || Palette >= Schemes.Length) Palette = -1;
        var p = Palette == -1 ? SystemScheme() : Schemes[Palette];
        var n = Brush(p.Neutral).Color;
        SolidColorBrush Tint(double amount)
        {
            byte F(byte x) => (byte)Math.Round(x + ((amount > 0 ? 255 : 0) - x) * Math.Abs(amount));
            return new(Color.FromRgb(F(n.R), F(n.G), F(n.B)));
        }
        resources["Accent"] = Brush(dark ? p.Dark : p.Primary);
        resources["OnAccent"] = Brush(dark ? p.Ink : "FFFFFF");
        resources["Soft"] = Brush(dark ? p.Shade : p.Soft);
        resources["OnSoft"] = Brush(dark ? p.Soft : p.Ink);
        resources["Surface"] = Tint(dark ? -.81 : .965);
        resources["Panel"] = Tint(dark ? -.64 : .91);
        resources["High"] = Tint(dark ? -.49 : .82);
        resources["Subtle"] = Tint(dark ? -.31 : .69);
        resources["Text"] = Tint(dark ? .9 : -.76);
        resources["Muted"] = Tint(dark ? .67 : -.21);
    }
}
