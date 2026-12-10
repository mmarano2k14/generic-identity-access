namespace IdentityAccess.Domain
{
    /// <summary>Administrative lifecycle metadata for a non-human identity.</summary>
    public enum ServicePrincipalStatus
    {
        /// <summary>Registration exists, but is not activated.</summary>
        Pending = 1,
        /// <summary>Registration is administratively active; this is not a permission.</summary>
        Active = 2,
        /// <summary>Registration is suspended.</summary>
        Suspended = 3,
        /// <summary>Registration is retired.</summary>
        Retired = 4
    }
}
