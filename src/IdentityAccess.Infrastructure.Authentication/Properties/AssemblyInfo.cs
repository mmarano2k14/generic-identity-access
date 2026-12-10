using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("IdentityAccess.Tests")]

// The API host is the trusted composition root; no public infrastructure types are exposed.
[assembly: InternalsVisibleTo("IdentityAccess.Api")]
