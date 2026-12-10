using IdentityAccess.Domain;

namespace IdentityAccess.Application.Security
{
    /// <summary>
    /// Exact human actor attribution derived from trusted host admission.
    /// Construction validates metadata, not authentication or authority.
    /// No credentials or caller-controlled diagnostics are accepted.
    /// </summary>
    public sealed class ServiceTokenRevocationActor
    {
        public SubjectReference Subject { get; }
        public Guid SessionId { get; }
        public ApplicationKey Application { get; }
        public string ClientId { get; }
        public string AuthenticationContextKey { get; }
        public string CorrelationId { get; }

        public ServiceTokenRevocationActor(SubjectReference subject, Guid sessionId, ApplicationKey application,
            string clientId, string authenticationContextKey, string correlationId)
        {
            ArgumentNullException.ThrowIfNull(subject);
            ArgumentNullException.ThrowIfNull(application);
            if (sessionId == Guid.Empty)
                throw new ArgumentException("A human session identifier is required.", nameof(sessionId));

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

        public override string ToString() => "ServiceTokenRevocationActor [server-only human attribution]";
    }
}
