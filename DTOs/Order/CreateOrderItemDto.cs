using System.ComponentModel.DataAnnotations;

namespace api.DTOs.Order
{
    public class CreateOrderItemDto
    {
        [Range(1, int.MaxValue, ErrorMessage = "ProductId is invalid.")]
        public int ProductId { get; set; }

        // At least 1, and a sane upper bound per line (the stock check still decides
        // what is actually available).
        [Range(1, 100, ErrorMessage = "Quantity must be between 1 and 100.")]
        public int Quantity { get; set; }

        // UnitPrice and ProductName were removed on purpose. The server looks up
        // each product's real price from the database, so the client can no longer
        // choose what it pays. (Extra JSON fields a client still sends are ignored.)
    }
}