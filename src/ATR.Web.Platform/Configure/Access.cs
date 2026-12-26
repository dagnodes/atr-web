using ATR.Web.Platform.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Configure;

public static partial class Access
{
    /// <summary>
    /// Registers the access gate and what it checks against: the API keys and the session key, read from the
    /// directory <c>CREDENTIALS_DIRECTORY</c> names, where systemd puts the unit's <c>LoadCredential=</c> files.
    /// Both are read when the host starts, and the host does not start without the directory, with a key file that
    /// does not hold a key, or with a session key under 32 bytes.
    /// <paramref name="missingCredentialsDirectoryHint"/> ends the message of a start without the variable: the
    /// caller's sentence on what sets it.
    /// </summary>
    public static WebApplicationBuilder AddAccess(this WebApplicationBuilder builder,
        string missingCredentialsDirectoryHint)
    {
        ArgumentNullException.ThrowIfNull(missingCredentialsDirectoryHint);
        builder.Services.AddOptions<BrowserSessionOptions>()
            .BindConfiguration(BrowserSessionOptions.Section)
            .ValidateDataAnnotations()
            .Validate(options => options.IdleTimeoutDays <= options.AbsoluteLifetimeDays,
                "Session:IdleTimeoutDays must not exceed Session:AbsoluteLifetimeDays.")
            .Validate(options => Uri.CheckHostName(options.Host) != UriHostNameType.Unknown,
                "Session:Host must be a host name or an IP literal, without a scheme or a port.")
            .ValidateOnStart();
        // The variable reaches the configuration through the environment provider, under its own name.
        builder.Services.AddOptions<CredentialsOptions>()
            .Configure<IConfiguration>((options, configuration) =>
                options.Directory = configuration["CREDENTIALS_DIRECTORY"] ?? "")
            .ValidateDataAnnotations()
            .Validate(options => options.Directory.Length > 0,
                $"CREDENTIALS_DIRECTORY is not set: {missingCredentialsDirectoryHint}")
            .Validate(options => options.Directory.Length == 0 || Path.IsPathFullyQualified(options.Directory),
                "CREDENTIALS_DIRECTORY must be an absolute path.")
            .ValidateOnStart();
        builder.Services.AddSingleton(services =>
            CredentialFiles.LoadApiKeys(services.GetRequiredService<IOptions<CredentialsOptions>>().Value.Directory));
        builder.Services.AddSingleton(services =>
            CredentialFiles.LoadSessionTokens(services.GetRequiredService<IOptions<CredentialsOptions>>().Value.Directory));
        builder.Services.AddOptions<RequestQuotaOptions>()
            .BindConfiguration(RequestQuotaOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddOptions<ConcurrencyLimitOptions>()
            .BindConfiguration(ConcurrencyLimitOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddSingleton<FailedAttempts>();
        builder.Services.AddSingleton<RequestQuota>();
        builder.Services.AddSingleton<AccessGate>();
        builder.Services.AddSingleton<ConcurrencyLimit>();
        builder.Services.AddHostedService<CredentialsAtStart>();
        return builder;
    }

    /// <summary>Puts the gate ahead of the static files and the endpoints, and behind the error handling, which
    /// writes its refusals. Routing has run by then, so the gate sees the endpoint a request matched. A request
    /// the gate lets through under a credential then runs within <see cref="ConcurrencyLimit"/>, in the one
    /// middleware, so no request waits for a place ahead of the gate. The rest of the pipeline runs inside the
    /// place: a handler, the serialization of its answer and the write of the answer to the connection.</summary>
    public static WebApplication UseApiAccess(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var services = context.RequestServices;
            if (!await services.GetRequiredService<AccessGate>().AllowAsync(context).ConfigureAwait(false))
            {
                return;
            }

            if (AccessGate.RequiresCredential(context))
            {
                await services.GetRequiredService<ConcurrencyLimit>().RunAsync(context, next).ConfigureAwait(false);
            }
            else
            {
                await next(context).ConfigureAwait(false);
            }
        });
        return app;
    }

    /// <summary>The host creates its hosted services when it starts, which reads both credential files then, not on
    /// the first request: a service that cannot check a key does not listen.</summary>
    private sealed partial class CredentialsAtStart(ApiKeyStore keys, SessionTokens tokens,
        ILogger<CredentialsAtStart> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = tokens;
            foreach (var key in keys.Entries)
            {
                LogKey(logger, key.Name, key.Prefix);
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        [LoggerMessage(Level = LogLevel.Information, Message = "Accepting API key {Name}, prefix {Prefix}")]
        private static partial void LogKey(ILogger logger, string name, string prefix);
    }
}
