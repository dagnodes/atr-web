using ATR.Web.Platform.Configure;
using ATR.Web.Platform.Endpoints;
using ATR.Web.ServiceModel;
using ATR.Web.ServiceModel.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace ATR.Web.Tests;

/// <summary>
/// How the send of an answer ends, over a connection the test holds: at the end of the answer's time, whichever
/// write is waiting then; when every write returned; and when the client left. Kestrel cancels a request's token
/// on a thread of the pool some time after <c>Abort</c>, and a write to the closed connection completes meanwhile,
/// so the result does not learn of its own closing from an exception or from that token: here a closed connection
/// completes its writes and its token is the client's alone. <c>ConcurrencyLimitTests</c> has the end of the time
/// over a Kestrel listener.
/// </summary>
[TestFixture]
public sealed class WholeEnvelopeResultTests
{
    private const int Segments = 6;
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private WholeEnvelopeBody _body = null!;
    private readonly DownloadRate _rate = new(Options.Create(new DownloadOptions()));
    private FakeTimeProvider _time = null!;
    private CapturingLogger<WholeEnvelopeResult> _log = null!;
    private ServiceProvider _services = null!;

    [SetUp]
    public async Task SerializeAsync()
    {
        var options = await TestHost.SerializerOptionsAsync().ConfigureAwait(false);
        _body = WholeEnvelopeBody.Serialize(new GetAtrReportResponse
        {
            Result = new GetAtrReportResult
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
        Assert.That(_body.Segments, Has.Count.EqualTo(Segments), "the cases below name a write by its number");
        _time = new FakeTimeProvider(Start);
        _log = new CapturingLogger<WholeEnvelopeResult>();
        _services = new ServiceCollection()
            .AddSingleton<TimeProvider>(_time)
            .AddSingleton(_rate)
            .AddSingleton<ILogger<WholeEnvelopeResult>>(_log)
            .BuildServiceProvider();
    }

    [TearDown]
    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private Task SendAsync(Connection connection)
    {
        var context = new DefaultHttpContext { RequestServices = _services };
        context.Features.Set<IHttpRequestLifetimeFeature>(connection);
        context.Response.Body = connection;
        context.Request.Method = "GET";
        return new WholeEnvelopeResult(_body).ExecuteAsync(context);
    }

    /// <summary>The first write, one between and the last: the connection is closed at the end of the answer's
    /// time and not a tick before, no write follows the one that was waiting, and the log has its one line. The
    /// last write returns as every write of the answer has by then, which is not the answer sent.</summary>
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(Segments)]
    public async Task TheAnswersTimeEndsTheSendWhicheverWriteIsWaiting(int waiting)
    {
        await using var connection = new Connection(stalledWrite: waiting);
        var sending = SendAsync(connection);
        await connection.Stalled.WaitAsync(Patience).ConfigureAwait(false);
        _time.Advance(_rate.GetSendTimeout(_body.Length) - TimeSpan.FromTicks(1));
        var closedEarly = connection.Closed;
        _time.Advance(TimeSpan.FromTicks(1));
        await sending.WaitAsync(Patience).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(closedEarly, Is.False, "one tick before the answer's time ends");
            Assert.That(connection.Closings, Is.EqualTo(1));
            Assert.That(connection.Writes, Is.EqualTo(waiting), "no write follows the one that was waiting");
            Assert.That(_log.Lines.Select(line => line.Text), Is.EqualTo(new[]
            {
                $"GET (no endpoint): the client did not take an answer of {_body.Length} bytes within 30 seconds, "
                + "and its connection is closed",
            }));
        }
    }

    /// <summary>An answer whose writes all returned is sent: the clock that passes its time afterwards closes
    /// no connection, which a later request may be using.</summary>
    [Test]
    public async Task AnAnswerThatWasSentIsNotClosedWhenItsTimePasses()
    {
        await using var connection = new Connection(stalledWrite: 0);
        await SendAsync(connection).WaitAsync(Patience).ConfigureAwait(false);
        _time.Advance(_rate.GetSendTimeout(_body.Length) + TimeSpan.FromMinutes(1));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(connection.Writes, Is.EqualTo(Segments));
            Assert.That(connection.Length, Is.EqualTo(_body.Length));
            Assert.That(connection.Closings, Is.Zero);
            Assert.That(_log.Lines, Is.Empty);
        }
    }

    /// <summary>A client that leaves ends its own send: the result closes no connection and writes no line, then
    /// or when the answer's time passes.</summary>
    [Test]
    public async Task AClientThatLeavesIsNotAnAnswerOutOfTime()
    {
        using var leaving = new CancellationTokenSource();
        await using var connection = new Connection(stalledWrite: 2) { RequestAborted = leaving.Token };
        var sending = SendAsync(connection);
        await connection.Stalled.WaitAsync(Patience).ConfigureAwait(false);
        await leaving.CancelAsync().ConfigureAwait(false);

        Assert.That(async () => await sending.WaitAsync(Patience).ConfigureAwait(false),
            Throws.InstanceOf<OperationCanceledException>());
        _time.Advance(_rate.GetSendTimeout(_body.Length) + TimeSpan.FromMinutes(1));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(connection.Writes, Is.EqualTo(2));
            Assert.That(connection.Closings, Is.Zero);
            Assert.That(_log.Lines, Is.Empty);
        }
    }

    /// <summary>A connection that keeps what is written to it. One write, by its number, waits until the
    /// connection is closed and then returns without an error, as every write to a closed connection does; it
    /// throws when the request's token is cancelled, which closing the connection does not do.</summary>
    private sealed class Connection(int stalledWrite) : MemoryStream, IHttpRequestLifetimeFeature
    {
        private readonly TaskCompletionSource _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _closings;

        public Task Stalled => _stalled.Task;

        public bool Closed => _closed.Task.IsCompleted;

        public int Closings => Volatile.Read(ref _closings);

        public int Writes { get; private set; }

        public CancellationToken RequestAborted { get; set; } = CancellationToken.None;

        public void Abort()
        {
            Interlocked.Increment(ref _closings);
            _closed.TrySetResult();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            if (Writes == stalledWrite)
            {
                _stalled.TrySetResult();
                await _closed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!Closed)
            {
                await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
