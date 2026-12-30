using System.ComponentModel.DataAnnotations;

namespace api.DTOs.Account
{
    // IValidatableObject lets the DTO check rules that involve MORE THAN ONE field
    // (here: the two email boxes must match). It only runs after every single-field
    // attribute below has passed, so Validate() can assume the fields are present.
    public class RegisterDto : IValidatableObject
    {
        private string _username = string.Empty;
        private string _emailAddress = string.Empty;
        private string _confirmEmailAddress = string.Empty;

        // Identity decides which characters are allowed in a username and rejects the rest
        // with a clear message. These limits just keep the size sensible.
        [Required(ErrorMessage = "Username is required.")]
        [StringLength(30, MinimumLength = 3, ErrorMessage = "Username must be between 3 and 30 characters.")]
        public string Username { get => _username; set => _username = value?.Trim() ?? string.Empty; }

        [Required(ErrorMessage = "Email address is required.")]
        [EmailAddress(ErrorMessage = "Email address is not valid.")]
        [StringLength(254, ErrorMessage = "Email address must be 254 characters or fewer.")]
        public string EmailAddress { get => _emailAddress; set => _emailAddress = value?.Trim() ?? string.Empty; }

        // The second email box. Catches typos at sign-up, which is the main reason an
        // account never gets verified.
        [Required(ErrorMessage = "Please confirm your email address.")]
        public string ConfirmEmailAddress { get => _confirmEmailAddress; set => _confirmEmailAddress = value?.Trim() ?? string.Empty; }

        // The strength rules (length, digit, symbol...) are enforced by Identity. The upper
        // limit stops someone submitting a multi-megabyte "password" that the server would
        // then have to hash, which is a cheap way to burn CPU.
        [Required(ErrorMessage = "Password is required.")]
        [StringLength(128, ErrorMessage = "Password must be 128 characters or fewer.")]
        public string Password { get; set; } = string.Empty;

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            // Email addresses are not case-sensitive, so Bob@x.com and bob@x.com match.
            if (!string.Equals(EmailAddress, ConfirmEmailAddress, StringComparison.OrdinalIgnoreCase))
            {
                yield return new ValidationResult(
                    "Email addresses do not match.",
                    new[] { nameof(ConfirmEmailAddress) });
            }
        }
    }
}