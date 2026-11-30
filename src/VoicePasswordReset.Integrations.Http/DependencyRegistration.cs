using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using VoicePasswordReset.Integrations.Abstractions.Recovery;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;

namespace VoicePasswordReset.Integrations.Http;

public static class DependencyRegistration
{
    public static IServiceCollection AddAssessmentApiClients(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var baseUrl = configuration["AssessmentApi:BaseUrl"];
        var serviceCredential = configuration["AssessmentApi:ServiceCredential"];
        var syntheticBaseUrl = configuration["SyntheticRecoveryApi:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(syntheticBaseUrl))
        {
            if (!string.IsNullOrWhiteSpace(baseUrl) || !string.IsNullOrWhiteSpace(serviceCredential))
                throw new InvalidOperationException("Configure only one recovery provider.");
            if (!Uri.TryCreate(syntheticBaseUrl, UriKind.Absolute, out var syntheticUri) ||
                syntheticUri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(syntheticUri.UserInfo) ||
                !string.IsNullOrEmpty(syntheticUri.Query) ||
                !string.IsNullOrEmpty(syntheticUri.Fragment))
                throw new InvalidOperationException("SyntheticRecoveryApi:BaseUrl must be an HTTPS URL without user info, query, or fragment.");

            services.AddHttpClient("synthetic-recovery", client => client.Timeout = TimeSpan.FromSeconds(15))
                .RemoveAllLoggers()
                .AddTypedClient((client, _) => new SyntheticRecoveryApiClient(client, syntheticUri));
            services.AddTransient<ISyntheticRecoveryApi>(provider => provider.GetRequiredService<SyntheticRecoveryApiClient>());
            services.AddSingleton<IRecoveryApi, UnconfiguredRecoveryApi>();
            services.AddSingleton<ITicketApi, UnconfiguredTicketApi>();
            return services;
        }
        if (string.IsNullOrWhiteSpace(baseUrl) && string.IsNullOrWhiteSpace(serviceCredential))
        {
            services.AddSingleton<IRecoveryApi, UnconfiguredRecoveryApi>();
            services.AddSingleton<ITicketApi, UnconfiguredTicketApi>();
            return services;
        }

        if (string.IsNullOrWhiteSpace(baseUrl) ||
            string.IsNullOrWhiteSpace(serviceCredential) ||
            !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException(
                "AssessmentApi:BaseUrl must be an HTTPS URL and AssessmentApi:ServiceCredential must be configured together.");

        var normalizedBaseUrl = uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
            ? uri
            : new Uri(uri.AbsoluteUri + "/", UriKind.Absolute);
        services.AddSingleton(new AssessmentApiOptions(normalizedBaseUrl, serviceCredential));
        services.AddHttpClient<RecoveryApiClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient<TicketApiClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddTransient<IRecoveryApi>(provider => provider.GetRequiredService<RecoveryApiClient>());
        services.AddTransient<ITicketApi>(provider => provider.GetRequiredService<TicketApiClient>());
        return services;
    }
}
