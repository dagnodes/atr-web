using ATR.Web.Platform.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Configure;

public static partial class Tls
{
    /// <summary>
    /// Registers the certificate every listener presents (<see cref="ServerCertificate"/>): the pair the TLS files among
    /// the credentials select, checked against the effective <c>AllowedHosts</c> and <c>Session:Host</c> at the
    /// <see cref="TimeProvider"/>'s time (<see cref="ServerCertificates.Load"/>). It is loaded once, when the host
    /// starts: a hosted service resolves it, so a host without a usable certificate does not start, on the test
    /// server too, where Kestrel does not run. A test registers its own <see cref="TlsFiles"/> before
    /// <c>Program.Build</c>, so its pairs never touch a disk. <paramref name="missingCertificateHint"/> ends the
    /// message of a start without a TLS file: the caller's sentence on where the files come from.
    /// </summary>
    public static WebApplicationBuilder AddTls(this WebApplicationBuilder builder, string missingCertificateHint)
    {
        ArgumentNullException.ThrowIfNull(missingCertificateHint);
        builder.Services.TryAddSingleton(services =>
            CredentialFiles.ListTlsFiles(services.GetRequiredService<IOptions<CredentialsOptions>>().Value.Directory));
        builder.Services.AddSingleton(services => ServerCertificates.Load(services.GetRequiredService<TlsFiles>(),
            services.GetRequiredService<TlsHostPolicy>(),
            services.GetRequiredService<IHostEnvironment>().IsDevelopment(),
            services.GetRequiredService<TimeProvider>().GetUtcNow(),
            missingCertificateHint));
        builder.Services.AddHostedService<CertificateAtStart>();
        builder.Services.AddHostedService<CertificateExpiryWatch>();
        return builder;
    }

    /// <summary>
    /// Looks at the loaded chain once a day and logs how close its earliest end is, among the leaf, the intermediates
    /// and the root where there is one: a warning inside the last <see cref="ServerCertificates.WarningDays"/> days,
    /// an error from the end on. The service goes on presenting what it loaded, which clients refuse after the end:
    /// a new set reaches it at a restart. The check knows the loaded set, not the files, and logs only while the
    /// service runs; <c>atr-web-certificate.sh check</c> reports the files at any time. A certificate drawn at
    /// start is not watched.
    /// </summary>
    internal sealed partial class CertificateExpiryWatch(ServerCertificate certificate, TimeProvider time,
        ILogger<CertificateExpiryWatch> logger) : BackgroundService
    {
        public static readonly TimeSpan Period = TimeSpan.FromDays(1);

        private PeriodicTimer? _timer;

        /// <summary>The timer starts with the service, on the caller's thread: the host runs
        /// <see cref="ExecuteAsync"/> on another one, later, and the first check is a day after the start. The start
        /// has logged the state of this moment (<see cref="CertificateAtStart"/>).</summary>
        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _timer = certificate.IsEphemeral ? null : new PeriodicTimer(Period, time);
            return base.StartAsync(cancellationToken);
        }

        public override void Dispose()
        {
            _timer?.Dispose();
            base.Dispose();
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_timer is not { } timer)
            {
                return;
            }

            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    CheckExpiry();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // The host is stopping.
            }
        }

        /// <summary>One check of the chain's end, at the <see cref="TimeProvider"/>'s time.</summary>
        internal void CheckExpiry()
        {
            var end = certificate.EarliestChainExpiry;
            var left = end - time.GetUtcNow();
            // A certificate is valid up to and not including its end, as the start checks count it.
            if (left <= TimeSpan.Zero)
            {
                LogEnded(logger, certificate.Source, end);
            }
            else if (left < TimeSpan.FromDays(ServerCertificates.WarningDays))
            {
                LogEnding(logger, certificate.Source, (int)Math.Floor(left.TotalDays), end);
            }
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "The TLS certificate {File} has {Days} days left: its chain "
            + "ends at {End:u}, after which clients refuse the service; replace it and restart the service")]
        private static partial void LogEnding(ILogger logger, string file, int days, DateTimeOffset end);

        [LoggerMessage(Level = LogLevel.Error, Message = "The chain of the TLS certificate {File} ended at {End:u}: "
            + "clients refuse the service until it is replaced and the service restarted")]
        private static partial void LogEnded(ILogger logger, string file, DateTimeOffset end);
    }

    /// <summary>Loads the certificate when the host starts and logs what clients will see: the file, the subject, the
    /// algorithm, the SHA-256 fingerprint and the end, with a warning when the chain ends within
    /// <see cref="ServerCertificates.WarningDays"/> days.</summary>
    internal sealed partial class CertificateAtStart(ServerCertificate certificate, TimeProvider time,
        ILogger<CertificateAtStart> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (certificate.IsEphemeral)
            {
                if (logger.IsEnabled(LogLevel.Warning))
                {
                    LogEphemeral(logger, certificate.Leaf.Subject, certificate.Fingerprint);
                }

                return Task.CompletedTask;
            }

            var end = certificate.EarliestChainExpiry;
            if (logger.IsEnabled(LogLevel.Information))
            {
                LogSelected(logger, certificate.Source, certificate.Leaf.Subject, certificate.Algorithm,
                    certificate.Fingerprint, certificate.LeafNotAfter,
                    certificate.Root is null ? "none, so its issuer was not checked" : "verified under its -ca.pem",
                    certificate.Intermediates.Count);
                if (end < certificate.LeafNotAfter)
                {
                    LogChainEnd(logger, certificate.Source, end);
                }
            }

            var left = end - time.GetUtcNow();
            if (left < TimeSpan.FromDays(ServerCertificates.WarningDays) && logger.IsEnabled(LogLevel.Warning))
            {
                LogEnding(logger, certificate.Source, (int)Math.Floor(left.TotalDays), end);
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        [LoggerMessage(Level = LogLevel.Information, Message = "Presenting the TLS certificate {File}: {Subject}, "
            + "{Algorithm}, SHA-256 {Fingerprint}, valid until {NotAfter:u}; root {Root}; {Intermediates} intermediate(s)")]
        private static partial void LogSelected(ILogger logger, string file, string subject, string algorithm,
            string fingerprint, DateTimeOffset notAfter, string root, int intermediates);

        [LoggerMessage(Level = LogLevel.Information, Message = "The chain of {File} ends earlier, at {End:u}")]
        private static partial void LogChainEnd(ILogger logger, string file, DateTimeOffset end);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The TLS certificate {File} has {Days} days left: its chain "
            + "ends at {End:u}, after which clients refuse the service; replace it and restart the service")]
        private static partial void LogEnding(ILogger logger, string file, int days, DateTimeOffset end);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Presenting a certificate drawn at start, {Subject}, SHA-256 "
            + "{Fingerprint}: no TLS file was passed, so no client can verify it and it changes at every start; "
            + "atr-web-certificate.sh generate --credentials writes a set that lasts")]
        private static partial void LogEphemeral(ILogger logger, string subject, string fingerprint);
    }
}
