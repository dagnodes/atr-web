using ATR.Web.Platform.Configure;
using ATR.Web.Platform.Endpoints;
using ATR.Web.ServiceModel;
using ATR.Web.ServiceModel.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ATR.Web.Tests;

/// <summary>
/// The end of an answer's time where the server reports no error for it. Kestrel cancels a request's token on
/// a thread of the pool some time after <c>Abort</c>, and a write to the closed connection completes meanwhile, so
/// the result does not learn of the end from an exception or from that token: here neither comes at all.
/// <c>ConcurrencyLimitTests</c> has the same end over a Kestrel listener.
/// </summary>
[TestFixture]
public sealed class WholeEnvelopeResultTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Test]
    public async Task TheAnswersTimeEndsTheSendWithoutAnErrorOfTheServer()
    {
        var options = await TestHost.SerializerOptionsAsync().ConfigureAwait(false);
        var body = WholeEnvelopeBody.Serialize(new GetAtrReportResponseDTO
        {
            Result = new GetAtrReportResponse
            {
                Report = new AtrReportDetail
                {
                    Name = "status",
                    Kind = AtrReportKind.Text,
                    Verdict = AtrReportVerdict.Clean,
                    Stale = false,
                    Text = new string('a', 300 * 1024),
                },
            },
        }, options);
        var time = new FakeTimeProvider(Start);
        var log = new CapturingLogger<WholeEnvelopeResult>();
        await using var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(time)
            .AddSingleton<ILogger<WholeEnvelopeResult>>(log)
            .BuildServiceProvider();
        await using var connection = new StalledConnection();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Features.Set<IHttpRequestLifetimeFeature>(connection);
        context.Response.Body = connection;
        context.Request.Method = "GET";

        var sending = new WholeEnvelopeResult(body).ExecuteAsync(context);
        await connection.Stalled.WaitAsync(Patience).ConfigureAwait(false);
        time.Advance(Listen.TimeToSend(body.Length) - TimeSpan.FromTicks(1));
        var closedEarly = connection.Closed;
        time.Advance(TimeSpan.FromTicks(1));
        await sending.WaitAsync(Patience).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(body.Segments, Has.Count.GreaterThan(3));
            Assert.That(closedEarly, Is.False, "one tick before the answer's time ends");
            Assert.That(connection.Closed, Is.True);
            Assert.That(connection.Writes, Is.EqualTo(2), "no write follows the one that was waiting");
            Assert.That(log.Lines.Select(line => line.Text), Is.EqualTo(new[]
            {
                $"GET (no endpoint): the client did not take an answer of {body.Length} bytes within 30 seconds, and "
                + "its connection is closed",
            }));
        }
    }

    /// <summary>A connection that takes one write and leaves the next waiting until it is closed, which then
    /// completes without an error, as every write after it does; closing it does not cancel the request's
    /// token.</summary>
    private sealed class StalledConnection : MemoryStream, IHttpRequestLifetimeFeature
    {
        private readonly TaskCompletionSource _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Stalled => _stalled.Task;

        public bool Closed => _closed.Task.IsCompleted;

        public int Writes { get; private set; }

        public CancellationToken RequestAborted { get; set; } = CancellationToken.None;

        public void Abort() => _closed.TrySetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            if (Writes == 2)
            {
                _stalled.TrySetResult();
                await _closed.Task.ConfigureAwait(false);
            }
        }
    }
}
