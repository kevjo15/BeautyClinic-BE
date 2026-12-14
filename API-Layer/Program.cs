using Infrastructure_Layer;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Microsoft.AspNetCore.Identity;
using Application_Layer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.OpenApi.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.Security.Claims;
using API_Layer.Health;
using API_Layer.Hubs;
using API_Layer.Middleware;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using API_Layer.Notifications;
using API_Layer.Workers;
using API_Layer.Tenancy;
using Application_Layer.Interfaces;
using Microsoft.EntityFrameworkCore;
using Infrastructure_Layer.Notifications;
using Infrastructure_Layer.Tenancy;
using Serilog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, config) =>
{
    config
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
});

// Application- och Infrastructure-lagrens tjänster
builder.Services.AddApplicationLayer();
builder.Services.AddInfrastructureLayer(builder.Configuration);

// JWT-inställningar från konfigurationen
var jwtSettings = builder.Configuration.GetSection("JwtSettings");
var jwtSecret = jwtSettings["Secret"] ?? throw new InvalidOperationException("JwtSettings:Secret is missing.");
if (string.IsNullOrWhiteSpace(jwtSettings["RefreshTokenPepper"]))
{
    throw new InvalidOperationException("JwtSettings:RefreshTokenPepper must be configured.");
}
var key = Encoding.ASCII.GetBytes(jwtSecret);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtSettings["Issuer"],
        ValidAudience = jwtSettings["Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(key),
        ClockSkew = TimeSpan.Zero
    };
});

var tokenValidationParameters = new TokenValidationParameters
{
    ValidateIssuer = true,
    ValidateAudience = true,
    ValidateLifetime = true,
    ValidateIssuerSigningKey = true,
    ValidIssuer = jwtSettings["Issuer"],
    ValidAudience = jwtSettings["Audience"],
    IssuerSigningKey = new SymmetricSecurityKey(key),
    ClockSkew = TimeSpan.Zero
};
builder.Services.AddSingleton(tokenValidationParameters);

builder.Services.AddAuthorization(options =>
{
    // Fail closed: endpoints without an explicit [AllowAnonymous] declaration
    // require an authenticated user even if an [Authorize] attribute is missed.
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

builder.Services.AddDefaultIdentity<ApplicationUser>(options => options.SignIn.RequireConfirmedAccount = false)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ElsaBeautyDbContext>()
    .AddDefaultTokenProviders();

builder.Services.AddRateLimiting(builder.Configuration);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSingleton<BusinessScopeSelectionCookie>();

builder.Services.AddSignalR(options =>
{
    options.AddFilter<BusinessScopeHubFilter>();
}).AddJsonProtocol(options =>
{
    options.PayloadSerializerOptions.PropertyNamingPolicy = null;
});

// Tillåtna origins kommer från konfigurationen (Cors:AllowedOrigins) så att
// produktion inte behöver kodändringar när frontend-adressen ändras.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? new[]
    {
        "http://localhost:5173",
        "http://localhost:5174",
        "https://zealous-moss-037161903.2.azurestaticapps.net"
    };

builder.Services.AddCors(options =>
{
    // Samma origin-lista för API-anrop och SignalR-hubbar — aldrig öppen för alla.
    options.AddPolicy("SignalRPolicy", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

builder.Services.AddApplicationInsightsTelemetry();
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);
builder.Services.AddScoped<BookingRequestDispatcher>();
builder.Services.AddScoped<IBusinessScopeDispatcher>(services => services.GetRequiredService<BookingRequestDispatcher>());
builder.Services.AddScoped<SignalRNotificationService>();
builder.Services.AddSingleton<QueuedNotificationService>();
builder.Services.AddSingleton<INotificationService>(services =>
    services.GetRequiredService<QueuedNotificationService>());
builder.Services.AddSingleton<IBusinessScopeExecutionScopeFactory, BusinessScopeExecutionScopeFactory>();
builder.Services.AddSingleton<BookingReminderRunCoordinator>();

// Bakgrundsjobb: bokningspåminnelser (se Reminders-sektionen i konfigurationen)
builder.Services.AddHostedService<BookingReminderWorker>();
builder.Services.AddHostedService<NotificationDeliveryWorker>();
builder.Services.AddHostedService<NotificationOutboxWorker>();
builder.Services.AddHostedService<AuditRetentionWorker>();

// SignalR skickar JWT som query-parameter vid websocket-anslutning
builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
{
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;

            if (!string.IsNullOrEmpty(accessToken) &&
                (path.StartsWithSegments("/chatHub") || path.StartsWithSegments("/notificationHub")))
            {
                context.Token = accessToken;
            }
            return Task.CompletedTask;
        }
    };
});

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ElsaBeauty API",
        Version = "v1",
        Description = "Boknings-API för ElsaBeauty — tjänster, bokningar, chatt och notifikationer."
    });

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        In = ParameterLocation.Header,
        Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT"
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement {
    {
        new OpenApiSecurityScheme
        {
            Reference = new OpenApiReference
            {
                Type = ReferenceType.SecurityScheme,
                Id = "Bearer"
            }
        },
        Array.Empty<string>()
    }
    });
});


var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
    await DatabaseMigrationSafety.EnsureKnownHistoryAsync(db);
    await db.Database.MigrateAsync();

    // ADR 0023: driftsättningen tillhör exakt en klinik. Den skapas här om den
    // saknas, så en ny klinik kommer upp genom konfiguration i stället för genom
    // en kodändring. Körningen är idempotent och rör aldrig befintliga rader.
    await scope.ServiceProvider
        .GetRequiredService<DeploymentProvisioner>()
        .EnsureProvisionedAsync();
}

// Seed data
await app.Services.SeedDataAsync();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseSerilogRequestLogging();

app.UseErrorHandlingMiddleware();

app.UseRateLimiter();

app.UseHttpsRedirection();

// Enable serving static files
app.UseStaticFiles();

app.UseCors("AllowFrontend");

app.UseAuthentication();

app.UseBusinessScope();

app.UseAuthorization();

app.MapControllers();
app.MapHub<ChatHub>("/chatHub", options => options.CloseOnAuthenticationExpiration = true)
    .RequireCors("SignalRPolicy");
app.MapHub<NotificationHub>("/notificationHub", options => options.CloseOnAuthenticationExpiration = true)
    .RequireCors("SignalRPolicy");

// Liveness: processen svarar — inga externa beroenden (Predicate filtrerar bort allt).
// Readiness: databasen nåbar. Anonyma med avsikt (probes har inga credentials);
// de passerar inte BusinessScopeMiddleware och rör ingen affärsdata.
app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false })
    .AllowAnonymous();
app.MapHealthChecks("/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();

app.Run();

// Exposes the minimal-host entry point to WebApplicationFactory without changing runtime behavior.
public partial class Program
{
}
