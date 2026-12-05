using System.Net.NetworkInformation;
using System.Security.Principal;
using Honest.AppRouter.Infrastructure;

namespace Honest.AppRouter.Security;

/// <summary>Снимок состояния системы безопасности и сети (только чтение).</summary>
public sealed class SecurityEnvironment
{
    public bool IsElevated { get; init; }

    public string UserName { get; init; } = string.Empty;

    public bool DpapiAvailable { get; init; }

    public bool WinDivertPresent { get; init; }

    public bool ProxyBridgeInstalled { get; init; }

    public bool FirewallEnabled { get; init; }

    public string FirewallSummary { get; init; } = "неизвестно";

    public bool Ipv6Enabled { get; init; }

    public bool DnsOverHttpsEnabled { get; init; }

    public List<string> DnsServers { get; } = new();

    public List<string> Ipv6DnsServers { get; } = new();

    public List<string> OtherVpnClients { get; } = new();

    public string WindowsVersion { get; init; } = string.Empty;

    public static SecurityEnvironment Capture(string? proxyBridgeCliPath)
    {
        var dnsServers = new List<string>();
        var ipv6Dns = new List<string>();
        var ipv6Enabled = false;

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var properties = nic.GetIPProperties();

                foreach (var address in properties.DnsAddresses)
                {
                    var text = address.ToString();
                    if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                    {
                        if (!ipv6Dns.Contains(text)) ipv6Dns.Add(text);
                    }
                    else if (!dnsServers.Contains(text))
                    {
                        dnsServers.Add(text);
                    }
                }

                if (properties.UnicastAddresses.Any(a =>
                        a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 &&
                        !a.Address.IsIPv6LinkLocal))
                {
                    ipv6Enabled = true;
                }
            }
        }
        catch
        {
            // сеть может быть недоступна
        }

        var (firewallEnabled, firewallSummary) = ReadFirewallState();

        return new SecurityEnvironment
        {
            IsElevated = IsElevatedNow(),
            UserName = WindowsIdentity.GetCurrent().Name,
            DpapiAvailable = OperatingSystem.IsWindows(),
            WinDivertPresent = proxyBridgeCliPath != null &&
                               ProxyBridge.ProxyBridgeLocator.HasWinDivert(proxyBridgeCliPath),
            ProxyBridgeInstalled = ProxyBridge.ProxyBridgeLocator.InstalledDirectory != null,
            FirewallEnabled = firewallEnabled,
            FirewallSummary = firewallSummary,
            Ipv6Enabled = ipv6Enabled,
            DnsOverHttpsEnabled = ReadDohState(),
            WindowsVersion = Environment.OSVersion.VersionString
        };
    }

    public static bool IsElevatedNow()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static (bool Enabled, string Summary) ReadFirewallState()
    {
        try
        {
            var result = ProcessRunner
                .RunAsync("netsh.exe", new[] { "advfirewall", "show", "allprofiles", "state" }, 6000)
                .GetAwaiter().GetResult();

            if (!result.Success)
            {
                return (false, "не удалось прочитать (нужны права администратора)");
            }

            var lines = result.StandardOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .ToList();

            var states = lines.Where(l => l.StartsWith("State", StringComparison.OrdinalIgnoreCase)).ToList();
            var enabled = states.Count > 0 && states.All(s => s.Contains("ON", StringComparison.OrdinalIgnoreCase));
            return (enabled, states.Count == 0 ? "неизвестно" : string.Join(" / ", states));
        }
        catch
        {
            return (false, "неизвестно");
        }
    }

    private static bool ReadDohState()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters");
            var value = key?.GetValue("EnableAutoDoh");
            return value is int i && i > 0;
        }
        catch
        {
            return false;
        }
    }
}
