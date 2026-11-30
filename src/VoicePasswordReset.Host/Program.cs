using VoicePasswordReset.Agent.Sessions;
using VoicePasswordReset.Agent.Tools;
using VoicePasswordReset.Integrations.Abstractions.Recovery;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;
using VoicePasswordReset.Integrations.Http;
using VoicePasswordReset.Host;
using VoicePasswordReset.Host.Media;

var builder = WebApplication.CreateBuilder(args);
var configuredResetApiBaseUrl = builder.Configuration["ResetApi:BaseUrl"];
Uri? resetApiBaseUri = null;
if (!string.IsNullOrWhiteSpace(configuredResetApiBaseUrl))
{
    if (!Uri.TryCreate(configuredResetApiBaseUrl, UriKind.Absolute, out resetApiBaseUri) ||
        resetApiBaseUri.Scheme != Uri.UriSchemeHttps ||
        !string.IsNullOrEmpty(resetApiBaseUri.UserInfo) ||
        !string.IsNullOrEmpty(resetApiBaseUri.Query) ||
        !string.IsNullOrEmpty(resetApiBaseUri.Fragment))
        throw new InvalidOperationException("ResetApi:BaseUrl must be an HTTPS URL without user info, query, or fragment.");
}

var callStatePath = builder.Configuration["CallState:Path"];
if (string.IsNullOrWhiteSpace(callStatePath))
    builder.Services.AddSingleton<ICallContextStore, InMemoryCallContextStore>();
else
    builder.Services.AddSingleton<ICallContextStore>(_ => new FileCallContextStore(callStatePath));

builder.Services.AddOpenApi();
builder.Services.AddAssessmentApiClients(builder.Configuration);
builder.Services.AddSingleton<VoiceToolDispatcher>();
builder.Services.AddSingleton<IVoiceLiveSessionFactory>(serviceProvider =>
{
    var options = builder.Configuration
        .GetSection(VoiceLiveOptions.SectionName)
        .Get<VoiceLiveOptions>() ?? new VoiceLiveOptions();
    return new VoiceLiveSessionFactory(
        options,
        serviceProvider.GetRequiredService<VoiceToolDispatcher>());
});
if (!string.IsNullOrWhiteSpace(callStatePath) &&
    !string.IsNullOrWhiteSpace(builder.Configuration["AssessmentApi:BaseUrl"]) &&
    string.IsNullOrWhiteSpace(builder.Configuration["SyntheticRecoveryApi:BaseUrl"]))
    builder.Services.AddHostedService<PendingCallStateReconciliationService>();
builder.Services.AddSingleton<BrowserMediaSessionBridge>();
builder.Services.AddSingleton<BrowserVoiceEndpoint>();

var app = builder.Build();
var browserVoice = app.Services.GetRequiredService<BrowserVoiceEndpoint>();
if (string.IsNullOrWhiteSpace(builder.Configuration["AssessmentApi:BaseUrl"]) &&
    string.IsNullOrWhiteSpace(builder.Configuration["SyntheticRecoveryApi:BaseUrl"]))
    app.Logger.LogWarning("Assessment recovery and ticket services are not configured; recovery requests will report dependency unavailable.");
if (!string.IsNullOrWhiteSpace(builder.Configuration["SyntheticRecoveryApi:BaseUrl"]))
    app.Logger.LogWarning("Synthetic recovery preview is enabled; status is limited to session-level reset confirmation.");
var deploymentRevision = builder.Configuration["Deployment:Revision"] ?? "unversioned";
if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.Use(async (context, next) =>
{
    var apiOrigin = resetApiBaseUri?.GetLeftPart(UriPartial.Authority);
    context.Response.Headers.ContentSecurityPolicy =
        $"default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self' {apiOrigin} {browserVoice.WebSocketOrigin}; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.CacheControl = "no-store";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

app.MapGet("/api/reset/config", () =>
{
    if (resetApiBaseUri is null)
        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Reset service is not configured.");

    return Results.Ok(new { apiBaseUrl = resetApiBaseUri.AbsoluteUri });
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/version", () => Results.Ok(new
{
    product = "VoicePasswordReset.AzureAgent",
    framework = "net10.0",
    revision = deploymentRevision
}));

app.MapGet("/api/browser-voice", (HttpContext context, BrowserVoiceEndpoint endpoint) =>
    endpoint.HandleAsync(context));

app.Run();
