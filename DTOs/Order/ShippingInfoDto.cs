using System.ComponentModel.DataAnnotations;

namespace api.DTOs.Order
{
    // Every field is REQUIRED and has a maximum length. Without limits, one request could
    // store a multi-megabyte "address" in the database (and send it on to Stripe), and
    // missing fields would only fail later, deep inside the order logic.
    //
    // [ApiController] checks these attributes before the controller action runs and
    // answers 400 automatically, so no extra code is needed in the controller or service.
    //
    // Values are trimmed as they are set, so "  Nashville " is stored as "Nashville",
    // and a whitespace-only value counts as missing.
    public class ShippingInfoDto
    {
        private string _fullName = string.Empty;
        private string _address = string.Empty;
        private string _city = string.Empty;
        private string _state = string.Empty;
        private string _postalCode = string.Empty;
        private string _country = "US";

        [Required(ErrorMessage = "Full name is required.")]
        [StringLength(100, ErrorMessage = "Full name must be 100 characters or fewer.")]
        public string FullName { get => _fullName; set => _fullName = value?.Trim() ?? string.Empty; }

        [Required(ErrorMessage = "Address is required.")]
        [StringLength(200, ErrorMessage = "Address must be 200 characters or fewer.")]
        public string Address { get => _address; set => _address = value?.Trim() ?? string.Empty; }

        [Required(ErrorMessage = "City is required.")]
        [StringLength(100, ErrorMessage = "City must be 100 characters or fewer.")]
        public string City { get => _city; set => _city = value?.Trim() ?? string.Empty; }

        // A two-letter code for US addresses ("TN"), but other countries use longer
        // region names, so only the length is limited.
        [Required(ErrorMessage = "State is required.")]
        [StringLength(50, ErrorMessage = "State must be 50 characters or fewer.")]
        public string State { get => _state; set => _state = value?.Trim() ?? string.Empty; }

        // Letters, digits, spaces and hyphens cover postal codes worldwide
        // ("37201", "37201-1234", "SW1A 1AA").
        [Required(ErrorMessage = "Postal code is required.")]
        [StringLength(20, ErrorMessage = "Postal code must be 20 characters or fewer.")]
        [RegularExpression(@"^[A-Za-z0-9][A-Za-z0-9 \-]*$", ErrorMessage = "Postal code contains invalid characters.")]
        public string PostalCode { get => _postalCode; set => _postalCode = value?.Trim() ?? string.Empty; }

        // Stripe requires a TWO-LETTER ISO country code ("US", "CA", "GB"). Anything else
        // would be accepted here but rejected by Stripe after stock was already reserved,
        // so it is refused up front.
        [Required(ErrorMessage = "Country is required.")]
        [RegularExpression(@"^[A-Za-z]{2}$", ErrorMessage = "Country must be a two-letter code such as US.")]
        public string Country { get => _country; set => _country = value?.Trim().ToUpperInvariant() ?? string.Empty; }
    }
}