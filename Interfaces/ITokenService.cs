using CardShop.Models;

namespace api.Interfaces
{
    public interface ITokenService
    {
        // Creates the short-lived ACCESS token (JWT). Refresh tokens are handled by
        // IRefreshTokenService.
        Task<string> CreateToken(ApplicationUser user);
    }
}
