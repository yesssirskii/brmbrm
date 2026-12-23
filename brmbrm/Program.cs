using System.Text.Json.Serialization;
using System.Text.Json;
using System.Threading.RateLimiting;
using BrmBrm.Common;
using BrmBrm.Controllers;
using BrmBrm.Data;
using BrmBrm.Interfaces;
using BrmBrm.Models;
using BrmBrm.Models.Enums;
using BrmBrm.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// The Dev profile on your Mac reads the Dev database and signing key from its own user secrets
// (`dotnet user-secrets set ... --id brmbrm-api-dev`), kept apart from Local's so Local never touches Dev data.
// On Railway the file doesn't exist and the same settings come from its variables.
if (builder.Environment.IsEnvironment("Dev"))
    config.AddUserSecrets("brmbrm-api-dev");

// ---- Database ----
builder.Services.AddDbContext<AppDbContext>(options => options
    .UseNpgsql(config.GetConnectionString("Default"))
    .UseSnakeCaseNamingConvention());

// ---- Options ----
builder.Services.Configure<JwtOptions>(config.GetSection(JwtOptions.SectionName));
builder.Services.Configure<RideOptions>(config.GetSection(RideOptions.SectionName));
builder.Services.Configure<EmailOptions>(config.GetSection(EmailOptions.SectionName));
builder.Services.Configure<StripeOptions>(config.GetSection(StripeOptions.SectionName));
builder.Services.Configure<PayoutOptions>(config.GetSection(PayoutOptions.SectionName));
builder.Services.Configure<AppleMapsOptions>(config.GetSection(AppleMapsOptions.SectionName));
builder.Services.Configure<ApnsOptions>(config.GetSection(ApnsOptions.SectionName));
var jwt = config.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwt.SigningKey) || jwt.SigningKey.Length < 32)
    throw new InvalidOperationException("Jwt:SigningKey must be set and at least 32 characters long.");

// Production must never run on the fake/logging fallbacks, and Stripe keys must come from one mode.
var configCheck = StartupConfigCheck.Check(config, builder.Environment.EnvironmentName);
if (configCheck.Errors.Count > 0)
    throw new InvalidOperationException("Configuration problems:\n- " + string.Join("\n- ", configCheck.Errors));

// ---- Auth ----
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false; // keep "sub" and "role" as they are in the token
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = TokenService.GetSigningKey(jwt),
            NameClaimType = "sub",
            RoleClaimType = "role",
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        // Access tokens last 15 minutes, so check on every request that the account still exists and
        // isn't banned. Otherwise a deleted or banned user could keep going until their token ran out.
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var userId = context.Principal!.GetUserId();
                if (!await db.Users.AnyAsync(u => u.Id == userId && u.DeletedAt == null && u.BannedAt == null, context.HttpContext.RequestAborted))
                    context.Fail("This account is no longer active.");
            },
        };
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Rider, p => p.RequireRole(nameof(UserRole.JoyRider)))
    .AddPolicy(Policies.Driver, p => p.RequireRole(nameof(UserRole.JoyDriver)))
    .AddPolicy(Policies.Admin, p => p.RequireRole(nameof(UserRole.Admin)));

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var permitsPerMinute = config.GetValue("RateLimiting:AuthPermitsPerMinute", 10);
    options.AddPolicy(AuthController.RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permitsPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

// ---- API plumbing ----
// Enums go over the wire as camelCase strings ("joyRider", "awaitingPayment"), which map
// straight onto Swift enums with String raw values. Set for both MVC and the OpenAPI generator.
builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "BrmBrm API";
        document.Info.Description = "Log in via /api/auth/login, then click Authorize and paste the accessToken.";
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
        };
        return Task.CompletedTask;
    });
    // Only endpoints that need a token get the lock icon in Swagger/Scalar.
    options.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
            operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = [] }];
        return Task.CompletedTask;
    });
});

// ---- App services ----
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<IFileStorage, LocalFileStorage>();
// Real card payments once a Stripe secret key is set; otherwise every payment succeeds at once (handy on Local).
var stripeSecretKey = config[$"{StripeOptions.SectionName}:SecretKey"];
if (string.IsNullOrWhiteSpace(stripeSecretKey))
{
    builder.Services.AddSingleton<IPaymentProvider, FakePaymentProvider>();
}
else
{
    builder.Services.AddSingleton<Stripe.IStripeClient>(new Stripe.StripeClient(stripeSecretKey));
    builder.Services.AddSingleton<IPaymentProvider, StripePaymentProvider>();
}
// Real iPhone pushes once an APNs key is set; otherwise they're written to the log.
if (config.GetSection(ApnsOptions.SectionName).Get<ApnsOptions>() is { IsConfigured: true })
    builder.Services.AddHttpClient<IPushSender, ApnsPushSender>(http =>
    {
        http.Timeout = TimeSpan.FromSeconds(10);
        http.DefaultRequestVersion = System.Net.HttpVersion.Version20;
        http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
    });
else
    builder.Services.AddSingleton<IPushSender, LoggingPushSender>();
builder.Services.AddMemoryCache();
// Real driving routes (destination ride prices) once an Apple Maps key is set; otherwise a straight-line estimate.
if (config.GetSection(AppleMapsOptions.SectionName).Get<AppleMapsOptions>() is { IsConfigured: true })
    builder.Services.AddHttpClient<IRouteService, AppleMapsRouteService>(http => http.Timeout = TimeSpan.FromSeconds(10));
else
    builder.Services.AddSingleton<IRouteService, FakeRouteService>();
// Real emails once a Resend key is set; otherwise they're written to the log.
if (string.IsNullOrWhiteSpace(config[$"{EmailOptions.SectionName}:ResendApiKey"]))
    builder.Services.AddSingleton<IEmailSender, LoggingEmailSender>();
else
    builder.Services.AddHttpClient<IEmailSender, ResendEmailSender>(http => http.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<EmailQueue>();
builder.Services.AddSingleton<AlertService>();
// Not behind BackgroundJobs:Enabled: emails must go out even where the ride jobs are switched off.
builder.Services.AddHostedService<EmailDispatcher>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<DriverService>();
builder.Services.AddScoped<CarService>();
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddScoped<ScheduleService>();
builder.Services.AddScoped<RideService>();
builder.Services.AddScoped<PayoutService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<BlockService>();
builder.Services.AddScoped<ReportService>();
if (config.GetValue("BackgroundJobs:Enabled", true))
    builder.Services.AddHostedService<RideExpiryWorker>();

var app = builder.Build();
foreach (var warning in configCheck.Warnings)
    app.Logger.LogWarning("Configuration: {Warning}", warning);

// Each environment switches these on in its appsettings.{Environment}.json (Local and Dev both do).
if (config.GetValue<bool>("Database:MigrateOnStartup") || config.GetValue<bool>("Database:SeedDemoData"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (config.GetValue<bool>("Database:MigrateOnStartup"))
        await db.Database.MigrateAsync();
    if (config.GetValue<bool>("Database:SeedDemoData"))
        await DevSeeder.SeedAsync(db, scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>(),
            config["Database:DemoPassword"], app.Logger);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
    // Not for /health: a healthcheck inside Railway may use plain HTTP and expects a 200.
    app.UseWhen(http => !http.Request.Path.StartsWithSegments("/health"), branch => branch.UseHttpsRedirection());

app.UseStaticFiles(); // serves wwwroot/uploads
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(); // interactive API docs at /scalar
    app.UseSwaggerUI(options =>  // and the classic Swagger UI at /swagger, same OpenAPI document
    {
        options.SwaggerEndpoint("/openapi/v1.json", "BrmBrm API v1");
        options.DocumentTitle = "BrmBrm API";
        options.EnablePersistAuthorization(); // keep the pasted token across page reloads
    });
}

app.MapControllers();

app.Run();

public partial class Program;
