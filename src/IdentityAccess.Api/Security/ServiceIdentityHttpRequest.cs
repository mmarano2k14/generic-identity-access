using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace IdentityAccess.Api.Security
{
    /// <summary>Bounded, explicit request parsing for the separate service-identity transport.</summary>
    internal static class ServiceIdentityHttpRequest
    {
        internal const int MaximumBodyBytes = 32768;

        internal static void Protect(HttpContext http)
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.Pragma = "no-cache";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
        }

        internal static bool HasMediaType(HttpRequest request, string expected) =>
            MediaTypeHeaderValue.TryParse(request.ContentType, out var media) &&
            string.Equals(media.MediaType, expected, StringComparison.OrdinalIgnoreCase) &&
            media.Parameters.All(p => p.Name.Equals("charset", StringComparison.OrdinalIgnoreCase)) &&
            (media.CharSet is null || media.CharSet.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase));

        internal static async Task<string> ReadBodyAsync(HttpRequest request, CancellationToken token)
        {
            if (request.ContentLength is < 0 or > MaximumBodyBytes ||
                request.Headers.ContainsKey("Content-Encoding"))
                throw new ArgumentException("Unsupported service identity request body.");
            using var body = new MemoryStream();
            var buffer = new byte[4096];
            while (true)
            {
                var count = await request.Body.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (count == 0)
                    break;
                if (body.Length + count > MaximumBodyBytes)
                    throw new ArgumentException("Service identity request body exceeds the limit.");
                body.Write(buffer, 0, count);
            }
            return new UTF8Encoding(false, true).GetString(body.ToArray());
        }

        internal static async Task<JsonElement> ReadJsonAsync(HttpRequest request, string[] required,
            string[] optional, CancellationToken token)
        {
            if (!HasMediaType(request, "application/json"))
                throw new ArgumentException("A JSON request body is required.");
            using var document = JsonDocument.Parse(await ReadBodyAsync(request, token).ConfigureAwait(false),
                new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("A JSON object is required.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!seen.Add(property.Name) ||
                    (!required.Contains(property.Name, StringComparer.Ordinal) &&
                     !optional.Contains(property.Name, StringComparer.Ordinal)))
                    throw new ArgumentException("Unexpected or duplicate service identity request field.");
            if (required.Any(name => !seen.Contains(name)))
                throw new ArgumentException("A required service identity request field is missing.");
            return root.Clone();
        }

        internal static string Text(JsonElement body, string key)
        {
            var value = body.GetProperty(key);
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                throw new ArgumentException("A nonempty string is required.");
            return value.GetString()!;
        }

        internal static Guid Id(JsonElement body, string key) =>
            Guid.TryParseExact(Text(body, key), "D", out var id) && id != Guid.Empty
                ? id : throw new ArgumentException("A nonempty UUID is required.");

        internal static Guid? OptionalId(JsonElement body, string key) =>
            !body.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null
                ? null : Id(body, key);

        internal static int PositiveInt(JsonElement body, string key) =>
            body.GetProperty(key).ValueKind == JsonValueKind.Number &&
            body.GetProperty(key).TryGetInt32(out var value) && value > 0
                ? value : throw new ArgumentException("A positive integer is required.");

        internal static long PositiveLong(JsonElement body, string key) =>
            body.GetProperty(key).ValueKind == JsonValueKind.Number &&
            body.GetProperty(key).TryGetInt64(out var value) && value > 0 && value < long.MaxValue
                ? value : throw new ArgumentException("A positive version is required.");

        internal static DateTimeOffset Timestamp(JsonElement body, string key) =>
            body.GetProperty(key).ValueKind == JsonValueKind.String &&
            body.GetProperty(key).TryGetDateTimeOffset(out var value) && value.Offset == TimeSpan.Zero
                ? value : throw new ArgumentException("A UTC timestamp is required.");
    }
}
