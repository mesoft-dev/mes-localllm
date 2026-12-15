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

    public static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>True for loopback, private-range addresses and names that only resolve locally.</summary>
    public static bool IsLocalNetworkUrl(string? value)
    {
        if (!IsHttpUrl(value))
        {
            return false;
        }

        var uri = new Uri(value!.Trim());
        if (uri.IsLoopback)
        {
            return true;
        }

        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address))
        {
            return IsPrivate(address);
        }

        // Single-label names are Docker services or LAN hosts.
        return !uri.Host.Contains('.') ||
               uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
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

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168) ||
               (bytes[0] == 169 && bytes[1] == 254);
    }
}
