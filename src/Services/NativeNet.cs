using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace CntlmGUI.Services;

internal static class NativeNet
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const int ErrorInsufficientBuffer = 122;

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;
        public uint LocalScopeId;
        public uint LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;
        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        [MarshalAs(UnmanagedType.Bool)] bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    public static int? FindListeningPid(string? listenHost, int port) =>
        TryFindListeningPid(listenHost, port, out var pid) ? pid : null;

    public static bool TryFindListeningPid(string? listenHost, int port, out int? pid)
    {
        pid = null;
        if (port is < 1 or > 65535) return true;

        var trimmed = (listenHost ?? "").Trim().Trim('[', ']');
        var anyTarget = trimmed.Length == 0 || trimmed is "0.0.0.0" or "*" or "+" or "::";
        IPAddress.TryParse(trimmed, out var targetIp);

        var candidates = new List<(int Pid, bool ExactMatch)>();
        var ok4 = CollectIpv4Listeners(port, anyTarget, targetIp, candidates);
        var ok6 = CollectIpv6Listeners(port, anyTarget, targetIp, candidates);

        if (!ok4 && !ok6) return false;
        if (candidates.Count == 0) return true;

        int? bestExact = null;
        int? bestWildcard = null;
        var bestWildcardIsCntlm = false;

        foreach (var (candidatePid, exact) in candidates)
        {
            var isCntlm = IsCntlmProcess(candidatePid);
            if (exact)
            {
                if (isCntlm)
                {
                    pid = candidatePid;
                    return true;
                }
                bestExact ??= candidatePid;
            }
            else if (isCntlm)
            {
                if (!bestWildcardIsCntlm)
                {
                    bestWildcard = candidatePid;
                    bestWildcardIsCntlm = true;
                }
            }
            else
            {
                bestWildcard ??= candidatePid;
            }
        }

        pid = bestExact ?? bestWildcard;
        return true;
    }

    public static bool IsPortListening(string? listenHost, int port, out int? pid)
    {
        if (TryFindListeningPid(listenHost, port, out pid))
            return pid != null;

        pid = null;
        if (port is < 1 or > 65535) return false;

        var trimmed = (listenHost ?? "").Trim().Trim('[', ']');
        var probeHost = (trimmed.Length == 0 || trimmed is "0.0.0.0" or "*" or "+" or "::") ? "127.0.0.1" : trimmed;
        return ProbeTcp(probeHost, port);
    }

    private static bool CollectIpv4Listeners(int port, bool anyTarget, IPAddress? targetIp,
        List<(int Pid, bool ExactMatch)> candidates)
    {
        var buffer = QueryTable(AfInet);
        if (buffer == IntPtr.Zero) return false;

        try
        {
            var count = Marshal.ReadInt32(buffer);
            var rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
            for (var i = 0; i < count; i++)
            {
                var rowPtr = IntPtr.Add(buffer, sizeof(int) + i * rowSize);
                var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr);
                if (DecodePort(row.LocalPort) != port) continue;

                var ip = new IPAddress(row.LocalAddr);
                if (MatchesTarget(ip, anyTarget, targetIp, out var exact))
                    candidates.Add(((int)row.OwningPid, exact));
            }
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool CollectIpv6Listeners(int port, bool anyTarget, IPAddress? targetIp,
        List<(int Pid, bool ExactMatch)> candidates)
    {
        var buffer = QueryTable(AfInet6);
        if (buffer == IntPtr.Zero) return false;

        try
        {
            var count = Marshal.ReadInt32(buffer);
            var rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();
            for (var i = 0; i < count; i++)
            {
                var rowPtr = IntPtr.Add(buffer, sizeof(int) + i * rowSize);
                var row = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(rowPtr);
                if (DecodePort(row.LocalPort) != port) continue;

                var ip = new IPAddress(row.LocalAddr);
                if (MatchesTarget(ip, anyTarget, targetIp, out var exact))
                    candidates.Add(((int)row.OwningPid, exact));
            }
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IntPtr QueryTable(int addressFamily)
    {
        var size = 0;
        var res = GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, TcpTableOwnerPidListener, 0);
        if (res != ErrorInsufficientBuffer || size <= 0) return IntPtr.Zero;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            res = GetExtendedTcpTable(buffer, ref size, false, addressFamily, TcpTableOwnerPidListener, 0);
            if (res == 0) return buffer;

            Marshal.FreeHGlobal(buffer);
            if (res != ErrorInsufficientBuffer || size <= 0) break;
        }

        return IntPtr.Zero;
    }

    internal static bool MatchesTarget(IPAddress listenerIp, bool anyTarget, IPAddress? targetIp, out bool exact)
    {
        if (anyTarget)
        {
            exact = true;
            return true;
        }

        if (targetIp == null)
        {
            exact = false;
            return false;
        }

        if (listenerIp.Equals(targetIp)
            || (listenerIp.IsIPv4MappedToIPv6 && listenerIp.MapToIPv4().Equals(targetIp)))
        {
            exact = true;
            return true;
        }

        if (listenerIp.Equals(IPAddress.Any) || listenerIp.Equals(IPAddress.IPv6Any))
        {
            exact = false;
            return true;
        }

        exact = false;
        return false;
    }

    internal static int DecodePort(uint networkPort) =>
        ((int)(networkPort & 0xFF) << 8) | (int)((networkPort >> 8) & 0xFF);

    private static bool ProbeTcp(string host, int port)
    {
        try
        {
            using var cts = new CancellationTokenSource(500);
            using var client = new TcpClient();
            client.ConnectAsync(host, port, cts.Token).GetAwaiter().GetResult();
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsCntlmProcess(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.ProcessName.Equals("cntlm", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
