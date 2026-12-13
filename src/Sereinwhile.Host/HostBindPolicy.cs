using System.Net;

namespace Sereinwhile.Host;

/// <summary>
/// Resolves the Kestrel bind address under the local-only security boundary.
/// Loopback addresses are allowed by default. The unspecified addresses
/// <c>0.0.0.0</c> and <c>::</c> are allowed only when the explicit container
/// opt-in is enabled, because a container must accept traffic from the Docker
/// port publisher. Any other non-loopback address is rejected even with the
/// opt-in. The default remains fail-closed.
/// </summary>
public static class HostBindPolicy
{
    public const string ContainerOptInVariable = "SEREINWHILE_ALLOW_CONTAINER_BIND";
    public const string DefaultBindAddress = "127.0.0.1";

    public static string Resolve(string? requested, bool allowContainerBind, bool allowRemote = false)
    {
        string value = string.IsNullOrWhiteSpace(requested)
            ? DefaultBindAddress
            : requested.Trim();

        if (IsLoopback(value))
        {
            return value;
        }

        if (!IPAddress.TryParse(value, out IPAddress? address))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_BIND_ADDRESS must be a loopback address or an IP address.");
        }

        if (allowRemote)
        {
            return value;
        }

        if (!allowContainerBind)
        {
            throw new InvalidOperationException(
                "Sereinwhile is local-only. SEREINWHILE_BIND_ADDRESS must be a loopback address. "
                + "Set SEREINWHILE_ALLOW_CONTAINER_BIND=1 only inside a container whose published port is bound to a loopback host interface.");
        }

        if (!IsWildcard(address))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_ALLOW_CONTAINER_BIND permits only the unspecified container bind addresses 0.0.0.0 or ::. "
                + "A specific non-loopback address is not supported.");
        }

        return value;
    }

    public static bool IsLoopback(string value)
    {
        if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(value, out IPAddress? address) && IPAddress.IsLoopback(address);
    }

    public static bool IsWildcard(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
    }
}
