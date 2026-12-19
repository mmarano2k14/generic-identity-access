using System.Text.Json;
using IdentityAccess.Application.Authorization;

namespace IdentityAccess.Qualification.ServiceMandateResolution
{
    internal static class ServiceMandateResolutionVerifier
    {
        public static void Main()
        {
            var cases = JsonSerializer.Deserialize<MandateResolutionCase[]>(Console.In.ReadToEnd()) ?? throw new InvalidDataException();
            if (cases.Length != 23 || cases.Select(x => x.Name).Distinct().Count() != cases.Length)
                throw new InvalidDataException("Missing resolver probes.");
            foreach (var probe in cases)
            {
                var snapshot = probe.Row is null ? null : ServiceMandateResolver.ReadSnapshot(probe.Row);
                var resolution = ServiceMandateResolver.Resolve(probe.Expected, snapshot);
                if (resolution.Selection.Path.ToString() != probe.Path || resolution.Selection.Reason.ToString() != probe.Reason ||
                    resolution.MandateId != probe.Id || resolution.MandateVersion != probe.Version)
                    throw new InvalidDataException($"Unexpected selection for {probe.Name}: {resolution.Selection}");
                if (snapshot is null) continue;
                var foreign = ServiceMandateResolver.Resolve(probe.Expected with { Tenant = Guid.NewGuid() }, snapshot);
                if (foreign.Selection.Path != ServiceMandatePath.None || foreign.MandateId is not null)
                    throw new InvalidDataException("Cross-tenant snapshot accepted.");
            }
            Console.WriteLine($"GI04_RESOLVER_GREEN CASES={cases.Length} AUTHORITY=NOT_GRANTED");
        }
    }

    internal sealed record MandateResolutionCase(string Name, ServiceMandateCoordinate Expected, string? Row,
        string Path, string Reason, Guid? Id, int? Version);
}
