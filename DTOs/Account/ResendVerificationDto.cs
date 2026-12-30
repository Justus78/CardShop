using System.ComponentModel.DataAnnotations;

namespace api.DTOs.Account
{
    public class ResendVerificationDto
    {
        [Required(ErrorMessage = "Email is required.")]
        [EmailAddress(ErrorMessage = "Email is not valid.")]
        [StringLength(254, ErrorMessage = "Email must be 254 characters or fewer.")]
        public string Email { get; set; } = string.Empty;
    }
}