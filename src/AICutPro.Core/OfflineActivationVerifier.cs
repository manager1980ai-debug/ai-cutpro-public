using System.Security.Cryptography;
using System.Text.Json;

namespace AICutPro.Core;

public enum OfflineActivationStatus
{
    Valid, InvalidDocument, UnknownKey, InvalidSignature, WrongInstallation, NotYetValid, Expired
}

public enum ActivationTier { Basic, Workshop, Factory }

public enum ActivationFeature
{
    Cad, Import, Nesting, Simulation, Controller, JobExport, Voice, ExternalAi
}

/// <summary>Verified entitlement claims. These are not controller permissions or safety checks.</summary>
public sealed record OfflineActivationClaims(Guid LicenseId, Guid InstallationId, ActivationTier Tier,
    int MachineSlots, DateTimeOffset ValidFromUtc, DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<ActivationFeature> Features, string KeyId);

public sealed record OfflineActivationResult(OfflineActivationStatus Status, OfflineActivationClaims? Claims);

/// <summary>
/// Bounded offline verification: only configured public keys are trusted.
/// Does not access the network, read hardware IDs, persist authorization or operate equipment.
/// </summary>
public sealed class OfflineActivationVerifier
{
    public const int MaxEnvelopeBytes = 16_384;
    private const int MaxPayloadBytes = 8_192;
    private const string ProductId = "AI-CutPro";
    private const string Algorithm = "ES256";
    private const string P256Oid = "1.2.840.10045.3.1.7";
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 5 };
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);

    public OfflineActivationVerifier(IReadOnlyDictionary<string, byte[]> trustedPublicKeys)
    {
        ArgumentNullException.ThrowIfNull(trustedPublicKeys);
        if (trustedPublicKeys.Count > 16)
            throw new ArgumentException("At most 16 activation keys may be trusted.", nameof(trustedPublicKeys));
        foreach (var (id, der) in trustedPublicKeys)
        {
            if (!IsKeyId(id) || der is not { Length: > 0 and <= 256 })
                throw new ArgumentException("Invalid activation key configuration.", nameof(trustedPublicKeys));
            var snapshot = der.ToArray();
            using var key = ECDsa.Create();
            ImportKey(key, snapshot);
            _keys.Add(id, snapshot);
        }
    }

    public OfflineActivationResult Verify(ReadOnlyMemory<byte> envelope, Guid installationId, DateTimeOffset utcNow) =>
        VerifyCore(envelope, installationId, utcNow, allowExpiredBaseline: false);

    // Not an entitlement check. A cryptographically valid expired response can
    // identify the previous license for renewal, but never activate features.
    internal OfflineActivationResult VerifyRenewalBaseline(ReadOnlyMemory<byte> envelope, Guid installationId,
        DateTimeOffset utcNow) => VerifyCore(envelope, installationId, utcNow, allowExpiredBaseline: true);

    private OfflineActivationResult VerifyCore(ReadOnlyMemory<byte> envelope, Guid installationId,
        DateTimeOffset utcNow, bool allowExpiredBaseline)
    {
        static OfflineActivationResult Reject(OfflineActivationStatus reason) => new(reason, null);
        if (installationId == Guid.Empty || envelope.Length is < 1 or > MaxEnvelopeBytes)
            return Reject(OfflineActivationStatus.InvalidDocument);
        try
        {
            using var outer = JsonDocument.Parse(envelope, JsonOptions);
            var wrapper = outer.RootElement;
            RequireExactFields(wrapper, "payload", "signature");
            var payload = RequireCanonicalBase64(wrapper.GetProperty("payload"), MaxPayloadBytes);
            var signature = RequireCanonicalBase64(wrapper.GetProperty("signature"), 64);
            if (signature.Length != 64) return Reject(OfflineActivationStatus.InvalidDocument);

            using var decoded = JsonDocument.Parse(payload, JsonOptions);
            var body = decoded.RootElement;
            RequireExactFields(body, "product", "schema", "algorithm", "keyId", "licenseId",
                "installationId", "tier", "machineSlots", "validFromUtc", "expiresAtUtc", "features");
            if (body.GetProperty("product").GetString() != ProductId ||
                body.GetProperty("schema").GetInt32() != 1 ||
                body.GetProperty("algorithm").GetString() != Algorithm)
                return Reject(OfflineActivationStatus.InvalidDocument);
            var keyId = body.GetProperty("keyId").GetString();
            if (!IsKeyId(keyId)) return Reject(OfflineActivationStatus.InvalidDocument);
            if (!_keys.TryGetValue(keyId!, out var der)) return Reject(OfflineActivationStatus.UnknownKey);
            using var key = ECDsa.Create();
            ImportKey(key, der);
            if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return Reject(OfflineActivationStatus.InvalidSignature);

            var license = ReadId(body.GetProperty("licenseId"));
            var installation = ReadId(body.GetProperty("installationId"));
            var (tier, expectedSlots) = body.GetProperty("tier").GetString() switch
            {
                "Basic" => (ActivationTier.Basic, 1),
                "Workshop" => (ActivationTier.Workshop, 5),
                "Factory" => (ActivationTier.Factory, 50),
                _ => throw new FormatException("Unknown activation tier.")
            };
            var slots = body.GetProperty("machineSlots").GetInt32();
            var issuedFor = DateTimeOffset.FromUnixTimeSeconds(body.GetProperty("validFromUtc").GetInt64());
            var expiry = DateTimeOffset.FromUnixTimeSeconds(body.GetProperty("expiresAtUtc").GetInt64());
            if (slots != expectedSlots || expiry <= issuedFor || expiry - issuedFor > TimeSpan.FromDays(366))
                return Reject(OfflineActivationStatus.InvalidDocument);
            var features = ReadFeatures(body.GetProperty("features"));
            if (installation != installationId) return Reject(OfflineActivationStatus.WrongInstallation);
            if (utcNow < issuedFor) return Reject(OfflineActivationStatus.NotYetValid);
            if (!allowExpiredBaseline && utcNow >= expiry) return Reject(OfflineActivationStatus.Expired);
            return new(OfflineActivationStatus.Valid,
                new(license, installation, tier, slots, issuedFor, expiry, features, keyId!));
        }
        catch (CryptographicException) { return Reject(OfflineActivationStatus.InvalidSignature); }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
        {
            return Reject(OfflineActivationStatus.InvalidDocument);
        }
    }

    private static void ImportKey(ECDsa key, byte[] der)
    {
        key.ImportSubjectPublicKeyInfo(der, out var consumed);
        if (consumed != der.Length || key.KeySize != 256 || key.ExportParameters(false).Curve.Oid.Value != P256Oid)
            throw new CryptographicException("Only a complete P-256 public key is supported.");
    }

    private static bool IsKeyId(string? id) => id is { Length: > 0 and <= 32 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static Guid ReadId(JsonElement field)
    {
        var str = field.GetString();
        if (!Guid.TryParseExact(str, "D", out var value) || value == Guid.Empty || value.ToString("D") != str)
            throw new FormatException("Invalid activation identifier.");
        return value;
    }

    private static byte[] RequireCanonicalBase64(JsonElement field, int maximum)
    {
        var str = field.GetString();
        if (str is null || str.Length == 0 || str.Length > ((maximum + 2) / 3) * 4)
            throw new FormatException("Invalid base64 length.");
        var bytes = Convert.FromBase64String(str);
        if (bytes.Length == 0 || bytes.Length > maximum || Convert.ToBase64String(bytes) != str)
            throw new FormatException("Invalid base64 value.");
        return bytes;
    }

    private static void RequireExactFields(JsonElement obj, params string[] exact)
    {
        if (obj.ValueKind != JsonValueKind.Object)
            throw new FormatException("Expected activation object.");
        var missing = new HashSet<string>(exact, StringComparer.Ordinal);
        foreach (var property in obj.EnumerateObject())
            if (!missing.Remove(property.Name))
                throw new FormatException("Duplicate or unknown activation property.");
        if (missing.Count != 0)
            throw new FormatException("Missing activation property.");
    }

    private static IReadOnlyList<ActivationFeature> ReadFeatures(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is < 1 or > 8)
            throw new FormatException("Invalid activation features.");
        var set = new List<ActivationFeature>();
        foreach (var field in array.EnumerateArray())
        {
            var feature = field.GetString() switch
            {
                "cad" => ActivationFeature.Cad,
                "import" => ActivationFeature.Import,
                "nesting" => ActivationFeature.Nesting,
                "simulation" => ActivationFeature.Simulation,
                "controller" => ActivationFeature.Controller,
                "job-export" => ActivationFeature.JobExport,
                "voice" => ActivationFeature.Voice,
                "external-ai" => ActivationFeature.ExternalAi,
                _ => throw new FormatException("Unknown activation feature.")
            };
            if (set.Contains(feature)) throw new FormatException("Duplicate activation feature.");
            set.Add(feature);
        }
        return set.AsReadOnly();
    }
}
