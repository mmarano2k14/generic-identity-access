#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
namespace IdentityAccess.Tests.PostgreSql
{
    internal sealed class ServiceAuthenticationNativeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
#endif
