using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CntlmGUI.Services;

internal static class CntlmService
{
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceRunning = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr hService, out ServiceStatus lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    /// <summary>解析服务实际使用的 cntlm.ini，解析失败返回 null。</summary>
    public static string? ConfigPath(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return null;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($"{ServicesKey}\\{serviceName.Trim()}");
            if (key == null) return null;

            string? imagePath = key.GetValue("ImagePath") as string;
            string? appPath = null;
            string? appArgs = null;
            using (var parameters = key.OpenSubKey("Parameters"))
            {
                appPath = parameters?.GetValue("AppPath") as string;
                appArgs = parameters?.GetValue("AppArgs") as string;
            }

            foreach (var command in new[] { appArgs, imagePath, appPath })
            {
                var path = ExtractConfigPath(command);
                if (path != null) return path;
            }

            var executable = FirstExecutable(appPath) ?? FirstExecutable(imagePath);
            if (executable != null)
            {
                var dir = Path.GetDirectoryName(executable);
                if (!string.IsNullOrEmpty(dir)) return Path.Combine(dir, "cntlm.ini");
            }
        }
        catch
        {
            // 服务不存在或读取失败
        }

        return null;
    }

    public static bool IsRunning(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return false;

        var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) return false;
        try
        {
            var service = OpenServiceW(scm, serviceName.Trim(), ServiceQueryStatus);
            if (service == IntPtr.Zero) return false;
            try
            {
                return QueryServiceStatus(service, out var status) && status.CurrentState == ServiceRunning;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static (int ExitCode, string Output) RunSc(params string[] arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("sc")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);

            using var process = Process.Start(psi);
            if (process == null) return (-1, "");

            var outTask = process.StandardOutput.ReadToEndAsync();
            var errTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(15000))
            {
                try
                {
                    if (!process.HasExited) process.Kill(true);
                }
                catch
                {
                    // 忽略
                }
                Task.WhenAll(outTask, errTask).Wait(2000);
                var partialOut = outTask.IsCompletedSuccessfully ? outTask.Result : "";
                var partialErr = errTask.IsCompletedSuccessfully ? errTask.Result : "";
                return (-1, partialOut + partialErr);
            }

            Task.WhenAll(outTask, errTask).GetAwaiter().GetResult();
            return (process.ExitCode, outTask.Result + errTask.Result);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    internal static string? ExtractConfigPath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;

        try
        {
            var match = Regex.Match(command, "(?:^|\\s)-c\\s+(?:\"([^\"]+)\"|(\\S+))");
            if (!match.Success) return null;

            var path = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            return path.Length == 0 ? null : path;
        }
        catch
        {
            return null;
        }
    }

    private static string? FirstExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;

        try
        {
            var text = Environment.ExpandEnvironmentVariables(command.Trim());
            string token;
            if (text.StartsWith('"'))
            {
                var end = text.IndexOf('"', 1);
                token = end > 1 ? text[1..end] : text.Trim('"');
            }
            else
            {
                var space = text.IndexOf(' ');
                token = space > 0 ? text[..space] : text;
            }

            token = token.Trim().Trim('"');
            return token.Length == 0 ? null : token;
        }
        catch
        {
            return null;
        }
    }
}
