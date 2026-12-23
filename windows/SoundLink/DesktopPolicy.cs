using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundLink;

internal sealed partial class Preferences
{
    public string Appearance { get; set; } = "system";
    public int Palette { get; set; } = -1;
    [JsonRequired] public bool AcceptPhones { get; set; } = true;
    public bool StartHidden { get; set; }
    public bool CloseToTray { get; set; }
    public Dictionary<string, string> Labels { get; set; } = new();

    [JsonIgnore] public bool Recovery { get; private set; }
    [JsonIgnore] private string _directory = DirectoryPath;
    private static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundLink");
    private string FilePath => Path.Combine(_directory, "appearance.json");
    public static Preferences Load() => Load(DirectoryPath);

    internal static Preferences Load(string directory)
    {
        // A missing directory is a clean install. A missing settings file in an
        // existing installation must not reactivate previously paired phones.
        var fallback = new Preferences { _directory = directory };
        try
        {
            var result = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(fallback.FilePath));
            if (result == null || result.Appearance is not ("system" or "light" or "dark"))
                throw new InvalidDataException();
            result._directory = directory;
            result.Labels ??= new();
            return result;
        }
        catch (DirectoryNotFoundException)
        {
            if (!Directory.Exists(directory) && fallback.Save()) return fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   JsonException or InvalidDataException or System.Security.SecurityException) { }
        fallback.AcceptPhones = false;
        fallback.Recovery = true;
        return fallback;
    }

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(_directory);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, FilePath, true);
            Recovery = false;
            return true;
        }
        catch (Exception) { return false; }
    }
}

internal enum StartupStatus { Off, Current, Outdated, Unavailable }

internal static class DesktopPolicy
{
    internal static string LoginCommand(string app) => $"\"{Path.GetFullPath(app)}\" --login";

    internal static StartupStatus Startup(string? stored, string? app)
    {
        if (string.IsNullOrWhiteSpace(stored)) return StartupStatus.Off;
        if (string.IsNullOrWhiteSpace(app)) return StartupStatus.Unavailable;
        var command = stored.Trim();
        int end = command.IndexOf('"', 1);
        if (command[0] != '"' || end < 2 || end + 1 == command.Length ||
            !char.IsWhiteSpace(command[end + 1]) || command[(end + 1)..].Trim() != "--login")
            return StartupStatus.Outdated;
        try
        {
            var path = command[1..end];
            return Path.IsPathFullyQualified(path) &&
                string.Equals(Path.GetFullPath(app), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
                ? StartupStatus.Current : StartupStatus.Outdated;
        }
        catch (Exception) { return StartupStatus.Outdated; }
    }

    internal static bool HideOnClose(bool closeToTray, bool trayAvailable) =>
        closeToTray && trayAvailable;

    internal static int SecondsLeft(long expiresAt, long now) =>
        (int)((Math.Clamp(expiresAt - now, 0, 15_000) + 999) / 1000);

    internal static string DeviceStatus(string id, bool online, string? active) =>
        !online ? "离线" : id == active ? "正在使用" : "已连接";

    internal static bool LocalIPv4(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _]
        or [169, 254, _, _] or [100, >= 64 and <= 127, _, _];
}
