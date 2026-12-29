using api.Models;
using CardShop.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CardShop.Data
{
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
    {
        // IConfiguration used to be injected here only to read the admin user's name and
        // password for HasData. That seeding now lives in AdminSeeder (see Seeding/), so
        // the context no longer needs it.
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        public DbSet<Product> Products { get; set; }
        public DbSet<CartItem> CartItems { get; set; }
        public DbSet<Order> Orders { get; set; }
        public DbSet<OrderItem> OrderItems { get; set; }
        public DbSet<Set> Sets { get; set; }
        public DbSet<RefreshToken> RefreshTokens { get; set; }

        //public DbSet<StoreCredit> StoreCredits { get; set; }
        //public DbSet<StoreCreditTransaction> StoreCreditTransactions { get; set; }
        //public DbSet<TradeIn> TradeIns { get; set; }
        //public DbSet<TradeInItem> TradeInItems { get; set; }

        public DbSet<CardDetail> CardDetails { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // ---------------------------------------
            // Seed Roles with FIXED IDs
            // (Fixed values with no secrets in them, so HasData is fine here. The admin
            // USER is no longer seeded here: it was built from a configuration password
            // hashed with a random salt, which made the model different on every build.)
            // ---------------------------------------
            const string ADMIN_ROLE_ID = "role-admin-001";
            const string USER_ROLE_ID = "role-user-001";

            var adminRole = new IdentityRole
            {
                Id = ADMIN_ROLE_ID,
                Name = "Admin",
                NormalizedName = "ADMIN",

                // FIXED on purpose. In .NET 10 a new IdentityRole gets a random ConcurrencyStamp,
                // which would make the seed data (and so the model) different on every build.
                ConcurrencyStamp = "5b9f2c1e-7a34-4d86-9c0b-0d1e2f3a4b01"
            };

            var userRole = new IdentityRole
            {
                Id = USER_ROLE_ID,
                Name = "User",
                NormalizedName = "USER",
                ConcurrencyStamp = "8e3a6d40-1c52-4f97-b2a8-6c7d8e9f0a02" // fixed, see the Admin role above
            };

            modelBuilder.Entity<IdentityRole>().HasData(adminRole, userRole);

            // ---------------------------------------
            // Relationships
            // ---------------------------------------
            modelBuilder.Entity<ApplicationUser>()
                .HasMany(u => u.CartItems)
                .WithOne(ci => ci.User)
                .HasForeignKey(ci => ci.UserId);

            // RESTRICT: a user who has orders cannot be deleted. Before, EF's default was to
            // cascade, which would have silently deleted a customer's whole order history
            // (financial records) along with the account. Account deletion will need to
            // anonymize the user instead of deleting the row.
            modelBuilder.Entity<ApplicationUser>()
                .HasMany(u => u.Orders)
                .WithOne(o => o.User)
                .HasForeignKey(o => o.UserId)
                .OnDelete(DeleteBehavior.Restrict);



            //modelBuilder.Entity<ApplicationUser>()
            //    .HasMany(u => u.TradeIns)
            //    .WithOne(t => t.User)
            //    .HasForeignKey(t => t.UserId);

            // One-to-one: User - StoreCredit
            //modelBuilder.Entity<ApplicationUser>()
            //    .HasOne(u => u.StoreCredit)
            //    .WithOne(sc => sc.User)
            //    .HasForeignKey<StoreCredit>(sc => sc.UserId)
            //    .OnDelete(DeleteBehavior.Cascade);

            //// One-to-many: StoreCredit - Transactions
            //modelBuilder.Entity<StoreCredit>()
            //    .HasMany(sc => sc.Transactions)
            //    .WithOne(t => t.StoreCredit)
            //    .HasForeignKey(t => t.StoreCreditId)
            //    .OnDelete(DeleteBehavior.Cascade);

            // One-to-many: TradeIn - Items
            //modelBuilder.Entity<TradeIn>()
            //    .HasMany(t => t.TradeInItems)
            //    .WithOne(i => i.TradeIn)
            //    .HasForeignKey(i => i.TradeInId)
            //    .OnDelete(DeleteBehavior.Cascade);

            //// add index for trade code
            //modelBuilder.Entity<TradeIn>()
            //    .HasIndex(t => t.TradeCode)
            //    .IsUnique();


            // Product relationships
            modelBuilder.Entity<Product>()
                .HasMany(p => p.CartItems)
                .WithOne(ci => ci.Product)
                .HasForeignKey(ci => ci.ProductId);

            // RESTRICT: a product that appears on any order line cannot be deleted. Before, the
            // default cascade would have deleted those lines from past orders. The application
            // already refuses with a 409 (ProductService.DeleteAsync); this makes the DATABASE
            // refuse too, so no other code path can erase order history.
            modelBuilder.Entity<Product>()
                .HasMany(p => p.OrderItems)
                .WithOne(oi => oi.Product)
                .HasForeignKey(oi => oi.ProductId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Product>()
                .HasOne(p => p.CardDetails)
                .WithOne(cd => cd.Product)
                .HasForeignKey<CardDetail>(cd => cd.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Product>()
                .HasOne(p => p.SealedProductDetails)
                .WithOne(sd => sd.Product)
                .HasForeignKey<SealedProductDetail>(sd => sd.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Product>()
                .HasOne(p => p.AccessoryDetails)
                .WithOne(ad => ad.Product)
                .HasForeignKey<AccessoryDetail>(ad => ad.ProductId)
                .OnDelete(DeleteBehavior.Cascade);


            // Order relationships
            modelBuilder.Entity<Order>()
                .HasMany(o => o.OrderItems)
                .WithOne(oi => oi.Order)
                .HasForeignKey(oi => oi.OrderId);



            // ---------------------------------------
            // Refresh tokens: looked up by hash on every refresh, and revoked by family or user.
            // ---------------------------------------
            modelBuilder.Entity<RefreshToken>(e =>
            {
                e.Property(r => r.TokenHash).HasMaxLength(64);
                e.Property(r => r.SecurityStamp).HasMaxLength(200);
                e.HasIndex(r => r.TokenHash).IsUnique();
                e.HasIndex(r => r.FamilyId);
                e.HasIndex(r => new { r.UserId, r.ExpiresAt });

                // Deleting a user removes their refresh tokens with them.
                e.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            });

            // ---------------------------------------
            // Indexes & Constraints
            // ---------------------------------------
            modelBuilder.Entity<ApplicationUser>()
                .HasIndex(u => u.Email)
                .IsUnique();

            modelBuilder.Entity<CartItem>()
                .HasIndex(ci => new { ci.UserId, ci.ProductId })
                .IsUnique();

            // Browsing by set. SQL Server cannot index nvarchar(max), which is what a string
            // column is by default, so each indexed text column gets a maximum length.
            modelBuilder.Entity<CardDetail>(e =>
            {
                e.Property(cd => cd.SetName).HasMaxLength(200);
                e.HasIndex(cd => cd.SetName);
            });

            modelBuilder.Entity<SealedProductDetail>(e =>
            {
                e.Property(sd => sd.SetName).HasMaxLength(200);
                e.HasIndex(sd => sd.SetName);
            });

            // The main product-list filters and sort (category, price).
            modelBuilder.Entity<Product>()
                .HasIndex(p => new { p.ProductCategory, p.Price });

            // One row per Scryfall set code. This is what stops two simultaneous syncs
            // from inserting duplicates (the in-process lock only covers one server).
            modelBuilder.Entity<Set>(e =>
            {
                e.Property(s => s.Code).HasMaxLength(20);
                e.HasIndex(s => s.Code).IsUnique();
            });

            modelBuilder.Entity<Order>(e =>
            {
                // The Stripe webhook looks orders up by PaymentIntentId, and each PaymentIntent
                // belongs to exactly one order. On SQL Server, EF makes a unique index on a
                // nullable column ignore NULLs, so orders without a PaymentIntent are fine.
                e.Property(o => o.PaymentIntentId).HasMaxLength(255);
                e.HasIndex(o => o.PaymentIntentId).IsUnique();

                // The expiration sweep: "Pending orders older than X".
                e.HasIndex(o => new { o.Status, o.CreatedDate });

                // "How many unpaid orders does this user have" and "this user's orders".
                e.HasIndex(o => new { o.UserId, o.Status });
            });

            // ---------------------------------------
            // Decimal precision
            // ---------------------------------------
            modelBuilder.Entity<Product>()
                .Property(p => p.Price)
                .HasColumnType("decimal(18,2)");

            modelBuilder.Entity<Order>()
                .Property(o => o.TotalAmount)
                .HasColumnType("decimal(18,2)");

            modelBuilder.Entity<OrderItem>()
                .Property(oi => oi.UnitPrice)
                .HasColumnType("decimal(18,2)");

            //modelBuilder.Entity<TradeInItem>()
            //    .Property(ti => ti.EstimatedUnitValue)
            //    .HasColumnType("decimal(18,2)");

            //modelBuilder.Entity<StoreCredit>()
            //    .Property(sc => sc.CurrentBalance)
            //    .HasColumnType("decimal(18,2)");

            //modelBuilder.Entity<StoreCreditTransaction>()
            //    .Property(t => t.ChangeAmount)
            //    .HasColumnType("decimal(18,2)");
        }
    }
}
