using ATR.Web.Platform.Errors;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ATR.Web.Tests;

/// <summary>
/// The level of the line the error writer logs for a refusal. A refusal is a Warning, one line for each. The
/// exceptions have no line of the writer at any level, because their number is a client's to choose and another line
/// reports them at a bounded rate: the host check's, which needs no credential, the 429 of a key past its budget,
/// and the 503 of a request that waited without a place among the requests answered at one time.
/// The logger here takes every category at every level, so it sees the writer's own line.
/// </summary>
[TestFixture]
public sealed class ErrorLogLevelTests
{
    private static async Task<LogLevel> LevelOfAsync(EnvelopeErrorResult result) =>
        (await LevelsOfAsync(result).ConfigureAwait(false)).Single();

    private static async Task<List<LogLevel>> LevelsOfAsync(EnvelopeErrorResult result)
    {
        var provider = new CapturingProvider();
        await using var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(provider))
            .AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
            {
                EnvironmentName = "Production",
            })
            .AddOptions()
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        await result.ExecuteAsync(context).ConfigureAwait(false);
        Assert.That(context.Response.StatusCode, Is.EqualTo(result.StatusCode));
        return provider.Levels;
    }

    [Test]
    public async Task TheRefusalsAClientRepeatsAtWillWriteNoLineOfTheWriter()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await LevelsOfAsync(EnvelopeErrorResult.InvalidHost()).ConfigureAwait(false), Is.Empty);
            Assert.That(await LevelsOfAsync(EnvelopeErrorResult.QuotaExceeded(TimeSpan.FromSeconds(1))).ConfigureAwait(false),
                Is.Empty);
            Assert.That(await LevelsOfAsync(EnvelopeErrorResult.ServiceBusy(TimeSpan.FromSeconds(1))).ConfigureAwait(false),
                Is.Empty);
        }
    }

    [Test]
    public async Task EveryOtherRefusalIsAWarning()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await LevelOfAsync(EnvelopeErrorResult.Validation(
                [new ResponseError { ErrorCode = "NotEmpty", FieldName = "Name", Message = "The field is empty." }])).ConfigureAwait(false), Is.EqualTo(LogLevel.Warning));
            Assert.That(await LevelOfAsync(EnvelopeErrorResult.Unauthorized("x")).ConfigureAwait(false), Is.EqualTo(LogLevel.Warning));
            Assert.That(await LevelOfAsync(EnvelopeErrorResult.Forbidden("x")).ConfigureAwait(false), Is.EqualTo(LogLevel.Warning));
            Assert.That(await LevelOfAsync(EnvelopeErrorResult.NotFound("x")).ConfigureAwait(false), Is.EqualTo(LogLevel.Warning));
            Assert.That(await LevelOfAsync(EnvelopeErrorResult.TooManyRequests("x", TimeSpan.FromSeconds(1))).ConfigureAwait(false),
                Is.EqualTo(LogLevel.Warning));
        }
    }

    private sealed class CapturingProvider : ILoggerProvider, ILogger
    {
        public List<LogLevel> Levels { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);

        public void Dispose()
        {
        }
    }
}
