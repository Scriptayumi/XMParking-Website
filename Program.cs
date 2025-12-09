using Microsoft.AspNetCore.Authentication.Cookies;
using XMParking.Data;
using XMParking.Services;
using XMParking.Hubs; // Add this for SignalR
using MongoDB.Driver;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Linq;

var builder = WebApplication.CreateBuilder(args);

// Add services
builder.Services.AddRazorPages();
builder.Services.AddControllersWithViews();

// Database - MongoDB
var mongoConnectionString = builder.Configuration["MongoSettings:ConnectionString"]
    ?? builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "mongodb://localhost:27017";

builder.Services.AddSingleton<IMongoClient>(sp => new MongoClient(mongoConnectionString));
builder.Services.AddScoped<ApplicationDbContext>();

// Email Service - CRITICAL!
builder.Services.AddScoped<IEmailSender, EmailSender>();

// SignalR for real-time notifications
builder.Services.AddSignalR();

// Session (for TempData)
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

// Authentication
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/LogIn";        // Make sure this matches your Login page
        options.LogoutPath = "/Logout";
        options.AccessDeniedPath = "/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
    })
    .AddGoogle(options =>
    {
        // Only add Google if you have the ClientId and ClientSecret configured
        options.ClientId = builder.Configuration["Authentication:Google:ClientId"];
        options.ClientSecret = builder.Configuration["Authentication:Google:ClientSecret"];
    });

// Authorization
builder.Services.AddAuthorization();

var app = builder.Build();

// Seed default admin account if not present (safe provider-side check)
using (var scope = app.Services.CreateScope())
{
    try
    {
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("Startup");

        // Test MongoDB connectivity (best-effort)
        try
        {
            var client = services.GetRequiredService<IMongoClient>();
            // simple call to trigger connection
            var _ = client.ListDatabaseNames();
        }
        catch (Exception ex)
        {
            var logger2 = services.GetService<ILoggerFactory>()?.CreateLogger("MongoInit");
            logger2?.LogWarning(ex, "Unable to reach MongoDB at startup. Some features may be unavailable.");
        }

        var adminEmail = "admin@gmail.com";

        // Fetch existing users client-side to avoid Mongo LINQ translation problems
        var users = db.Users.AsQueryable().ToList();
        var existingAdmin = users.FirstOrDefault(u => string.Equals(u.Email?.Trim(), adminEmail, StringComparison.OrdinalIgnoreCase));

        if (existingAdmin == null)
        {
            // Compute salted hash - same as Register/LogIn
            string password = "admin123";
            string salt = "XMParking_Salt_2024";
            using var sha256 = SHA256.Create();
            var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(password + salt));
            string hash = Convert.ToBase64String(bytes);

            var adminUser = new XMParking.Models.User
            {
                FullName = "Administrator",
                Email = adminEmail,
                PasswordHash = hash,
                Role = "Admin",
                IsActive = true,
                CreatedDate = DateTime.UtcNow,
                LastLogin = null
            };

            db.Users.Add(adminUser);
            // db.SaveChanges() is a no-op for our Mongo context, Add already inserted the document.
            logger?.LogInformation("Default admin user created: {Email}", adminEmail);
        }
        else
        {
            logger?.LogInformation("Admin user already exists: {Email}", adminEmail);
        }
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("Startup");
        logger?.LogError(ex, "Error seeding admin user");
    }
}

// Configure pipeline
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

// Cache control middleware
app.Use(async (context, next) =>
{
    context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
    context.Response.Headers["Pragma"] = "no-cache";
    context.Response.Headers["Expires"] = "0";
    await next();
});

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();

// IMPORTANT: Authentication and Authorization must be in this order
app.UseAuthentication();
app.UseAuthorization();

app.UseSession();

// Map SignalR hub
app.MapHub<NotificationHub>("/notificationHub");

app.MapRazorPages();
app.MapControllers();

app.Run();