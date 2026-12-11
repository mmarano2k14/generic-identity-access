using IdentityAccess.Api;
using IdentityAccess.Api.Diagnostics;
using IdentityAccess.Api.Http;
using IdentityAccess.Api.Observability;
using IdentityAccess.Api.Security;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.ConfigurationRouting;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Mfa.Totp;
using IdentityAccess.Mfa.Recovery;
using IdentityAccess.Mfa.WebAuthn;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
{
    throw new InvalidOperationException(
        "This foundation build may run only in Development or Testing. Production security is not implemented.");
}

// An explicitly selected local JSON deployment profile is loaded before registrations.
var localConfigurationPath = builder.Configuration["local-config"];
var useLocalConfiguration = !string.IsNullOrWhiteSpace(localConfigurationPath);
if (useLocalConfiguration)
{
    if (!builder.Environment.IsDevelopment() || !Path.IsPathFullyQualified(localConfigurationPath!))
        throw new InvalidOperationException("Local configuration requires Development and an absolute file path.");

    // Reject mixed application configuration sources, including indexed array overrides.
    if (Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(key =>
        key.StartsWith("IdentityAccess__", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("IdentityAccess:", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("CUSTOMCONNSTR_", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("SQLCONNSTR_", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("SQLAZURECONNSTR_", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("MYSQLCONNSTR_", StringComparison.OrdinalIgnoreCase)))
        throw new InvalidOperationException("Remove conflicting application configuration overrides before using local JSON configuration.");

    var localConfiguration = new ConfigurationBuilder()
        .AddJsonFile(localConfigurationPath!, optional: false, reloadOnChange: false)
        .Build();
    builder.Configuration.AddConfiguration(localConfiguration);

    // Configuration providers merge arrays by index. Do not inherit stale IdentityAccess
    // settings or connection strings from appsettings, user secrets or other providers.
    if (builder.Configuration.AsEnumerable().Any(pair => pair.Value is not null &&
        (pair.Key.StartsWith("IdentityAccess:", StringComparison.OrdinalIgnoreCase) ||
         pair.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)) &&
        !string.Equals(pair.Value, localConfiguration[pair.Key], StringComparison.Ordinal)))
        throw new InvalidOperationException("Local JSON configuration must supply all active IdentityAccess and connection settings.");
}

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddControllers();
builder.Services.AddSingleton<IdentityAccess.Api.Oidc.IOidcLocalSessionResolver, IdentityAccess.Api.Oidc.OidcLocalSessionResolver>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.OpenApiInfo
    {
        Title = "Generic Identity & Access API",
        Version = "v1",
        Description = "Controller-based Identity & Access API with fail-closed local authentication and optional external RBAC administration authorization."
    });
});
builder.Services.AddIdentityAccessConfigurationRouting(
    builder.Configuration.GetSection("IdentityAccess:Routing"),
    builder.Environment.ContentRootPath);
builder.Services.AddIdentityAccessPostgreSql(
    builder.Configuration.GetSection("IdentityAccess:PostgreSql"),
    useLocalConfiguration ? builder.Configuration.GetSection("ConnectionStrings") : null);
builder.AddOrganizationDirectory(useLocalConfiguration);
builder.AddIdentityAdministration();
builder.Services.AddIdentityAccessAuthentication(
    builder.Configuration.GetSection("IdentityAccess:Authentication"),
    builder.Environment.ContentRootPath);
builder.Services.AddIdentityAccessTotpProvider(
    builder.Configuration.GetSection("IdentityAccess:Mfa:Totp"));
builder.Services.AddIdentityAccessRecoveryProvider(
    builder.Configuration.GetSection("IdentityAccess:Mfa:Recovery"));
builder.Services.AddIdentityAccessWebAuthnProvider(
    builder.Configuration.GetSection("IdentityAccess:Mfa:WebAuthn"));
builder.AddIdentityAdministrationAuthorization();
builder.AddIdentityApiFeatures();
builder.AddIdentityAdministrationSecurity();
builder.AddServiceIdentityPreparation();
builder.AddIdentityAccessDiagnostics();

var app = builder.Build();
using (var preparationTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(120)))
{
    await app.PrepareServiceIdentityAsync(preparationTimeout.Token);
}
app.UseMiddleware<CorrelationMiddleware>();
app.UseExceptionHandler();

app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    await next(context);
});

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Generic Identity & Access API v1");
    options.RoutePrefix = "swagger";
});

app.MapControllers();
// Explicitly closed without trusted service enrollment and durable issuer composition.
app.MapExecutionAdmission();
if (app.Services.GetService<ServiceIdentityHostPreparation>() is { } serviceIdentity)
{
    ServiceTokenHttpEndpoints.Map(app, serviceIdentity.Runtime, app.Services.GetRequiredService<TimeProvider>());
    ServiceIdentityAdministrationHttpEndpoints.Map(app, serviceIdentity.Runtime);
    ServiceOperationMandateHttpEndpoints.Map(app, serviceIdentity.Runtime);
}
app.Run();

/// <summary>Defines the ASP.NET Core application entry point used for hosting and integration testing.</summary>
public partial class Program { }
