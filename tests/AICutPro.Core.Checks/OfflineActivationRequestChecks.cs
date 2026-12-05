using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AICutPro.Core;

internal static class OfflineActivationRequestChecks
{
    internal static void Run()
    {
        static void Expects<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception(message);
        }
        var dir = Path.Combine(Path.GetTempPath(), $"aicutpro-activation-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var identityPath = Path.Combine(dir, "installation.json");
            var workers = Enumerable.Range(0, 12).Select(_ => Task.Run(() =>
                LocalInstallationIdentity.GetOrCreate(identityPath))).ToArray();
            var installedIds = Task.WhenAll(workers).GetAwaiter().GetResult();
            var id = installedIds[0];
            if (id == Guid.Empty || installedIds.Any(next => next != id) ||
                id != LocalInstallationIdentity.GetOrCreate(identityPath))
                throw new Exception("Concurrent launches disagree about the stable ID.");
            var other = LocalInstallationIdentity.GetOrCreate(Path.Combine(dir, "other-installation.json"));
            if (other == id) throw new Exception("Separate installation reused the random ID.");
            var request = OfflineActivationRequestFile.Create(id);
            if (request.RequestId == Guid.Empty || OfflineActivationRequestFile.Create(id).RequestId == request.RequestId)
                throw new Exception("Request ID was missing or reused.");
            var path = Path.Combine(dir, "request.json");
            OfflineActivationRequestFile.SaveNew(path, request);
            var baseline = File.ReadAllBytes(path);
            if (OfflineActivationRequestFile.Read(path) != request ||
                !baseline.SequenceEqual(OfflineActivationRequestFile.Serialize(request)))
                throw new Exception("The saved request did not preserve the exact ID pair.");
            using (var json = JsonDocument.Parse(baseline))
            {
                var fields = json.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();
                if (!fields.SequenceEqual(new[] { "installationId", "product", "requestId", "schema" }))
                    throw new Exception("A request contained extra or identifying device fields.");
            }
            Expects<IOException>(() => OfflineActivationRequestFile.SaveNew(path, OfflineActivationRequestFile.Create(other)),
                "An existing request was overwritten.");
            Expects<ArgumentException>(() => OfflineActivationRequestFile.SaveNew(Path.Combine(dir, "request.exe"), request),
                "A non-JSON destination was accepted.");
            if (!File.ReadAllBytes(path).SequenceEqual(baseline))
                throw new Exception("A rejected export altered the existing file.");
            var original = Encoding.UTF8.GetString(baseline);
            foreach (var malformed in new []
            {
                original.Replace("\"schema\":1", "\"schema\":2"),
                original.Replace("\"schema\":1", "\"schema\":1,\"schema\":1"),
                original.Replace("\"schema\":1", "\"schema\":1,\"hardware\":\"test\""),
                original.Replace("\"schema\":1,", ""), original.Replace(id.ToString("D"), Guid.Empty.ToString("D")),
                original.Replace("AI-CutPro", "Other"), original + new string(' ', OfflineActivationRequestFile.MaxBytes)
            })
                Expects<FormatException>(() => OfflineActivationRequestFile.Deserialize(Encoding.UTF8.GetBytes(malformed)),
                    "Malformed request was accepted.");

            var broken = Path.Combine(dir, "broken.json");
            File.WriteAllText(broken, "{invalid");
            Expects<FormatException>(() => LocalInstallationIdentity.GetOrCreate(broken),
                "Damaged identity file was replaced rather than refused.");
            if (File.ReadAllText(broken) != "{invalid" || Directory.EnumerateFiles(dir, "*.tmp").Any())
                throw new Exception("Rejected request or identity left a side effect.");

            // Simulate issuer out-of-band with a throwaway key. The request itself grants nothing.
            using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var verifier = new OfflineActivationVerifier(new Dictionary<string, byte[]>
            {
                ["test"] = issuer.ExportSubjectPublicKeyInfo()
            });
            var instant = DateTimeOffset.FromUnixTimeSeconds(1800000000);
            if (verifier.Verify(baseline, id, instant).Status != OfflineActivationStatus.InvalidDocument)
                throw new Exception("An unsigned activation request granted a license.");
            var externalRequest = OfflineActivationRequestFile.Read(path);
            var claim = JsonSerializer.SerializeToUtf8Bytes(new
            {
                product = "AI-CutPro", schema = 1, algorithm = "ES256", keyId = "test",
                licenseId = Guid.NewGuid().ToString("D"), installationId = externalRequest.InstallationId.ToString("D"),
                tier = "Basic", machineSlots = 1, validFromUtc = instant.ToUnixTimeSeconds(),
                expiresAtUtc = instant.AddYears(1).ToUnixTimeSeconds(), features = new[] { "cad" }
            });
            var response = JsonSerializer.SerializeToUtf8Bytes(new
            {
                payload = Convert.ToBase64String(claim),
                signature = Convert.ToBase64String(issuer.SignData(claim, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            });
            if (verifier.Verify(response, id, instant).Status != OfflineActivationStatus.Valid ||
                verifier.Verify(response, other, instant).Status != OfflineActivationStatus.WrongInstallation)
                throw new Exception("Offline response was not limited to the requested installation.");
            Console.WriteLine("Offline activation request PASS: stable ID, private minimal JSON, no overwrite and matched response");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
