using System.Threading.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Scalar.AspNetCore;
using Vault.Api.Core.Abstractions;
using Vault.Api.Data.Sqlite;
using Vault.Api.Infrastructure.Services.Application;
using Vault.Api.Infrastructure.Services.Kv;
using Vault.Api.Infrastructure.Services.Cryptography;
using Vault.Api.Web;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers(options => options.Filters.Add<VaultRequestFilter>(VaultRequestFilter.FilterOrder))
    .AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false);
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    var status = context.HttpContext.Response.StatusCode;
    var (type, detail) = status switch
    {
        404 => ("route-not-found", "No API route matches the request."),
        405 => ("method-not-allowed", "The method is not allowed for this route."),
        413 => ("request-too-large", "The request body is too large."),
        415 => ("unsupported-media-type", "A JSON request body is required."),
        _ when status < 500 => ("invalid-request", "The request could not be processed."),
        _ => ("internal-error", "Vault request failed.")
    };
    context.ProblemDetails.Type = VaultRequest.ProblemType(type);
    context.ProblemDetails.Detail = detail;
});
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = _ =>
        VaultRequest.Problem(400, "invalid-request", "One or more validation errors occurred.");
    options.SuppressMapClientErrors = true;
});
var vaultConnection = new SqliteConnectionStringBuilder(
    builder.Configuration.GetConnectionString("Vault") ?? "Data Source=vault.db") { ForeignKeys = true };
builder.Services.AddDbContextFactory<VaultDbContext>(options => options.UseSqlite(vaultConnection.ConnectionString));
builder.Services.AddSingleton<SqliteVaultSealStore>();
builder.Services.AddSingleton<IVaultSealStore>(services => services.GetRequiredService<SqliteVaultSealStore>());
builder.Services.AddSingleton<IInitSharePackageStore>(services => services.GetRequiredService<SqliteVaultSealStore>());
builder.Services.AddSingleton<InitShareDelivery>();
builder.Services.AddSingleton<VaultBarrier>();
builder.Services.AddSingleton<IVaultBarrier>(services => services.GetRequiredService<VaultBarrier>());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AdminBootstrap>();
builder.Services.AddScoped<IAccessStore, SqliteAccessStore>();
builder.Services.AddScoped<IKvStore, SqliteKvStore>();
builder.Services.AddScoped<IRequestJournal, SqliteRequestJournal>();
builder.Services.AddScoped<IVaultUnitOfWork, SqliteVaultUnitOfWork>();
builder.Services.AddScoped<VaultAuthorization>();
builder.Services.AddScoped<VaultMutations>();
builder.Services.AddScoped<ISessionStore, SqliteSessionStore>();
builder.Services.AddScoped<IAppRoleStore, SqliteAppRoleStore>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<AppRoleService>();
builder.Services.AddScoped<UserpassService>();
builder.Services.AddSingleton(_ => PartitionedRateLimiter.Create<string, string>(address =>
    RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 10,
        Window = TimeSpan.FromMinutes(1)
    })));
builder.Services.AddScoped<ISecretEngine, KvSecretEngine>();
builder.Services.AddScoped<AccessService>();
builder.Services.AddScoped<SecretEngines>();
builder.Services.AddScoped<VaultRequest>();
builder.Services.AddSingleton<VaultMutationGate>();
if (builder.Configuration.GetValue("Vault:CredentialCleanup:Enabled", true))
{
    builder.Services.AddSingleton<SqliteCredentialCleanup>();
    builder.Services.AddHostedService<CredentialCleanupWorker>();
}

builder.Services.AddOptions<AuditRetentionOptions>().BindConfiguration("Vault:Audit")
    .Validate(options => options.RetentionDays is >= 0 and <= 36500 &&
        options.BatchSize is >= 1 and <= 5000 && options.IntervalSeconds is >= 1 and <= 86400,
        "Expected Audit RetentionDays 0–36500, BatchSize 1–5000 and IntervalSeconds 1–86400.")
    .ValidateOnStart();
builder.Services.AddSingleton<SqliteAuditRetention>();
builder.Services.AddHostedService<AuditRetentionWorker>();

var app = builder.Build();

using (var db = app.Services.GetRequiredService<IDbContextFactory<VaultDbContext>>().CreateDbContext())
    db.Database.Migrate();

var initToken = app.Services.GetRequiredService<VaultBarrier>().GetBootstrapToken();
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    _ = services.GetRequiredService<SecretEngines>();
    var adminToken = services.GetRequiredService<AdminBootstrap>().Prepare(services.GetRequiredService<IAccessStore>());
    BootstrapDelivery.Deliver(builder.Configuration["Vault:BootstrapFile"], initToken, adminToken);
}

app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = exception => exception is BadHttpRequestException bad ? bad.StatusCode : 500
});
app.UseWhen(context => context.Request.Path.StartsWithSegments("/v1"),
    branch => branch.UseStatusCodePages());
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        if (context.File.Name == "index.html")
            context.Context.Response.Headers.CacheControl = "no-cache";
    }
});
// These probes bypass MVC, the journal and the database.
app.MapGet("/v1/sys/health/live", (HttpContext http) =>
{
    http.Response.Headers.CacheControl = "no-store";
    return Results.Json(new { live = true });
});
app.MapGet("/v1/sys/health/ready", (HttpContext http, IVaultBarrier barrier) =>
{
    http.Response.Headers.CacheControl = "no-store";
    var status = barrier.GetStatus();
    var ready = status.Initialized && !status.Sealed;
    return Results.Json(new { ready }, statusCode: ready ? 200 : 503);
});
app.MapControllers();

if (app.Environment.IsDevelopment())
{
    app.MapGet("/openapi/v1.json", () =>
        Results.Stream(typeof(Program).Assembly.GetManifestResourceStream("Vault.Api.OpenApi")!, "application/json"))
        .ExcludeFromDescription();
    app.MapScalarApiReference();
}

app.Run();

public partial class Program;
