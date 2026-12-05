using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AICutPro.Core;

internal static class OfflineActivationChecks
{
    internal static void Run()
    {
        var installation = Guid.Parse("df2c6975-6198-4019-a1e6-860e68912257");
        var license = Guid.Parse("f274710f-c00f-4294-aace-852d16d6ff4b");
        var start = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var end = start.AddYears(1);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var replacementSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var untrustedSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var oldTrust = signer.ExportSubjectPublicKeyInfo();
        var verifier = new OfflineActivationVerifier(new Dictionary<string, byte[]>
        {
            ["v1"] = oldTrust, ["v2"] = replacementSigner.ExportSubjectPublicKeyInfo()
        });
        Array.Clear(oldTrust); // later changes to the caller's key array must not change trust
        string Payload(string tier = "Workshop", int slots = 5, string id = "v1", long? expires = null) =>
            JsonSerializer.Serialize(new
            {
                product = "AI-CutPro", schema = 1, algorithm = "ES256", keyId = id,
                licenseId = license.ToString("D"), installationId = installation.ToString("D"),
                tier, machineSlots = slots, validFromUtc = start.ToUnixTimeSeconds(),
                expiresAtUtc = expires ?? end.ToUnixTimeSeconds(), features = new[] { "cad", "import", "simulation" }
            });
        static byte[] Sign(string json, ECDsa key) => key.SignData(Encoding.UTF8.GetBytes(json),
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        static byte[] Wrap(string json, byte[] signature) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)),
            signature = Convert.ToBase64String(signature)
        });
        byte[] Signed(string json, ECDsa? key = null) => Wrap(json, Sign(json, key ?? signer));
        static void Expect(OfflineActivationResult result, OfflineActivationStatus status, string where)
        {
            if (result.Status != status || (result.Claims is null) == (status == OfflineActivationStatus.Valid))
                throw new Exception($"Offline activation {where}: expected {status}, got {result.Status}.");
        }
        var original = Payload();
        var valid = Signed(original);
        var result = verifier.Verify(valid, installation, start);
        Expect(result, OfflineActivationStatus.Valid, "inclusive start");
        if (result.Claims is not { Tier: ActivationTier.Workshop, MachineSlots: 5 } grant ||
            grant.LicenseId != license || grant.InstallationId != installation || grant.ExpiresAtUtc != end ||
            !grant.Features.SequenceEqual([ActivationFeature.Cad, ActivationFeature.Import, ActivationFeature.Simulation]))
            throw new Exception("Verified activation lost or fabricated claims.");

        Expect(verifier.Verify(valid, installation, end.AddTicks(-1)), OfflineActivationStatus.Valid, "last tick");
        Expect(verifier.Verify(valid, installation, end), OfflineActivationStatus.Expired, "exclusive expiry");
        Expect(verifier.Verify(valid, installation, start.AddTicks(-1)), OfflineActivationStatus.NotYetValid, "future");
        Expect(verifier.Verify(valid, Guid.NewGuid(), start), OfflineActivationStatus.WrongInstallation, "other install");
        Expect(verifier.Verify(Signed(Payload("Factory", 50, "v2"), replacementSigner), installation, start),
            OfflineActivationStatus.Valid, "key rotation and Factory");
        Expect(verifier.Verify(Signed(Payload("Basic", 1)), installation, start), OfflineActivationStatus.Valid, "Basic");
        Expect(verifier.Verify(Signed(Payload(id: "unknown"), untrustedSigner), installation, start),
            OfflineActivationStatus.UnknownKey, "unconfigured key ID");
        Expect(verifier.Verify(Signed(original, untrustedSigner), installation, start),
            OfflineActivationStatus.InvalidSignature, "forged signature");
        Expect(verifier.Verify(Wrap(Payload("Factory", 50), Sign(original, signer)), installation, start),
            OfflineActivationStatus.InvalidSignature, "tampered payload");
        static string Replace(string value, string from, string to) =>
            value.Contains(from, StringComparison.Ordinal) ? value.Replace(from, to, StringComparison.Ordinal)
                : throw new InvalidOperationException($"Expected test token {from} absent.");
        foreach (var invalid in new[]
        {
            Payload("Basic", 5), Payload(expires: start.ToUnixTimeSeconds()), Payload(expires: end.AddDays(2).ToUnixTimeSeconds()),
            Replace(original, "\"cad\"", "\"cad\",\"cad\""), Replace(original, "\"cad\"", "\"cut-anything\""),
            Replace(original, "\"cad\",\"import\",\"simulation\"", ""),
            Replace(original, "\"schema\":1", "\"schema\":2"), Replace(original, "AI-CutPro", "Other"),
            Replace(original, "ES256", "none"), Replace(original, "\"schema\":1", "\"schema\":1,\"schema\":1"),
            Replace(original, "\"schema\":1", "\"schema\":1,\"extra\":true"),
            Replace(original, "\"schema\":1,", ""), Replace(original, license.ToString("D"), Guid.Empty.ToString("D"))
        })
            Expect(verifier.Verify(Signed(invalid), installation, start), OfflineActivationStatus.InvalidDocument, "invalid signed claims");
        Expect(verifier.Verify(new byte[OfflineActivationVerifier.MaxEnvelopeBytes + 1], installation, start),
            OfflineActivationStatus.InvalidDocument, "oversize envelope");
        Expect(verifier.Verify(Encoding.UTF8.GetBytes("{\"payload\":\"WA==\",\"payload\":\"WA==\",\"signature\":\"WA==\"}"),
            installation, start), OfflineActivationStatus.InvalidDocument, "duplicate envelope field");
        Expect(verifier.Verify(Wrap(original, new byte[65]), installation, start),
            OfflineActivationStatus.InvalidDocument, "non-P1363 signature");
        using var otherCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        try
        {
            _ = new OfflineActivationVerifier(new Dictionary<string, byte[]> { ["bad"] = otherCurve.ExportSubjectPublicKeyInfo() });
            throw new Exception("A key from a different curve was accepted.");
        }
        catch (CryptographicException) { }
        Console.WriteLine("Offline activation verifier PASS: trusted signature, product/install binding, dates, tiers, features and strict JSON");
        TestCache(verifier, valid, Signed(original, untrustedSigner), installation, start, end);

    }

    private static void TestCache(OfflineActivationVerifier verifier, byte[] valid, byte[] badSignature,
        Guid installation, DateTimeOffset start, DateTimeOffset end)
    {
        var folder = Path.Combine(Path.GetTempPath(), "aicutpro-dpapi-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "entitlement.dat");
        var cache = new WindowsOfflineActivationCache(path, verifier);
        if (!OperatingSystem.IsWindows())
        {
            if (cache.Read(installation, start).Status != OfflineActivationCacheStatus.UnsupportedPlatform ||
                cache.SaveNew(valid, installation, start).Status != OfflineActivationCacheStatus.UnsupportedPlatform ||
                Directory.Exists(folder))
                throw new Exception("A non-Windows host did not refuse the protected cache without writing.");
            Console.WriteLine("Offline activation cache platform guard PASS: non-Windows refuses without files");
            return;
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        Directory.CreateDirectory(folder);
        try
        {
            Check(cache.Read(installation, start).Status == OfflineActivationCacheStatus.Missing, "Missing cache isn't distinct.");
            Check(cache.SaveNew(badSignature, installation, start) is
                { Status: OfflineActivationCacheStatus.Rejected, Verification: OfflineActivationStatus.InvalidSignature, Claims: null }
                && !File.Exists(path), "An invalid response was saved.");
            Check(cache.SaveNew(valid, installation, start) is { Status: OfflineActivationCacheStatus.Stored, Claims: null },
                "Valid signed test document was not protected.");
            var disk = File.ReadAllBytes(path);
            Check(disk.Length > 0 && !disk.SequenceEqual(valid) &&
                !Encoding.UTF8.GetString(disk).Contains("payload", StringComparison.Ordinal),
                "Protected cache stored plaintext.");
            var reopened = new WindowsOfflineActivationCache(path, verifier);
            Check(reopened.Read(installation, start) is { Status: OfflineActivationCacheStatus.Verified,
                Claims: { Tier: ActivationTier.Workshop, MachineSlots: 5 } }, "Protected document couldn't be read back.");
            Check(reopened.Read(installation, end) is { Status: OfflineActivationCacheStatus.Rejected,
                Verification: OfflineActivationStatus.Expired, Claims: null }, "Expiry wasn't rechecked on read.");
            Check(reopened.Read(Guid.NewGuid(), start) is { Status: OfflineActivationCacheStatus.Rejected,
                Verification: OfflineActivationStatus.WrongInstallation, Claims: null }, "Installation wasn't rechecked.");
            var noTrust = new WindowsOfflineActivationCache(path, new OfflineActivationVerifier(new Dictionary<string, byte[]>()));
            Check(noTrust.Read(installation, start) is { Status: OfflineActivationCacheStatus.Rejected,
                Verification: OfflineActivationStatus.UnknownKey, Claims: null }, "Trust changes weren't rechecked.");
            Check(reopened.SaveNew(valid, installation, start).Status == OfflineActivationCacheStatus.Existing
                && File.ReadAllBytes(path).SequenceEqual(disk), "Cache was silently replaced.");
            var altered = disk.ToArray();
            altered[^1] ^= 0xff;
            File.WriteAllBytes(path, altered);
            Check(reopened.Read(installation, start) is { Status: OfflineActivationCacheStatus.StorageError, Claims: null }
                && File.ReadAllBytes(path).SequenceEqual(altered), "Unreadable cache was accepted or changed.");
            Console.WriteLine("Offline activation Windows DPAPI PASS: current user cache, revalidation, expiry and no replacement");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
