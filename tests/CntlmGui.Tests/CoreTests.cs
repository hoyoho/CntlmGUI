using System.Net;
using System.Net.Sockets;
using CntlmGUI;
using CntlmGUI.Models;
using CntlmGUI.Services;
using NUnit.Framework;

namespace CntlmGui.Tests;

[TestFixture]
public class CoreTests
{
    [Test]
    public void ConfigGenerator_SspiWithoutUsername_EmitsRealAuthAndSspi()
    {
        var s = new GuiSettings
        {
            UseProxy = true,
            ProxyList = "10.0.0.1:8080",
            UseSspi = true,
            SspiType = "negotiate",
            Auth = "NTLMv2",
            Flags = "0x06820000",
        };

        var cfg = CntlmConfigGenerator.Generate(s);

        Assert.That(cfg, Does.Contain("SSPI negotiate"));
        Assert.That(cfg, Does.Contain("Proxy 10.0.0.1:8080"));
        Assert.That(cfg, Does.Contain("Auth NTLMv2"));
        Assert.That(cfg, Does.Contain("Flags 0x06820000"));
        Assert.That(cfg, Does.Not.Contain("77B9081511704EE852F94227CF48A793"));
    }

    [Test]
    public void ConfigGenerator_MaskSecrets_HidesPlaintextPassword()
    {
        var s = new GuiSettings
        {
            UseProxy = true,
            ProxyList = "10.0.0.1:8080",
            Username = "alice",
            Password = "my\"secret\\pass",
        };

        var masked = CntlmConfigGenerator.Generate(s, maskSecrets: true);
        var unmasked = CntlmConfigGenerator.Generate(s, maskSecrets: false);

        Assert.That(masked, Does.Contain("Password \"******\""));
        Assert.That(masked, Does.Not.Contain("my"));
        Assert.That(unmasked, Does.Contain("Password \"my\\\"secret\\\\pass\""));
    }

    [Test]
    public void ConfigGenerator_GenerateForProxy_IncludesSspiAndHeadersWithoutUsername()
    {
        var s = new GuiSettings
        {
            UseProxy = true,
            UseSspi = true,
            SspiType = "NTLM",
            UseHeader = true,
            HeaderList = "User-Agent: CustomAgent",
            Flags = "02088207",
        };

        var cfg = CntlmConfigGenerator.GenerateForProxy(s, "proxy.corp:3128", 12345);

        Assert.That(cfg, Does.Contain("SSPI NTLM"));
        Assert.That(cfg, Does.Contain("Flags 0x02088207"));
        Assert.That(cfg, Does.Contain("Header User-Agent: CustomAgent"));
        Assert.That(cfg, Does.Contain("Proxy proxy.corp:3128"));
        Assert.That(cfg, Does.Contain("Listen 127.0.0.1:12345"));
        Assert.That(cfg, Does.Not.Contain("77B9081511704EE852F94227CF48A793"));
    }

    [Test]
    public void ConfigGenerator_Import_RoundTripsEscapedPasswordAndInlineComments()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cntlmgui-test-{Guid.NewGuid():N}.ini");
        try
        {
            File.WriteAllText(path, """
                # header comment
                Username   alice # inline comment
                Domain     CORP ; semicolon comment
                Password   "p@ss\"with\\hash#1" # trailing comment
                Listen     3128 # default port
                Proxy      10.1.2.3:8080
                NoProxy    localhost, 127.0.0.*
                SSPI       NTLM
                """);

            var imported = CntlmConfigGenerator.Import(path);

            Assert.That(imported.Username, Is.EqualTo("alice"));
            Assert.That(imported.Domain, Is.EqualTo("CORP"));
            Assert.That(imported.Password, Is.EqualTo("p@ss\"with\\hash#1"));
            Assert.That(imported.Listen, Is.EqualTo("3128"));
            Assert.That(imported.UseProxy, Is.True);
            Assert.That(imported.ProxyList, Is.EqualTo("10.1.2.3:8080"));
            Assert.That(imported.NoProxyList, Is.EqualTo("localhost, 127.0.0.*"));
            Assert.That(imported.UseSspi, Is.True);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    public void GuiSettings_ListenParsingAndCloneIsolation()
    {
        Assert.That(GuiSettings.ParseListen("0.0.0.0:3128"), Is.EqualTo(("127.0.0.1", 3128)));
        Assert.That(GuiSettings.ParseListen("3128"), Is.EqualTo(("127.0.0.1", 3128)));
        Assert.That(GuiSettings.SplitListen("0.0.0.0:3128"), Is.EqualTo(("0.0.0.0", "3128")));
        Assert.That(GuiSettings.ParseListenEndpoint("0.0.0.0:3128"), Is.EqualTo(("0.0.0.0", 3128, true)));
        Assert.That(GuiSettings.ParseListenEndpoint("127.0.0.1:8080"), Is.EqualTo(("127.0.0.1", 8080, false)));

        var orig = new GuiSettings
        {
            Username = "bob",
            Password = "secret",
            ProxyList = "1.1.1.1:8080",
            LastBench = new List<ProxyBench> { new() { Line = "1.1.1.1:8080", TcpMs = 10, RelayMs = 20 } },
        };

        var clone = orig.Clone();
        clone.Username = "changed";
        clone.Password = "other";
        clone.LastBench[0].TcpMs = 999;

        Assert.That(orig.Username, Is.EqualTo("bob"));
        Assert.That(orig.Password, Is.EqualTo("secret"));
        Assert.That(orig.LastBench[0].TcpMs, Is.EqualTo(10));

        orig.CopyFrom(clone);
        Assert.That(orig.Username, Is.EqualTo("changed"));
        Assert.That(orig.Password, Is.EqualTo("other"));
        Assert.That(orig.LastBench[0].TcpMs, Is.EqualTo(999));
    }

    [Test]
    public void TextLines_SplitJoinAndTryParseProxy()
    {
        var parts = TextLines.Split(" a \r\n\r\n b \n c ");
        Assert.That(parts, Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(TextLines.JoinComma(" a \n b "), Is.EqualTo("a, b"));

        Assert.That(TextLines.TryParseProxy("user:pass@[::1]:8080", out var h1, out var p1), Is.True);
        Assert.That((h1, p1), Is.EqualTo(("::1", 8080)));

        Assert.That(TextLines.TryParseProxy("proxy.example.com:3128", out var h2, out var p2), Is.True);
        Assert.That((h2, p2), Is.EqualTo(("proxy.example.com", 3128)));

        Assert.That(TextLines.IsValidProxy("badformat"), Is.False);
        Assert.That(TextLines.IsValidProxy("127.0.0.1:99999"), Is.False);
        Assert.That(TextLines.IsValidProxy(":8080"), Is.False);
    }

    [Test]
    public void ProxySpeedTest_SortProxies_FollowsPriorityOrder()
    {
        var proxies = new[] { "down:80", "slow-relay:80", "fast-speed:80", "slow-speed:80", "relay-only:80" };
        var results = new[]
        {
            new ProxyBench { Line = "down:80", TcpMs = -1, RelayMs = -1 },
            new ProxyBench { Line = "slow-relay:80", TcpMs = 5, RelayMs = 300 },
            new ProxyBench { Line = "relay-only:80", TcpMs = 10, RelayMs = 100 },
            new ProxyBench { Line = "slow-speed:80", TcpMs = 15, RelayMs = 120, SpeedBps = 500_000, SpeedOk = true },
            new ProxyBench { Line = "fast-speed:80", TcpMs = 25, RelayMs = 150, SpeedBps = 2_000_000, SpeedOk = true },
        };

        var ordered = ProxySpeedTest.SortProxies(proxies, results);
        Assert.That(ordered, Is.EqualTo(new[]
        {
            "fast-speed:80",
            "slow-speed:80",
            "relay-only:80",
            "slow-relay:80",
            "down:80",
        }));
    }

    [Test]
    public void CntlmService_ExtractConfigPath_HandlesQuotedAndUnquotedPaths()
    {
        Assert.That(
            CntlmService.ExtractConfigPath(@"""C:\Program Files\Cntlm\cntlm.exe"" -c ""C:\My Config\cntlm.ini"" -f"),
            Is.EqualTo(@"C:\My Config\cntlm.ini"));
        Assert.That(
            CntlmService.ExtractConfigPath(@"cntlm.exe -f -c C:\cntlm\cntlm.ini"),
            Is.EqualTo(@"C:\cntlm\cntlm.ini"));
        Assert.That(CntlmService.ExtractConfigPath(@"cntlm.exe -f"), Is.Null);
    }

    [Test]
    public void NativeNet_DecodePortAndMatchesTarget()
    {
        // 8080 = 0x1F90 -> network order low 16 bits in little-endian DWORD: 0x901F
        Assert.That(NativeNet.DecodePort(0x901F), Is.EqualTo(8080));
        // 3128 = 0x0C38 -> 0x380C
        Assert.That(NativeNet.DecodePort(0x380C), Is.EqualTo(3128));
        // 443 = 0x01BB -> 0xBB01
        Assert.That(NativeNet.DecodePort(0xBB01), Is.EqualTo(443));
        // 65535 = 0xFFFF -> 0xFFFF
        Assert.That(NativeNet.DecodePort(0xFFFF), Is.EqualTo(65535));

        var loopback = IPAddress.Loopback;
        Assert.That(NativeNet.MatchesTarget(loopback, false, loopback, out var exact1), Is.True);
        Assert.That(exact1, Is.True);

        Assert.That(NativeNet.MatchesTarget(IPAddress.Any, false, loopback, out var exact2), Is.True);
        Assert.That(exact2, Is.False);

        Assert.That(NativeNet.MatchesTarget(loopback.MapToIPv6(), false, loopback, out var exact3), Is.True);
        Assert.That(exact3, Is.True);

        Assert.That(NativeNet.MatchesTarget(IPAddress.Parse("10.0.0.2"), true, null, out var exact4), Is.True);
        Assert.That(exact4, Is.True);

        Assert.That(NativeNet.MatchesTarget(IPAddress.Parse("10.0.0.2"), false, loopback, out _), Is.False);
    }

    [Test]
    public void NativeNet_IsPortListening_DetectsAndReleasesEphemeralListener()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        try
        {
            Assert.That(NativeNet.IsPortListening("127.0.0.1", port, out var pid), Is.True);
            if (pid.HasValue)
            {
                Assert.That(pid.Value, Is.EqualTo(Environment.ProcessId));
            }
        }
        finally
        {
            listener.Stop();
        }

        Assert.That(NativeNet.IsPortListening("127.0.0.1", port, out var afterPid), Is.False);
        Assert.That(afterPid, Is.Null);
    }

    [Test]
    public void NativeNet_FindListeningPid_HandlesRestrictedOrDesktopEnvironment()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        try
        {
            if (NativeNet.TryFindListeningPid("127.0.0.1", port, out var pid))
            {
                Assert.That(pid, Is.EqualTo(Environment.ProcessId));
            }
            else
            {
                Assert.That(NativeNet.FindListeningPid("127.0.0.1", port), Is.Null);
            }
        }
        finally
        {
            listener.Stop();
        }
    }
}
