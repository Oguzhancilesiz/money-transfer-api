using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

using MoneyTransfer.Api.Endpoints;
using MoneyTransfer.Api.Security;
using MoneyTransfer.Infrastructure;

using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 16 * 1024;
});

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders().AddJsonConsole();
}

builder.Services.AddBanking(builder.Configuration);
builder.Services.AddJwtSecurity(JwtSettings.From(builder.Configuration, builder.Environment));
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<BankingDbContext>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Unreadable JSON is the client's mistake: answer 400 in every environment instead of throwing.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

builder.Services.AddRateLimiter(options =>
{
    var permitLimit = builder.Configuration.GetValue("RateLimit:RequestsPerMinute", 60);
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        http.Request.Path.StartsWithSegments("/health")
            ? RateLimitPartition.GetNoLimiter("health")
            : RateLimitPartition.GetFixedWindowLimiter(
                http.User.Identity?.Name ?? $"ip:{http.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");

var api = app.MapGroup("/api/v1");
api.MapAccountEndpoints();
api.MapTransferEndpoints();
api.MapGet("/reconciliation", (ReconciliationService service, CancellationToken ct) => service.RunAsync(ct))
    .WithTags("Audit")
    .WithSummary("Compare every balance with the ledger")
    .RequireAuthorization(Roles.Auditor);

if (app.Environment.IsDevelopment())
{
    app.UseFileServer(); // The demo page in wwwroot
    app.MapDevTokenEndpoint();
    app.MapOpenApi();
    app.MapScalarApiReference("/docs");
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<BankingDbContext>().Database.MigrateAsync();
}

await app.RunAsync();