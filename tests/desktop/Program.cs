using SoundLink;
using System.Net;

int count = 0;
void Check(string what, bool value)
{
    if (!value) throw new InvalidOperationException(what);
    Console.WriteLine($"PASS {what}");
    ++count;
}

string root = Directory.CreateTempSubdirectory("SoundLinkTest-").FullName;
try
{
    string profile = Path.Combine(root, "SoundLink");
    string path = Path.Combine(profile, "appearance.json");
    var prefs = Preferences.Load(profile);
    Check("Clean install initializes explicit preferences", prefs.AcceptPhones && !prefs.Recovery && File.Exists(path));
    Check("Defaults use system color and leave both tray options off",
        prefs.Palette == -1 && !prefs.StartHidden && !prefs.CloseToTray);
    prefs.Palette = 7;
    prefs.StartHidden = prefs.CloseToTray = true;
    prefs.AcceptPhones = false;
    prefs.Labels["id"] = "手机";
    var reloaded = prefs.Save() ? Preferences.Load(profile) : throw new IOException();
    Check("Reception off and local names survive restart", !reloaded.AcceptPhones && reloaded.Labels["id"] == "手机");
    Check("Tray options and last palette persist", reloaded.StartHidden && reloaded.CloseToTray && reloaded.Palette == 7);
    File.WriteAllText(path, """{"Appearance":"dark","AcceptPhones":false,"Palette":2,"StartHidden":true,"SelectOnly":true}""");
    prefs = Preferences.Load(profile);
    Check("Existing 0.2 preferences retain explicit colors and startup behavior",
        !prefs.AcceptPhones && prefs.Palette == 2 && prefs.StartHidden && !prefs.CloseToTray && !prefs.Recovery);
    File.WriteAllText(path, """{"Appearance":"light","AcceptPhones":true}""");
    prefs = Preferences.Load(profile);
    Check("Read existing 0.1 settings", prefs.AcceptPhones && !prefs.Recovery && prefs.Labels.Count == 0);
    foreach (var broken in new[] { "", "{", "null", "{}", """{"AcceptPhones":"false"}""" })
    {
        File.WriteAllText(path, broken);
        prefs = Preferences.Load(profile);
        Check($"Fail closed for invalid preferences length {broken.Length}",
            !prefs.AcceptPhones && prefs.Recovery && File.ReadAllText(path) == broken);
    }
    File.Delete(path);
    prefs = Preferences.Load(profile);
    Check("Missing settings in existing installation", prefs.Recovery && !prefs.AcceptPhones);
    Check("Explicitly saving disabled state recovers", prefs.Save() && !Preferences.Load(profile).Recovery &&
        !Preferences.Load(profile).AcceptPhones);
    string old = Path.Combine(root, "Old App", "SoundLink.exe");
    string app = Path.Combine(root, "New App", "SoundLink.exe");
    string command = DesktopPolicy.LoginCommand(app);
    Check("Login points to current path with spaces", DesktopPolicy.Startup(command, app) == StartupStatus.Current);
    Check("Program moved", DesktopPolicy.Startup(DesktopPolicy.LoginCommand(old), app) == StartupStatus.Outdated);
    Check("Login path normalized", DesktopPolicy.Startup(command, Path.Combine(root, "New App", ".", "SoundLink.exe")) == StartupStatus.Current);
    Check("Extra arguments", DesktopPolicy.Startup(command+" --other",app) == StartupStatus.Outdated);
    Check("Startup disabled", DesktopPolicy.Startup(null,app) == StartupStatus.Off);
    Check("Closing hides only when requested and tray is available", DesktopPolicy.HideOnClose(true, true) &&
        !DesktopPolicy.HideOnClose(true, false) && !DesktopPolicy.HideOnClose(false, true) &&
        !DesktopPolicy.HideOnClose(false, false));
    Check("PIN uses monotonic deadline and rounds partial seconds up", DesktopPolicy.SecondsLeft(17000, 2000) == 15 &&
        DesktopPolicy.SecondsLeft(17000, 2999) == 15 && DesktopPolicy.SecondsLeft(17000, 3000) == 14 &&
        DesktopPolicy.SecondsLeft(17000, 16999) == 1);
    Check("Expired PIN is hidden", DesktopPolicy.SecondsLeft(17000, 17000) == 0 &&
        DesktopPolicy.SecondsLeft(17000, 45000) == 0);
    Check("Only the active online device is highlighted", DesktopPolicy.DeviceStatus("a", true, "a") == "正在使用" &&
        DesktopPolicy.DeviceStatus("a", true, "b") == "已连接" && DesktopPolicy.DeviceStatus("a", true, null) == "已连接" &&
        DesktopPolicy.DeviceStatus("a", false, "a") == "离线");
    Check("Only addresses accepted by manual pairing", DesktopPolicy.LocalIPv4(IPAddress.Parse("100.64.1.2")) &&
        DesktopPolicy.LocalIPv4(IPAddress.Parse("192.168.1.10")) && !DesktopPolicy.LocalIPv4(IPAddress.Parse("172.32.0.1"))
        && !DesktopPolicy.LocalIPv4(IPAddress.Loopback));
}
finally { Directory.Delete(root, true); }
Console.WriteLine($"Passed {count} desktop policy checks.");
