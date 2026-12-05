using System.Security.Cryptography;

namespace AICutPro.Core;

public enum OfflineActivationCacheStatus
{
    Stored, Verified, Missing, Existing, Rejected, StorageError, UnsupportedPlatform, RenewalMismatch
}

/// <summary>Claims are exposed only by reading and successfully revalidating the cache.</summary>
public sealed record OfflineActivationCacheResult(OfflineActivationCacheStatus Status,
    OfflineActivationStatus? Verification = null, OfflineActivationClaims? Claims = null);

/// <summary>Engineering-only initial cache. Not used by Preview as a license or as permission to operate equipment.</summary>
public sealed class WindowsOfflineActivationCache
{
    private const int MaxProtectedBytes = 65_536;
    private static readonly byte[] Entropy = "AI-CutPro:protected-activation-cache:v1"u8.ToArray();
    private readonly OfflineActivationVerifier _verifier;
    private readonly string _path;

    /// <remarks>Use a dedicated directory in the Windows user's profile with appropriate permissions.</remarks>
    public WindowsOfflineActivationCache(string path, OfflineActivationVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        _path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(_path), ".dat", StringComparison.OrdinalIgnoreCase) ||
            _path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Для кэша нужен отдельный локальный файл .dat.", nameof(path));
        _verifier = verifier;
    }

    /// <summary>Verify the signed response before publishing. Does not replace or renew an existing cache.</summary>
    public OfflineActivationCacheResult SaveNew(ReadOnlyMemory<byte> response, Guid installation, DateTimeOffset utcNow)
    {
        if (!OperatingSystem.IsWindows()) return new(OfflineActivationCacheStatus.UnsupportedPlatform);
        if (response.Length is < 1 or > OfflineActivationVerifier.MaxEnvelopeBytes)
            return new(OfflineActivationCacheStatus.Rejected, OfflineActivationStatus.InvalidDocument);
        byte[] snapshot = response.ToArray();
        try
        {
            var checkedResponse = _verifier.Verify(snapshot, installation, utcNow);
            if (checkedResponse.Status != OfflineActivationStatus.Valid)
                return new(OfflineActivationCacheStatus.Rejected, checkedResponse.Status);
            if (File.Exists(_path) || Directory.Exists(_path))
                return new(OfflineActivationCacheStatus.Existing);
            var protectedBytes = ProtectedData.Protect(snapshot, Entropy, DataProtectionScope.CurrentUser);
            if (protectedBytes.Length is < 1 or > MaxProtectedBytes)
                return new(OfflineActivationCacheStatus.StorageError);
            LocalAtomicFile.PublishNew(_path, protectedBytes);
            return new(OfflineActivationCacheStatus.Stored);
        }
        catch (IOException) when (File.Exists(_path) || Directory.Exists(_path))
        {
            return new(OfflineActivationCacheStatus.Existing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return new(OfflineActivationCacheStatus.StorageError);
        }
        finally { CryptographicOperations.ZeroMemory(snapshot); }
    }

    /// <summary>
    /// Stage a signed renewal in a separate new file; does not promote or replace the active cache.
    /// The caller must explicitly request staging and choose a destination.
    /// </summary>
    public OfflineActivationCacheResult StageRenewal(string destination, ReadOnlyMemory<byte> response,
        Guid installation, DateTimeOffset utcNow)
    {
        if (!OperatingSystem.IsWindows()) return new(OfflineActivationCacheStatus.UnsupportedPlatform);
        if (response.Length is < 1 or > OfflineActivationVerifier.MaxEnvelopeBytes)
            return new(OfflineActivationCacheStatus.Rejected, OfflineActivationStatus.InvalidDocument);
        byte[] snapshot = response.ToArray();
        try
        {
            var next = _verifier.Verify(snapshot, installation, utcNow);
            if (next.Claims is not { } renewed)
                return new(OfflineActivationCacheStatus.Rejected, next.Status);
            var baseline = ReadCore(installation, utcNow, renewalBaseline: true);
            if (baseline.Claims is not { } previous)
                return new(baseline.Status, baseline.Verification);
            if (renewed.LicenseId != previous.LicenseId || renewed.Tier != previous.Tier ||
                renewed.MachineSlots != previous.MachineSlots || !renewed.Features.ToHashSet().SetEquals(previous.Features) ||
                renewed.ValidFromUtc < previous.ValidFromUtc || renewed.ExpiresAtUtc <= previous.ExpiresAtUtc)
                return new(OfflineActivationCacheStatus.RenewalMismatch);
            return new WindowsOfflineActivationCache(destination, _verifier).SaveNew(snapshot, installation, utcNow);
        }
        finally { CryptographicOperations.ZeroMemory(snapshot); }
    }

    /// <summary>Recheck the signature, product, installation and validity window on every read.</summary>
    public OfflineActivationCacheResult Read(Guid installation, DateTimeOffset utcNow) =>
        ReadCore(installation, utcNow, renewalBaseline: false);

    private OfflineActivationCacheResult ReadCore(Guid installation, DateTimeOffset utcNow, bool renewalBaseline)
    {
        if (!OperatingSystem.IsWindows()) return new(OfflineActivationCacheStatus.UnsupportedPlatform);
        byte[]? response = null;
        try
        {
            var attributes = File.GetAttributes(_path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return new(OfflineActivationCacheStatus.StorageError);
            var protectedBytes = ActivationLocalFile.ReadBounded(_path, MaxProtectedBytes);
            response = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            var checkedResponse = renewalBaseline
                ? _verifier.VerifyRenewalBaseline(response, installation, utcNow)
                : _verifier.Verify(response, installation, utcNow);
            return checkedResponse.Status == OfflineActivationStatus.Valid
                ? new(OfflineActivationCacheStatus.Verified, checkedResponse.Status, checkedResponse.Claims)
                : new(OfflineActivationCacheStatus.Rejected, checkedResponse.Status);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(OfflineActivationCacheStatus.Missing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or FormatException)
        {
            return new(OfflineActivationCacheStatus.StorageError);
        }
        finally { if (response is not null) CryptographicOperations.ZeroMemory(response); }
    }
}
