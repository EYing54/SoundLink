using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundLink.Media;

// Opens the current multimedia render endpoint, not a per-app audio session.
// Resolve it again before writing so a headset switch cannot receive a stale value.
internal static class SystemVolume
{
    public static VolumeReading Read() => Access(null, null, default);
    public static VolumeReading Write(string expectedDevice, int percent, CancellationToken ct) =>
        Access(expectedDevice, percent, ct);

    private static VolumeReading Access(string? expectedDevice, int? set, CancellationToken ct)
    {
        IDeviceEnumerator? devices = null;
        IDevice? output = null;
        IEndpointVolume? volume = null;
        try
        {
            devices = (IDeviceEnumerator)new Enumerator();
            devices.GetDefaultAudioEndpoint(0, 1, out output); // eRender, eMultimedia
            output.GetId(out var deviceId);
            Guid iid = typeof(IEndpointVolume).GUID;
            output.Activate(ref iid, 0x17, IntPtr.Zero, out volume); // CLSCTX_ALL
            if (set.HasValue && deviceId == expectedDevice)
            {
                ct.ThrowIfCancellationRequested();
                volume.SetMasterVolumeLevelScalar(Math.Clamp(set.Value, 0, 100) / 100f, IntPtr.Zero);
            }
            volume.GetMasterVolumeLevelScalar(out var level);
            return new VolumeReading(deviceId, Math.Clamp((int)Math.Round(level * 100), 0, 100));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            // The default endpoint can disappear between enumerating and activating.
            return new VolumeReading(null, -1);
        }
        finally
        {
            if (volume != null) Marshal.ReleaseComObject(volume);
            if (output != null) Marshal.ReleaseComObject(output);
            if (devices != null) Marshal.ReleaseComObject(devices);
        }
    }

    // COM declarations include preceding vtable entries in Windows SDK order.
    // HRESULTs are translated into exceptions by the built-in COM marshaler.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class Enumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint mask, out IntPtr endpoints);
        void GetDefaultAudioEndpoint(int flow, int role, out IDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(ref Guid iid, uint context, IntPtr activation, out IEndpointVolume volume);
        void OpenPropertyStore(uint access, out IntPtr properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr callback);
        void UnregisterControlChangeNotify(IntPtr callback);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float decibels, IntPtr context);
        void SetMasterVolumeLevelScalar(float scalar, IntPtr context);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float scalar);
    }
}
