using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Providers;

// A loopback address by itself does not identify the player. Verify the OS
// owner of the connected server socket before writing any HTTP headers.
internal static class YouTubeLoopback
{
    internal static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        MaxResponseHeadersLength = 32, ConnectTimeout = TimeSpan.FromSeconds(3),
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        ConnectCallback = ConnectAsync
    });

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var destination = context.DnsEndPoint;
        if (!OperatingSystem.IsWindows() || destination.Host != "127.0.0.1") throw Blocked();
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, destination.Port, ct).ConfigureAwait(false);
            int clientPort = ((IPEndPoint)socket.LocalEndPoint!).Port;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                int pid = Owner(TcpTable(), destination.Port, clientPort);
                if (pid > 0)
                {
                    using var process = Process.GetProcessById(pid);
                    if (!PlayerPath(process.MainModule?.FileName)) throw Blocked();
                    return new NetworkStream(socket, ownsSocket: true);
                }
                await Task.Delay(30, ct).ConfigureAwait(false);
            }
            throw Blocked();
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static LibraryException Blocked() => new("DENIED",
        "只允许连接常规安装的 YouTube Music 或 Pear Desktop。请将 API Server 主机设为 127.0.0.1。");

    private static bool PlayerPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        foreach (string root in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        })
        {
            if (!Path.IsPathFullyQualified(root)) continue;
            foreach (var (folder, executable) in new[]
            {
                ("youtube-music", "YouTube Music.exe"), ("YouTube Music", "YouTube Music.exe"),
                ("pear-desktop", "Pear Desktop.exe"), ("Pear Desktop", "Pear Desktop.exe")
            })
                if (string.Equals(path, Path.Combine(root, folder, executable), StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        return false;
    }

    // MIB_TCPTABLE_OWNER_PID contains a DWORD row count, then rows of six
    // DWORDs. IP addresses and the low two bytes of each port are network order.
    internal static int Owner(ReadOnlySpan<byte> table, int serverPort, int clientPort)
    {
        if (table.Length < 4) return 0;
        int count = BinaryPrimitives.ReadInt32LittleEndian(table);
        if (count < 0 || count > (table.Length - 4) / 24) return 0;
        int listener = 0, connected = 0;
        for (int i = 0; i < count; i++)
        {
            var row = table.Slice(4 + 24 * i, 24);
            if (BinaryPrimitives.ReadUInt16BigEndian(row[8..]) != serverPort ||
                BinaryPrimitives.ReadUInt32BigEndian(row[4..]) != 0x7F000001) continue;
            int state = BinaryPrimitives.ReadInt32LittleEndian(row);
            int pid = BinaryPrimitives.ReadInt32LittleEndian(row[20..]);
            if (state == 2) listener = pid;
            if (state == 5 && BinaryPrimitives.ReadUInt32BigEndian(row[12..]) == 0x7F000001 &&
                BinaryPrimitives.ReadUInt16BigEndian(row[16..]) == clientPort) connected = pid;
        }
        return connected == listener ? connected : 0;
    }

    private static byte[] TcpTable()
    {
        const int inet = 2, ownerPidAll = 5, moreSpace = 122;
        int size = 0;
        byte[]? data = null;
        for (int i = 0; i < 4; i++)
        {
            uint result = GetExtendedTcpTable(data, ref size, false, inet, ownerPidAll, 0);
            if (result == 0 && data != null) return data;
            if (result != moreSpace || size is < 4 or > 16 * 1024 * 1024) break;
            data = new byte[size];
        }
        throw Blocked();
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetExtendedTcpTable([Out] byte[]? table, ref int size, bool sorted,
        int family, int kind, int reserved);
}
