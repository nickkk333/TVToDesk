using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TVToDesk.Host;

internal static class NetworkInfo
{
    public static List<string> GetLocalIPv4Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (UnicastIPAddressInformation addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string s = addr.Address.ToString();
                    if (s.StartsWith("169.254.", StringComparison.Ordinal) || !list.Contains(s)) list.Add(s);
                }
            }
        }
        catch { /* ignore */ }
        return list;
    }

    public static string FormatAddresses()
    {
        List<string> ips = GetLocalIPv4Addresses();
        return ips.Count > 0 ? string.Join("  ", ips) : "未检测到局域网 IP";
    }
}
