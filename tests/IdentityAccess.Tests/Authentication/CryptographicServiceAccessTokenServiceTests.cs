using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests.Authentication
{
    public sealed class CryptographicServiceAccessTokenServiceTests
    {
        private static readonly Guid ClientId = Guid.Parse("aabbccdd-1234-4234-8234-0123456789ab");

        [Fact]
        public void Candidate_material_has_canonical_client_hint_and_full_bearer_digest()
        {
            var material = CryptographicServiceAccessTokenService.CreateCandidate(ClientId);
            var bearer = material.RevealBearer();
            Assert.Equal(CryptographicServiceAccessTokenService.WireLength, bearer.Length);
            Assert.Equal(2, bearer.Split('.').Length);
            Assert.StartsWith("sat1_" + ClientId.ToString("N") + ".", bearer, StringComparison.Ordinal);
            var lookup = CryptographicServiceAccessTokenService.ReadLookup(bearer);
            Assert.NotNull(lookup);
            Assert.Equal("svc-" + ClientId.ToString("N"), lookup.ClientId);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(bearer))).ToLowerInvariant(),
                lookup.TokenSha256);
            Assert.Equal(material.Lookup, lookup);
            Assert.DoesNotContain(bearer, material.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(bearer, JsonSerializer.Serialize(material), StringComparison.Ordinal);
            Assert.Equal("ServiceAccessTokenLookup [redacted]", lookup.ToString());
        }

        [Fact]
        public void Independent_candidates_do_not_reuse_material()
        {
            var tokens = Enumerable.Range(0, 64)
                .Select(_ => CryptographicServiceAccessTokenService.CreateCandidate(ClientId)).ToArray();
            Assert.Equal(64, tokens.Select(t => t.RevealBearer()).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(64, tokens.Select(t => t.Lookup.TokenSha256).Distinct(StringComparer.Ordinal).Count());
            Assert.All(tokens, t => Assert.Equal("svc-" + ClientId.ToString("N"), t.Lookup.ClientId));
        }

        [Fact]
        public void Client_hint_is_included_in_the_digest()
        {
            var bearer = CryptographicServiceAccessTokenService.CreateCandidate(ClientId).RevealBearer();
            var other = Guid.Parse("bbbbbbbb-1234-4234-8234-0123456789ab");
            var changed = "sat1_" + other.ToString("N") + bearer[37..];
            var first = CryptographicServiceAccessTokenService.ReadLookup(bearer);
            var second = CryptographicServiceAccessTokenService.ReadLookup(changed);
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.NotEqual(first.TokenSha256, second.TokenSha256);
            Assert.Equal("svc-" + other.ToString("N"), second.ClientId);
        }

        [Fact]
        public void Empty_registration_cannot_generate_material()
        {
            Assert.Throws<ArgumentException>(() => CryptographicServiceAccessTokenService.CreateCandidate(Guid.Empty));
        }

        [Theory]
        [InlineData("null")]
        [InlineData("empty")]
        [InlineData("human-opaque")]
        [InlineData("jwt")]
        [InlineData("wrong-prefix")]
        [InlineData("uppercase-client")]
        [InlineData("zero-client")]
        [InlineData("separator")]
        [InlineData("padding")]
        [InlineData("invalid-character")]
        [InlineData("noncanonical-secret")]
        [InlineData("oversized")]
        [InlineData("whitespace")]
        public void Invalid_wire_shape_cannot_produce_lookup(string variant)
        {
            var bearer = CryptographicServiceAccessTokenService.CreateCandidate(ClientId).RevealBearer();
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
            var invalid = variant switch
            {
                "null" => null,
                "empty" => string.Empty,
                "human-opaque" => OidcBase64Url.Encode(RandomNumberGenerator.GetBytes(32)),
                "jwt" => "eyJhbGciOiJSUzI1NiJ9.e30.c2ln",
                "wrong-prefix" => "sat2_" + bearer[5..],
                "uppercase-client" => bearer[..5] + bearer[5..37].ToUpperInvariant() + bearer[37..],
                "zero-client" => bearer[..5] + new string('0', 32) + bearer[37..],
                "separator" => bearer[..37] + ":" + bearer[38..],
                "padding" => bearer[..^1] + "=",
                "invalid-character" => bearer[..^1] + "+",
                "noncanonical-secret" => bearer[..^1] + alphabet[alphabet.IndexOf(bearer[^1]) + 1],
                "oversized" => bearer + "a",
                _ => " " + bearer[1..]
            };

            Assert.Null(CryptographicServiceAccessTokenService.ReadLookup(invalid));
        }
    }
}
