using api.Auth;
using api.BackgroundServices;
using api.Extensions;
using api.HealthChecks;
using api.Helpers;
using api.Interfaces;
using api.Middleware;
using api.Models;
using api.Repositories;
using api.Seeding;
using api.Services;
using api.UnitOfWork;
using Azure.Monitor.OpenTelemetry.AspNetCore; // NEW: requires the NuGet package, see walkthrough
using CardShop.Data;
using CardShop.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides; 
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Stripe;
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);

// NEW: send logs, request traces, and SQL / HTTP call timings to Application Insights.
// Only turned on when a connection string is configured. In Azure you set the
// APPLICATIONINSIGHTS_CONNECTION_STRING app setting; on your machine it is absent,
// so this is skipped and the app runs normally with no Azure resource needed.
if (!string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddOpenTelemetry().UseAzureMonitor();
}


builder.Services.AddControllers(options =>
{
    // No request body may exceed 1 MB. Without a limit, ASP.NET accepts up to about 30 MB
    // on every endpoint, including login and registration. An action that really needs more
    // (a future photo upload) can raise its own limit with [RequestSizeLimit(...)].
    // The fully qualified name is used because Program.cs doesn't import Microsoft.AspNetCore.Mvc.
    options.Filters.Add(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1_048_576));
});
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(option =>
{
    option.SwaggerDoc("v1", new OpenApiInfo { Title = "Demo API", Version = "v1" });
    option.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        In = ParameterLocation.Header,
        Description = "Please enter a valid token",
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        BearerFormat = "JWT",
        Scheme = "Bearer"
    });
    option.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type=ReferenceType.SecurityScheme,
                    Id="Bearer"
                }
            },
            new string[]{}
        }
    });
});

builder.Services.AddControllers().AddNewtonsoftJson(options =>
{
    options.SerializerSettings.ReferenceLoopHandling = Newtonsoft.Json.ReferenceLoopHandling.Ignore;
});

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        sqlOptions =>
        {
            sqlOptions.CommandTimeout(120); // Set command timeout to 120 seconds
            sqlOptions.EnableRetryOnFailure(
                maxRetryCount: 5, // Retry up to 5 times
                maxRetryDelay: TimeSpan.FromSeconds(10), // Wait 10 seconds between retries
                errorNumbersToAdd: null); // Retry on default transient errors
        });

    //options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
});

// add services for the connection string with Cloudinary
builder.Services.Configure<CloudinarySettings>(builder.Configuration.GetSection("CloudinarySettings"));

// services for identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequireUppercase = true;
    options.Password.RequiredLength = 10;
    options.SignIn.RequireConfirmedEmail = true; // make sure user confirms email before logging in

    // Without this, Identity does not check for a duplicate email. The unique index on Email
    // then rejects the insert with a database exception, which the user sees as a 500.
    // With it, registering an existing email is an ordinary validation error.
    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

builder.Services.AddAuthRateLimiting();

// NEW: forwarded headers, so the rate limiter sees the REAL visitor IP once this
// runs behind Azure's reverse proxy. Without this, every user would appear to
// come from the proxy's address and share one rate-limit bucket.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // X-Forwarded-For carries the visitor's IP; X-Forwarded-Proto says the original
    // request was HTTPS (Azure ends the TLS connection before it reaches the app).
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

    // By default the middleware only trusts these headers from the same machine.
    // Azure's proxy addresses aren't fixed, so we accept them from Azure's side.
    options.KnownIPNetworks.Clear();  
    options.KnownProxies.Clear();

    // ForwardLimit stays at its default of 1: only the LAST entry in X-Forwarded-For
    // (the one Azure's proxy added) is used. Anything a client puts earlier in the
    // header is ignored, which is what stops people faking their IP.
});

// add jwt scheme
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme =
    options.DefaultChallengeScheme =
    options.DefaultForbidScheme =
    options.DefaultScheme =
    options.DefaultSignInScheme =
    options.DefaultSignOutScheme = JwtBearerDefaults.AuthenticationScheme;
}).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = builder.Configuration["JWT:Issuer"],
        ValidateAudience = true,
        ValidAudience = builder.Configuration["JWT:Audience"],
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(
            System.Text.Encoding.UTF8.GetBytes(builder.Configuration["JWT:SigningKey"])
        ),

        RoleClaimType = ClaimTypes.Role,
        ClockSkew = TimeSpan.FromSeconds(30)
    };

    // Read token from HTTP-only cookie named "access_token"
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var token = context.Request.Cookies[AuthSession.AccessCookieName];
            if (!string.IsNullOrEmpty(token))
            {
                context.Token = token;
            }
            return Task.CompletedTask;
        },

        OnTokenValidated = async context =>
        {
            var services = context.HttpContext.RequestServices;
            var principal = context.Principal;

            var userId = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var stamp = principal?.FindFirstValue(AuthSession.SecurityStampClaim);

            if (userId == null || stamp == null)
            {
                context.Fail("Token is missing required claims.");
                return;
            }

            var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByIdAsync(userId);

            if (user == null || user.SecurityStamp != stamp || await userManager.IsLockedOutAsync(user))
            {
                context.Fail("Session is no longer valid.");
                return;
            }
        }
    };
});

builder.Services.AddMemoryCache(); // used by SetService to cache the public set list
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
});

// Health checks. The database check is tagged "ready" so the plain /health endpoint can
// stay independent of the database (see the mapping near the end of this file).
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: new[] { "ready" });

builder.Services.AddHostedService<OrderExpirationBackgroundService>();

// configuration for stripe
builder.Services.Configure<StripeSettings>(builder.Configuration.GetSection("Stripe"));
StripeConfiguration.ApiKey = builder.Configuration["Stripe:SecretKey"];

// configuration for services
builder.Services.AddScoped<ITokenService, api.Services.TokenService>();
builder.Services.AddScoped<IProductRepository, ProductRepository>();
builder.Services.AddScoped<IProductService, api.Services.ProductService>();
builder.Services.AddScoped<ICartService, CartService>();
builder.Services.AddScoped<ICartRepository, CartRepository>();
builder.Services.AddScoped<IPhotoService, PhotoService>();
builder.Services.AddScoped<IOrderRepository, OrderRepository>();
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<IAdminService, AdminRepository>();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<IUserAccountService, UserAccountService>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IRefreshTokenService, RefreshTokenService>();
//builder.Services.AddScoped<ITradeInService, TradeInService>();
//builder.Services.AddScoped<IAdminTradeInService, AdminTradeInService>();


builder.Services.AddHttpClient<ISetService, SetService>(client =>
{
    client.DefaultRequestHeaders.Add("User-Agent", "CardShopApp/1.0 (https://yourdomain.com)");
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});



// The browser origins allowed to call this API come from configuration (Cors:AllowedOrigins),
// so production uses your real site instead of localhost. In Azure, set them as
//   Cors__AllowedOrigins__0 = https://yourdomain.com
//   Cors__AllowedOrigins__1 = https://www.yourdomain.com   (if you use it)
// Origins have no trailing slash. A trailing one is removed here.
var allowedOrigins = (builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>())
    .Where(o => !string.IsNullOrWhiteSpace(o))
    .Select(o => o.Trim().TrimEnd('/'))
    .ToArray();

if (allowedOrigins.Length == 0)
{
    if (builder.Environment.IsDevelopment())
    {
        allowedOrigins = new[] { "http://localhost:5173" };
    }
    else
    {
        // Fail at startup with a clear message. A missing setting would otherwise show up
        // as a frontend that "can't reach the API", with nothing pointing to the cause.
        throw new InvalidOperationException(
            "Cors:AllowedOrigins is not configured. Set the app setting Cors__AllowedOrigins__0 to your site's address, " +
            "for example https://yourdomain.com.");
    }
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(allowedOrigins) // exact origins only, never "*" together with cookies
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials(); // Required for cookies
    });
});

var app = builder.Build();

ProductionConfigCheck.Validate(app.Configuration, app.Environment, app.Logger);

// Creates the first admin account if none exists (see AdminSeeder). Safe on every start.
await AdminSeeder.SeedAsync(app.Services);

// NEW: must be FIRST. It rewrites the visitor's IP from the X-Forwarded-For header,
// and everything below (the rate limiter, logging) should see the corrected value.
app.UseForwardedHeaders();

app.UseResponseCompression();

// HSTS tells browsers to use HTTPS only for this host from now on. It is skipped in
// development, because it would stick to localhost in your browser.
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// Basic security headers on every response. nosniff stops browsers guessing a response's
// content type; the others stop the API being embedded in a page or leaking URLs.
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseExceptionHandling();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseCors("AllowFrontend");
app.UseAuthentication();
app.UseRateLimiter(); // after authentication so per-user limits (order creation) know who is calling
app.UseAuthorization();

app.MapControllers();

// /health is a LIVENESS check: it runs no checks, so it answers Healthy whenever the app is
// responding. Point Azure's health probe here. It deliberately doesn't touch the database,
// because a database outage would then mark every instance unhealthy and could restart or
// remove perfectly working app servers.
// /health/ready also checks the database, for you to look at (or to alert on).
// Both are rate limited like the other public endpoints, since anyone can call them.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false })
    .RequireRateLimiting(RateLimitingExtensions.PublicReadsPolicy);

app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") })
    .RequireRateLimiting(RateLimitingExtensions.PublicReadsPolicy);


app.Run();