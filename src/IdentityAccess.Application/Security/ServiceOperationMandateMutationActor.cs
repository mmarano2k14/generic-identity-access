using IdentityAccess.Domain;

namespace IdentityAccess.Application.Security
{
    /// <summary>
    /// Exact human actor attribution derived from trusted host admission.
    /// Construction validates metadata, not authentication or authority.
    /// No credentials or caller-controlled diagnostics are accepted.
    /// </summary>
    public sealed class ServiceOperationMandateMutationActor
    {
        public SubjectReference Subject { get; }
        public Guid SessionId { get; }
        public ApplicationKey Application { get; }
        public string ClientId { get; }
        public string AuthenticationContextKey { get; }
        public string CorrelationId { get; }
        public DateTimeOffset ExpiresAt { get; }

        public ServiceOperationMandateMutationActor(SubjectReference subject, Guid sessionId, ApplicationKey application,
            string clientId, string authenticationContextKey, string correlationId, DateTimeOffset expiresAt)
        {
            ArgumentNullException.ThrowIfNull(subject);
            ArgumentNullException.ThrowIfNull(application);
            if (sessionId == Guid.Empty)
                throw new ArgumentException("A human session identifier is required.", nameof(sessionId));

            if (expiresAt.Offset != TimeSpan.Zero || expiresAt == DateTimeOffset.MinValue || expiresAt == DateTimeOffset.MaxValue)
                throw new ArgumentException("An exact human session expiry is required.", nameof(expiresAt));
            ExpiresAt = expiresAt;
            Subject = subject;
            SessionId = sessionId;
            Application = application;
            ClientId = BoundedIdentifier(clientId, 128, nameof(clientId));
            AuthenticationContextKey = BoundedIdentifier(authenticationContextKey, 64, nameof(authenticationContextKey));
            CorrelationId = BoundedIdentifier(correlationId, 64, nameof(correlationId));
        }

        private static string BoundedIdentifier(string value, int maximumLength, string name)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength || value.Any(char.IsControl))
                throw new ArgumentException("A bounded nonempty audit identifier is required.", name);
            return value;
        }

        public override string ToString() => "ServiceOperationMandateMutationActor [server-only human attribution]";
    }
}
