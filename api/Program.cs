using System.Security.Claims;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using QuestPDF.Infrastructure;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// ---------- Database ----------
// One shared, pooled connection source for the whole app.
var connectionString = builder.Configuration.GetConnectionString("Sotokoi")
    ?? throw new InvalidOperationException("ConnectionStrings:Sotokoi is not set.");
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
// Map snake_case columns (tap_id) to C# properties (TapId) automatically.
Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;

// ---------- Logins (JWT) ----------
var jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("Jwt:Key is not set.");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
{
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        NameClaimType = ClaimTypes.Name,
        RoleClaimType = ClaimTypes.Role,
        ClockSkew = TimeSpan.FromMinutes(2)
    };
    // Checked on every request: a suspended, removed or demoted member loses access at once,
    // even if their login token has not expired yet.
    o.Events = new JwtBearerEvents
    {
        OnTokenValidated = async ctx =>
        {
            var idText = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var claimedRole = ctx.Principal?.FindFirstValue(ClaimTypes.Role);
            if (!int.TryParse(idText, out var uid)) { ctx.Fail("Bad token."); return; }
            var source = ctx.HttpContext.RequestServices.GetRequiredService<NpgsqlDataSource>();
            await using var conn = await source.OpenConnectionAsync();
            var role = await conn.ExecuteScalarAsync<string?>(
                "SELECT role FROM users WHERE user_id = @uid AND active", new { uid });
            if (role is null || role != claimedRole) ctx.Fail("Account not active.");
        }
    };
});
builder.Services.AddAuthorization();

// ---------- Application services ----------
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<RegisterService>();
builder.Services.AddScoped<ImportService>();
builder.Services.AddScoped<TapService>();
builder.Services.AddScoped<PeriodService>();
builder.Services.AddScoped<ReadingService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<DisconnectionService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<DocumentService>();
builder.Services.AddScoped<EmailService>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddScoped<DeletionService>();

builder.Services.AddControllers();
QuestPDF.Settings.License = LicenseType.Community;

var app = builder.Build();

// Turns AppException (and unexpected errors) into clean JSON error messages.
app.UseMiddleware<ErrorHandlingMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/api/health", () => "ok");

app.Run();
