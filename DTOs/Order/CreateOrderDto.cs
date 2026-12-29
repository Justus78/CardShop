using System.ComponentModel.DataAnnotations;

namespace api.DTOs.Order
{
    // What the client sends to start checkout. Only what the server cannot work out for
    // itself belongs here: which products, how many, and where to ship. Prices, totals,
    // the payment provider and the PaymentIntent id are all decided by the server, so
    // they were removed (before, a client could send them and they just sat unused).
    // Extra JSON fields a client still sends are ignored.
    public class CreateOrderDto
    {
        // 1 to 50 lines. An empty cart, or thousands of lines, is rejected with a 400
        // before any stock is touched.
        [Required(ErrorMessage = "Items are required.")]
        [MinLength(1, ErrorMessage = "An order must contain at least one item.")]
        [MaxLength(50, ErrorMessage = "An order can contain at most 50 different items.")]
        public List<CreateOrderItemDto> Items { get; set; } = new();

        // [Required] covers an explicit null; the field rules inside ShippingInfoDto cover
        // a missing or empty object (the default below has empty fields, which fail them).
        [Required(ErrorMessage = "Shipping information is required.")]
        public ShippingInfoDto ShippingInfo { get; set; } = new();
    }
}