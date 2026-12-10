using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests.Authentication
{
    public sealed class RsaServiceClientAssertionVerifierTests
    {
        private const string Issuer = "https://identity.example.test";
        private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        private static readonly Guid KeyId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        private static readonly Guid AssertionId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        private static readonly ServiceClientPlacement Placement = new(
            Guid.Parse("33333333-3333-4333-8333-333333333333"),
            new ServicePrincipalReference(Guid.Parse("44444444-4444-4444-8444-444444444444"),
                Guid.Parse("55555555-5555-4555-8555-555555555555")),
            new ApplicationKey("example-worker"));

        [Theory]
        [InlineData("standard")]
        [InlineData("singleton-audience")]
        [InlineData("no-typ")]
        [InlineData("not-before")]
        public void Signed_assertion_produces_only_bound_proof(string variant)
        {
            using var rsa = RSA.Create(2048);
            var header = Header();
            var claims = Claims();
            if (variant == "singleton-audience")
                claims["aud"] = new[] { Issuer };
            if (variant == "no-typ")
                header.Remove("typ");
            if (variant == "not-before")
                claims["nbf"] = Now.ToUnixTimeSeconds();

            var proof = Verify(rsa, Sign(rsa, header, claims));
            Assert.NotNull(proof);
            Assert.Equal(Placement, proof.Placement);
            Assert.Equal(KeyId, proof.KeyId);
            Assert.Equal(AssertionId, proof.AssertionId);
            Assert.Equal(Now.AddSeconds(-10), proof.IssuedAt);
            Assert.Equal(variant == "not-before" ? Now : Now.AddSeconds(-10), proof.NotBefore);
            Assert.Equal(Now.AddSeconds(60), proof.ExpiresAt);
            Assert.Equal(Fingerprint(rsa), proof.PublicKeySha256);
        }

        [Theory]
        [InlineData("issuer")]
        [InlineData("subject")]
        [InlineData("token-endpoint-audience")]
        [InlineData("other-audience")]
        [InlineData("multiple-audiences")]
        [InlineData("missing-audience")]
        [InlineData("expired")]
        [InlineData("future-iat")]
        [InlineData("long-lifetime")]
        [InlineData("future-nbf")]
        [InlineData("nbf-before-iat")]
        [InlineData("empty-jti")]
        [InlineData("noncanonical-jti")]
        [InlineData("string-exp")]
        [InlineData("out-of-range-exp")]
        [InlineData("extra-human-claim")]
        public void Invalid_signed_claims_do_not_produce_proof(string variant)
        {
            using var rsa = RSA.Create(2048);
            var claims = Claims();
            switch (variant)
            {
                case "issuer": claims["iss"] = "other-client"; break;
                case "subject": claims["sub"] = "other-client"; break;
                case "token-endpoint-audience": claims["aud"] = Issuer + "/connect/token"; break;
                case "other-audience": claims["aud"] = "https://other.example.test"; break;
                case "multiple-audiences": claims["aud"] = new[] { Issuer, Issuer }; break;
                case "missing-audience": claims.Remove("aud"); break;
                case "expired": claims["exp"] = Now.ToUnixTimeSeconds(); break;
                case "future-iat": claims["iat"] = Now.AddSeconds(1).ToUnixTimeSeconds(); break;
                case "long-lifetime": claims["exp"] = Now.AddSeconds(111).ToUnixTimeSeconds(); break;
                case "future-nbf": claims["nbf"] = Now.AddSeconds(1).ToUnixTimeSeconds(); break;
                case "nbf-before-iat": claims["nbf"] = Now.AddSeconds(-11).ToUnixTimeSeconds(); break;
                case "empty-jti": claims["jti"] = Guid.Empty.ToString("N"); break;
                case "noncanonical-jti": claims["jti"] = AssertionId.ToString("D"); break;
                case "string-exp": claims["exp"] = Now.AddSeconds(60).ToUnixTimeSeconds().ToString(); break;
                case "out-of-range-exp": claims["exp"] = long.MaxValue; break;
                case "extra-human-claim": claims["sid"] = "not-a-human-session"; break;
                default: throw new ArgumentOutOfRangeException(nameof(variant));
            }

            Assert.Null(Verify(rsa, Sign(rsa, Header(), claims)));
        }

        [Theory]
        [InlineData("algorithm")]
        [InlineData("key-id")]
        [InlineData("type")]
        [InlineData("remote-key")]
        [InlineData("missing-key")]
        public void Invalid_header_does_not_produce_proof(string variant)
        {
            using var rsa = RSA.Create(2048);
            var header = Header();
            switch (variant)
            {
                case "algorithm": header["alg"] = "HS256"; break;
                case "key-id": header["kid"] = Guid.NewGuid().ToString("N"); break;
                case "type": header["typ"] = "at+jwt"; break;
                case "remote-key": header["jku"] = "https://example.test/key"; break;
                case "missing-key": header.Remove("kid"); break;
                default: throw new ArgumentOutOfRangeException(nameof(variant));
            }

            Assert.Null(Verify(rsa, Sign(rsa, header, Claims())));
        }

        [Fact]
        public void Duplicate_header_or_payload_properties_are_refused()
        {
            using var rsa = RSA.Create(2048);
            var header = JsonSerializer.Serialize(Header());
            var claims = JsonSerializer.Serialize(Claims());
            Assert.Null(Verify(rsa, SignRaw(rsa, header[..^1] + ",\"alg\":\"RS256\"}", claims)));
            Assert.Null(Verify(rsa, SignRaw(rsa, header, claims[..^1] + ",\"iss\":\"other\"}")));
        }

        [Fact]
        public void Malformed_and_oversized_wire_inputs_are_refused()
        {
            using var rsa = RSA.Create(2048);
            Assert.Null(Verify(rsa, null));
            Assert.Null(Verify(rsa, "a.b.c"));
            Assert.Null(Verify(rsa, new string('a', RsaServiceClientAssertionVerifier.MaximumAssertionLength + 1)));
            var signed = Sign(rsa, Header(), Claims());
            Assert.Null(Verify(rsa, signed + "="));
            Assert.Null(Verify(rsa, SignRaw(rsa, "[]", JsonSerializer.Serialize(Claims()))));
            Assert.Null(Verify(rsa, SignRaw(rsa, JsonSerializer.Serialize(Header()), "{")));
            var malformedHeader = "{\"alg\":\"RS256\",\"kid\":\"\\uD800\"}";
            Assert.Null(Verify(rsa, SignRaw(rsa, malformedHeader, JsonSerializer.Serialize(Claims()))));
        }

        [Fact]
        public void Signature_must_match_the_registered_public_key()
        {
            using var registered = RSA.Create(2048);
            using var other = RSA.Create(2048);
            Assert.Null(Verify(registered, Sign(other, Header(), Claims())));
            var signed = Sign(registered, Header(), Claims());
            var parts = signed.Split('.');
            var changed = OidcBase64Url.TryDecode(parts[2], out var signature);
            Assert.True(changed);
            signature[0] ^= 1;
            Assert.Null(Verify(registered, parts[0] + "." + parts[1] + "." + OidcBase64Url.Encode(signature)));
        }

        [Theory]
        [InlineData("principal")]
        [InlineData("client")]
        [InlineData("key")]
        public void Inactive_registrations_cannot_produce_proof(string variant)
        {
            using var rsa = RSA.Create(2048);
            Assert.Null(Verify(rsa, Sign(rsa, Header(), Claims()),
                principalStatus: variant == "principal" ? ServicePrincipalStatus.Suspended : ServicePrincipalStatus.Active,
                clientStatus: variant == "client" ? ServiceClientStatus.Suspended : ServiceClientStatus.Active,
                keyStatus: variant == "key" ? ServiceClientKeyStatus.Revoked : ServiceClientKeyStatus.Active));
        }

        [Fact]
        public void Assertion_must_fit_inside_the_registered_key_validity()
        {
            using var rsa = RSA.Create(2048);
            var signed = Sign(rsa, Header(), Claims());
            Assert.Null(Verify(rsa, signed, keyStart: Now.AddSeconds(-5)));
            Assert.Null(Verify(rsa, signed, keyEnd: Now.AddSeconds(30)));
            Assert.Null(Verify(rsa, signed, keyEnd: Now));
        }

        [Fact]
        public void Placement_mismatch_is_refused()
        {
            using var rsa = RSA.Create(2048);
            var other = new ServiceClientPlacement(Guid.NewGuid(), Placement.Principal, Placement.Application);
            Assert.Null(Verify(rsa, Sign(rsa, Header(), Claims()), placement: other));
        }

        [Fact]
        public void Corrupt_registered_key_pin_is_a_technical_failure()
        {
            using var rsa = RSA.Create(2048);
            using var other = RSA.Create(2048);
            var signed = Sign(rsa, Header(), Claims());
            Assert.Throws<InvalidOperationException>(() =>
                Verify(rsa, signed, publicKeyDer: other.ExportSubjectPublicKeyInfo()));
        }

        [Fact]
        public void Proof_verification_does_not_claim_replay_admission()
        {
            using var rsa = RSA.Create(2048);
            var signed = Sign(rsa, Header(), Claims());
            var first = Verify(rsa, signed);
            var second = Verify(rsa, signed);
            Assert.NotNull(first);
            Assert.Equal(first, second);
        }

        private static Dictionary<string, object> Header() => new()
        {
            ["alg"] = "RS256",
            ["kid"] = KeyId.ToString("N"),
            ["typ"] = "JWT"
        };

        private static Dictionary<string, object> Claims() => new()
        {
            ["iss"] = Placement.ClientId,
            ["sub"] = Placement.ClientId,
            ["aud"] = Issuer,
            ["iat"] = Now.AddSeconds(-10).ToUnixTimeSeconds(),
            ["exp"] = Now.AddSeconds(60).ToUnixTimeSeconds(),
            ["jti"] = AssertionId.ToString("N")
        };

        private static string Sign(RSA rsa, Dictionary<string, object> header,
            Dictionary<string, object> claims) =>
            SignRaw(rsa, JsonSerializer.Serialize(header), JsonSerializer.Serialize(claims));

        private static string SignRaw(RSA rsa, string header, string payload)
        {
            var input = OidcBase64Url.Encode(Encoding.UTF8.GetBytes(header)) + "." +
                OidcBase64Url.Encode(Encoding.UTF8.GetBytes(payload));
            var signature = rsa.SignData(Encoding.ASCII.GetBytes(input),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return input + "." + OidcBase64Url.Encode(signature);
        }

        private static string Fingerprint(RSA rsa) =>
            Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo())).ToLowerInvariant();

        private static ServiceClientAssertionProof? Verify(RSA registered, string? assertion,
            ServicePrincipalStatus principalStatus = ServicePrincipalStatus.Active,
            ServiceClientStatus clientStatus = ServiceClientStatus.Active,
            ServiceClientKeyStatus keyStatus = ServiceClientKeyStatus.Active,
            DateTimeOffset? keyStart = null, DateTimeOffset? keyEnd = null,
            ServiceClientPlacement? placement = null, byte[]? publicKeyDer = null)
        {
            var principal = new ServicePrincipal(Placement.Principal, Placement.Application,
                "Example worker", principalStatus);
            var client = new ServiceClientRegistration(Placement.RegistrationId, Placement.Principal,
                Placement.Application, clientStatus);
            var key = new ServiceClientKeyRegistration(client.RegistrationId, client.Principal,
                client.Application, KeyId, Fingerprint(registered),
                keyStart ?? Now.AddHours(-1), keyEnd ?? Now.AddHours(1), keyStatus);
            var verifier = new RsaServiceClientAssertionVerifier(new OidcOptions { Issuer = Issuer });
            return verifier.Verify(assertion, placement ?? Placement, principal, client, key,
                publicKeyDer ?? registered.ExportSubjectPublicKeyInfo(), Now);
        }
    }
}
