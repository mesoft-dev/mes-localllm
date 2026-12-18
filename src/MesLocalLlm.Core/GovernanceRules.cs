using System.Net;
using System.Net.Sockets;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core;

/// <summary>Data-egress and input rules shared by the API and the agent workflow.</summary>
public static class GovernanceRules
{
    /// <summary>An upload may tighten the configured default policy, never loosen it.</summary>
    public static DataEgressPolicy EffectivePolicy(DataEgressPolicy defaultPolicy, DataEgressPolicy? requested) =>
        requested is { } value && value < defaultPolicy ? value : defaultPolicy;

    private static readonly string[] MetadataHostnames =
    [
        "metadata.google.internal",
        "metadata.goog",
        "metadata.azure.internal",
        "instance-data.ec2.internal",
        "instance-data"
    ];

    public static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>True for well-known cloud instance metadata hostnames.</summary>
    public static bool IsMetadataHostname(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = NormalizeHost(host);
        if (normalized.Length == 0)
        {
            return false;
        }

        foreach (var metadataHost in MetadataHostnames)
        {
            if (normalized.Equals(metadataHost, StringComparison.OrdinalIgnoreCase) ||
                normalized.EndsWith("." + metadataHost, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True if the host matches an entry in the configured allowlist.</summary>
    public static bool IsHostInAllowlist(string? host, IReadOnlyCollection<string>? allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(host) || allowedHosts is null || allowedHosts.Count == 0)
        {
            return false;
        }

        var normalizedHost = NormalizeHost(host);
        if (normalizedHost.Length == 0)
        {
            return false;
        }

        foreach (var entry in allowedHosts)
        {
            var normalizedEntry = NormalizeHost(entry);
            if (normalizedEntry.Length == 0)
            {
                continue;
            }

            if (normalizedHost.Equals(normalizedEntry, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True for loopback, private-range addresses and names that only resolve locally.</summary>
    public static bool IsLocalNetworkUrl(string? value)
    {
        if (!IsHttpUrl(value))
        {
            return false;
        }

        var uri = new Uri(value!.Trim());
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = NormalizeHost(uri.IdnHost);
        if (host.Length == 0 || IsMetadataHostname(host))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var address))
        {
            return IsAllowedLocalAddress(address);
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Single-label names are Docker services or LAN hosts.
        return !host.Contains('.') ||
               host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True for HTTPS frontier endpoints targeting public hosts (or explicitly allowlisted hosts),
    /// rejecting plaintext HTTP, embedded credentials, loopback, private, link-local, and cloud metadata targets.
    /// </summary>
    public static bool IsAllowedFrontierUrl(string? value, IReadOnlyCollection<string>? allowedHosts = null)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = NormalizeHost(uri.IdnHost);
        if (host.Length == 0 || IsMetadataHostname(host))
        {
            return false;
        }

        var hasAllowlist = allowedHosts is { Count: > 0 };
        if (hasAllowlist && !IsHostInAllowlist(host, allowedHosts))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var address))
        {
            return IsAllowedFrontierAddress(address, allowPrivateProxy: hasAllowlist);
        }

        if (hasAllowlist)
        {
            // Explicitly allowlisted hostnames (e.g. an enterprise private HTTPS proxy) are permitted
            // at the URL layer; connection-time IP validation still blocks link-local, loopback, and metadata IPs.
            return !host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
                   !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        }

        if (uri.IsLoopback ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            !host.Contains('.') ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    /// <summary>True for loopback and RFC1918 / IPv6 unique-local addresses, excluding link-local, unspecified, and multicast.</summary>
    public static bool IsAllowedLocalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal)
            {
                return false;
            }

            return address.IsIPv6UniqueLocal;
        }

        var bytes = address.GetAddressBytes();
        if (bytes[0] == 0 || (bytes[0] == 169 && bytes[1] == 254) || (bytes[0] & 0xF0) == 224)
        {
            return false;
        }

        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168);
    }

    /// <summary>True only for globally routable public unicast IPv4/IPv6 addresses.</summary>
    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) ||
            address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal ||
                address.IsIPv6Multicast ||
                address.IsIPv6SiteLocal ||
                address.IsIPv6UniqueLocal ||
                address.IsIPv6Teredo)
            {
                return false;
            }

            var v6 = address.GetAddressBytes();
            // Global unicast range 2000::/3, excluding 2001:db8::/32 documentation prefix.
            var isGlobalUnicast = (v6[0] & 0xE0) == 0x20;
            var isDocumentation = v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x0D && v6[3] == 0xB8;
            return isGlobalUnicast && !isDocumentation;
        }

        var bytes = address.GetAddressBytes();
        if (bytes[0] == 0 ||                                                // 0.0.0.0/8 Unspecified
            bytes[0] == 10 ||                                               // 10.0.0.0/8 RFC1918
            (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) ||            // 100.64.0.0/10 Shared/CGNAT
            bytes[0] == 127 ||                                              // 127.0.0.0/8 Loopback
            (bytes[0] == 169 && bytes[1] == 254) ||                         // 169.254.0.0/16 Link-local / IMDS
            (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||             // 172.16.0.0/12 RFC1918
            (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0) ||          // 192.0.0.0/24 IETF protocol
            (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 2) ||          // 192.0.2.0/24 TEST-NET-1
            (bytes[0] == 192 && bytes[1] == 168) ||                         // 192.168.0.0/16 RFC1918
            (bytes[0] == 198 && bytes[1] is 18 or 19) ||                    // 198.18.0.0/15 Benchmarking
            (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) ||       // 198.51.100.0/24 TEST-NET-2
            (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113) ||        // 203.0.113.0/24 TEST-NET-3
            bytes[0] >= 224)                                                // 224.0.0.0/4 Multicast & 240.0.0.0/4 Reserved/Broadcast
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// True if the resolved IP is permitted for Frontier LLM egress.
    /// Allows only public IPs by default; when allowPrivateProxy is true (operator allowlist),
    /// also permits RFC1918 / IPv6 unique-local addresses while still blocking link-local, loopback, unspecified, and multicast.
    /// </summary>
    public static bool IsAllowedFrontierAddress(IPAddress address, bool allowPrivateProxy = false)
    {
        if (IsPublicAddress(address))
        {
            return true;
        }

        if (!allowPrivateProxy)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        return IsAllowedLocalAddress(address);
    }

    public static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];

    /// <summary>Shortens a file name to the column size while keeping its extension.</summary>
    public static string TruncateFileName(string fileName, int maxLength)
    {
        if (fileName.Length <= maxLength)
        {
            return fileName;
        }

        var extension = Path.GetExtension(fileName);
        // An "extension" that leaves no room for the name is not worth keeping: cut the whole name.
        return extension.Length >= maxLength / 2
            ? fileName[..maxLength]
            : fileName[..(maxLength - extension.Length)] + extension;
    }

    private static string NormalizeHost(string? host) =>
        string.IsNullOrWhiteSpace(host)
            ? string.Empty
            : host.Trim().Trim('[', ']').TrimEnd('.');
}
