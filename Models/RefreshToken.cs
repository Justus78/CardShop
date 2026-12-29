namespace api.Models
{
    // One row per refresh token that has been issued. The token itself is NEVER stored,
    // only its SHA-256 hash, so a copy of the database can't be used to log in.
    //
    // Tokens are grouped into a FAMILY: a login starts a family, and every refresh
    // replaces the current token with a new one in the same family. The family is one
    // "device session". If an already-used token shows up again, someone is replaying a
    // stolen copy, and the whole family is revoked.
    public class RefreshToken
    {
        public int Id { get; set; }

        public string UserId { get; set; } = default!;

        // SHA-256 of the token, as 64 hex characters. Unique.
        public string TokenHash { get; set; } = default!;

        public Guid FamilyId { get; set; }

        // The user's SecurityStamp when this token was issued. If the stamp has changed
        // since (password reset, "log out everywhere"), the token is refused.
        public string SecurityStamp { get; set; } = default!;

        public DateTime CreatedAt { get; set; }

        // After this the token is useless: idle limit, capped by the family's absolute limit.
        public DateTime ExpiresAt { get; set; }

        // When the user originally logged in. Copied to every token in the family; drives
        // the absolute session cap.
        public DateTime FamilyStartedAt { get; set; }

        // Set when this token has been exchanged for a new one. A token with UsedAt set
        // must never be accepted again.
        public DateTime? UsedAt { get; set; }

        // Set when the token (or its whole family) was revoked: logout, theft detection.
        public DateTime? RevokedAt { get; set; }
    }
}
