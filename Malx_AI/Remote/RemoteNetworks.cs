using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Malx_AI.Remote;

/// <summary>One private address of this computer, with the network's name for the list to choose from.</summary>
internal sealed record RemoteNetwork(IPAddress Address, string Name, bool Likely)
{
    public override string ToString() => $"{Name} ({Address})";
}

/// <summary>Which addresses the remote control may use: only those of private networks, never a public one and never all at once.</summary>
internal static class RemoteNetworks
{
    /// <summary>This computer's private addresses, the one a phone in the house most likely reaches first.</summary>
    public static IReadOnlyList<RemoteNetwork> Find()
    {
        var found = new List<(RemoteNetwork Network, int Rank)>();
        foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                IPInterfaceProperties properties = card.GetIPProperties();
                bool leadsOut = properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any));
                foreach (UnicastIPAddressInformation address in properties.UnicastAddresses)
                    if (IsPrivate(address.Address) && !IPAddress.IsLoopback(address.Address))
                        found.Add((new RemoteNetwork(address.Address, card.Name, false), Rank(card.NetworkInterfaceType, card.Name + " " + card.Description, leadsOut)));
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
            {
                // A card that goes away while it is read is not offered.
            }
        }
        return found.OrderBy(item => item.Rank).Select(item => item.Network with { Likely = item.Rank < 10 }).ToList();
    }

    /// <summary>Lower is better. Below 10: a real network with a way out, where a phone can be too.</summary>
    internal static int Rank(NetworkInterfaceType type, string name, bool leadsOut)
    {
        string[] made = ["virtual", "vethernet", "hyper-v", "wsl", "docker", "vmware", "virtualbox", "vboxnet", "virbr", "br-", "veth", "vpn", "wireguard", "tailscale", "zerotier", "tap", "tun", "utun", "bridge", "podman"];
        int rank = type switch { NetworkInterfaceType.Wireless80211 => 0, NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => 1, _ => 5 };
        if (!leadsOut)
            rank += 20;
        if (made.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            rank += 40;
        return rank;
    }

    /// <summary>10/8, 172.16/12, 192.168/16, 100.64/10 (the addresses of a VPN such as Tailscale), and this computer itself.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        byte[] part = address.GetAddressBytes();
        return part[0] == 10 || part[0] == 127 || part[0] == 172 && part[1] is >= 16 and <= 31 || part[0] == 192 && part[1] == 168 || part[0] == 100 && part[1] is >= 64 and <= 127;
    }
}
