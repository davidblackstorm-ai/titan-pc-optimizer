using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace VoltMachyne.Titan.Core.SystemInfo;

public sealed record NetworkAdapter(string Name, string Description, string Type, string Status, long SpeedBitsPerSec, string Mac, IReadOnlyList<string> IPv4, IReadOnlyList<string> IPv6, IReadOnlyList<string> Gateways, IReadOnlyList<string> Dns);

public interface INetworkInspector
{
    IReadOnlyList<NetworkAdapter> Adapters();

    /// <summary>Pings the default gateway only (no third-party hosts). Null when no gateway.</summary>
    Task<(string Gateway, long? RoundTripMs)?> PingGatewayAsync(CancellationToken cancellationToken);
}

/// <summary>Read-only network inventory using the portable .NET API.</summary>
public sealed class NetworkInspector : INetworkInspector
{
    public IReadOnlyList<NetworkAdapter> Adapters()
    {
        var list = new List<NetworkAdapter>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            IPInterfaceProperties? p = null;
            try
            {
                p = n.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
            }

            var uni = p?.UnicastAddresses.Select(a => a.Address).ToList() ?? [];
            list.Add(new NetworkAdapter(
                n.Name,
                n.Description,
                n.NetworkInterfaceType.ToString(),
                n.OperationalStatus.ToString(),
                SafeSpeed(n),
                FormatMac(n),
                uni.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList(),
                uni.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6).Select(a => a.ToString()).ToList(),
                p?.GatewayAddresses.Select(g => g.Address.ToString()).ToList() ?? [],
                p?.DnsAddresses.Select(d => d.ToString()).ToList() ?? []));
        }

        return list.OrderByDescending(a => a.Status == "Up").ThenBy(a => a.Name, StringComparer.CurrentCulture).ToList();
    }

    public async Task<(string Gateway, long? RoundTripMs)?> PingGatewayAsync(CancellationToken cancellationToken)
    {
        var gw = Adapters().Where(a => a.Status == "Up").SelectMany(a => a.Gateways).FirstOrDefault(g => g != "0.0.0.0" && !g.StartsWith("fe80", StringComparison.OrdinalIgnoreCase) && g != "::");
        if (gw is null)
        {
            return null;
        }

        using var ping = new Ping();
        try
        {
            var r = await ping.SendPingAsync(System.Net.IPAddress.Parse(gw), TimeSpan.FromSeconds(2), cancellationToken: cancellationToken).ConfigureAwait(false);
            return (gw, r.Status == IPStatus.Success ? r.RoundtripTime : null);
        }
        catch (PingException)
        {
            return (gw, null);
        }
    }

    private static long SafeSpeed(NetworkInterface n)
    {
        try
        {
            return n.Speed;
        }
        catch (PlatformNotSupportedException)
        {
            return -1;
        }
    }

    private static string FormatMac(NetworkInterface n)
    {
        var b = n.GetPhysicalAddress().GetAddressBytes();
        return b.Length == 0 ? string.Empty : string.Join(":", b.Select(x => x.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }
}
