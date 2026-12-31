using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Execution;

/// <summary>Raised when the current OS execution principal cannot be verified or is anonymous/guest.</summary>
public sealed class ExecutionPrincipalException : UnauthorizedAccessException
{
    public ExecutionPrincipalException(string message)
        : base(message)
    {
    }
}

public interface IExecutionPrincipalProvider
{
    /// <summary>Returns a fixed-length (32 lowercase hex) session-opaque principal identifier.</summary>
    string GetOpaquePrincipalId();
}

/// <summary>
/// Derives a per-server-session opaque principal ID (<c>HMAC-SHA256</c>, first 16 bytes = 32 lowercase hex chars)
/// from the verified OS process owner (Windows User SID or POSIX effective UID).
/// Consistent within the same server process; changes across server restarts due to the per-process random salt.
/// </summary>
public sealed class ExecutionPrincipalProvider : IExecutionPrincipalProvider
{
    public const int SaltBytes = 32;
    public const int OpaqueByteLength = 16;

    private readonly byte[] _salt;
    private readonly Func<string> _resolveMaterial;

    public ExecutionPrincipalProvider()
        : this(RandomNumberGenerator.GetBytes(SaltBytes), ResolveOsPrincipalMaterial)
    {
    }

    internal ExecutionPrincipalProvider(byte[] startupSalt, Func<string> resolveMaterial)
    {
        ArgumentNullException.ThrowIfNull(startupSalt);
        ArgumentNullException.ThrowIfNull(resolveMaterial);
        if (startupSalt.Length < 16)
        {
            throw new ArgumentException("Startup salt must be at least 16 bytes.", nameof(startupSalt));
        }

        _salt = startupSalt.ToArray();
        _resolveMaterial = resolveMaterial;
    }

    public string GetOpaquePrincipalId()
    {
        string material = _resolveMaterial();
        if (string.IsNullOrWhiteSpace(material))
        {
            throw new ExecutionPrincipalException("Verified execution principal is unavailable.");
        }

        byte[] tag = HMACSHA256.HashData(_salt, Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(tag.AsSpan(0, OpaqueByteLength)).ToLowerInvariant();
    }

    internal static string ResolveOsPrincipalMaterial()
    {
        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent(ifImpersonating: false);
            return ValidateWindowsIdentity(
                identity.IsAuthenticated,
                identity.IsAnonymous,
                identity.IsGuest,
                identity.User);
        }

        uint euid = UnixPrivateDirectoryValidator.GetEffectiveUserId();
        if (euid == uint.MaxValue)
        {
            throw new ExecutionPrincipalException("POSIX effective UID could not be resolved.");
        }

        return $"posix:{euid.ToString(CultureInfo.InvariantCulture)}";
    }

    internal static string ValidateWindowsIdentity(bool isAuthenticated, bool isAnonymous, bool isGuest, SecurityIdentifier? userSid)
    {
        if (!isAuthenticated || isAnonymous || isGuest || userSid is null)
        {
            throw new ExecutionPrincipalException("Execution requires an authenticated, non-anonymous, non-guest Windows principal.");
        }

        if (userSid.IsWellKnown(WellKnownSidType.AnonymousSid)
            || userSid.IsWellKnown(WellKnownSidType.WorldSid)
            || userSid.IsWellKnown(WellKnownSidType.BuiltinGuestsSid)
            || userSid.IsWellKnown(WellKnownSidType.AccountGuestSid)
            || userSid.IsWellKnown(WellKnownSidType.NullSid))
        {
            throw new ExecutionPrincipalException("Execution refuses anonymous, guest, or null Windows principals.");
        }

        return $"win:{userSid.Value}";
    }
}
