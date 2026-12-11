using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace CntlmGUI.Services;

internal static class Detect
{
    public static IEnumerable<string> KnownCntlmPaths()
    {
        var paths = new List<string>();

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        paths.Add(Path.Combine(AppContext.BaseDirectory, "cntlm.exe"));
        if (!string.IsNullOrEmpty(programFilesX86))
            paths.Add(Path.Combine(programFilesX86, "Cntlm", "cntlm.exe"));
        if (!string.IsNullOrEmpty(programFiles))
            paths.Add(Path.Combine(programFiles, "Cntlm", "cntlm.exe"));

        return paths;
    }

    public static IEnumerable<string> KnownIniPaths()
    {
        var paths = new List<string>();
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        if (!string.IsNullOrEmpty(programFilesX86))
            paths.Add(Path.Combine(programFilesX86, "Cntlm", "cntlm.ini"));
        if (!string.IsNullOrEmpty(programFiles))
            paths.Add(Path.Combine(programFiles, "Cntlm", "cntlm.ini"));
        paths.Add(Path.Combine(AppContext.BaseDirectory, "cntlm.ini"));

        return paths;
    }

    /// <summary>枚举本机所有活跃网卡的 IPv4 地址（含回环与通配），用于监听地址下拉。</summary>
    public static List<string> GetLocalIpv4()
    {
        var result = new List<string> { "127.0.0.1", "0.0.0.0" };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (result.Contains(ip)) continue;
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    result.Add(ip);
                }
            }
        }
        catch
        {
            // 忽略枚举失败，至少保留回环与通配
        }
        return result;
    }

    public static string? FindCntlm()
    {
        foreach (var path in KnownCntlmPaths())
        {
            try
            {
                if (File.Exists(path)) return path;
            }
            catch
            {
                // 忽略无效路径
            }
        }

        var searchPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in searchPath.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "cntlm.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // 忽略非法 PATH 项
            }
        }

        return null;
    }
}
