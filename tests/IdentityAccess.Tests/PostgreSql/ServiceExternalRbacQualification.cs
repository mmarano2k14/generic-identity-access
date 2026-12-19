#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Rbac.MultiplexedAdapter;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Mandatory explicit external distribution for the service native qualification.</summary>
    internal static class ServiceExternalRbacQualification
    {
        internal static MultiplexedRbacAuthorizationAdapter Create(ITestOutputHelper output)
        {
            var directory = Environment.GetEnvironmentVariable("MULTIPLEXED_RBAC_REFERENCE_DIR");
            var corePin = Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_RBAC_CORE_SHA256");
            var abstractionsPin = Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_RBAC_ABSTRACTIONS_SHA256");
            return Create(output, directory, corePin, abstractionsPin);
        }

        internal static MultiplexedRbacAuthorizationAdapter Create(ITestOutputHelper output,
            string? directory, string? corePin, string? abstractionsPin)
        {
            Assert.False(string.IsNullOrWhiteSpace(directory), "Explicit external RBAC reference directory is required.");
            Assert.Matches("^[0-9A-F]{64}$", corePin ?? string.Empty);
            Assert.Matches("^[0-9A-F]{64}$", abstractionsPin ?? string.Empty);

            var adapter = new MultiplexedRbacAuthorizationAdapter(new MultiplexedRbacAdapterOptions(directory!));
            var report = adapter.ProbeCompatibility();
            Assert.True(report.IsCompatible,
                $"External RBAC compatibility preflight failed: {report.FailureCode}: {report.DiagnosticDetail}");
            Assert.Equal(corePin, report.CoreAssemblySha256);
            Assert.Equal(abstractionsPin, report.AbstractionsAssemblySha256);
            Assert.False(string.IsNullOrWhiteSpace(report.CoreAssemblyVersion));
            Assert.False(string.IsNullOrWhiteSpace(report.AbstractionsAssemblyVersion));
            Assert.Same(report, adapter.ProbeCompatibility());

            output.WriteLine("External RBAC core version: " + report.CoreAssemblyVersion);
            output.WriteLine("External RBAC core SHA-256: " + report.CoreAssemblySha256);
            output.WriteLine("External RBAC abstractions version: " + report.AbstractionsAssemblyVersion);
            output.WriteLine("External RBAC abstractions SHA-256: " + report.AbstractionsAssemblySha256);
            return adapter;
        }
    }
}
#endif
