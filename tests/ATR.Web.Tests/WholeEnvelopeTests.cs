using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using ATR.Web.Platform.Endpoints;
using ATR.Web.Platform.Errors;
using ATR.Web.Platform.Paging;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Serilog.Events;

namespace ATR.Web.Tests;

#pragma warning disable CA1034, CA1515 // public so the serializer and OpenAPI read them; a probe has no other caller
public sealed class GetWholeProbe
{
}

/// <summary>A payload whose last member counts its reads and, when the payload was built to fail, throws the
/// exception it was given: by then the serializer has written everything before it.</summary>
public sealed class GetWholeProbeResponse
{
    public required string Padding { get; set; }

    public required List<AtrRecord> Items { get; set; }

    [JsonIgnore]
    public Exception? Failure { get; set; }

    [JsonPropertyOrder(1)]
    public string End
    {
        get
        {
            Interlocked.Increment(ref WholeProbe.Reads);
            return Failure is null ? "end" : throw Failure;
        }
    }
}

public sealed class GetWholeProbeResponseDTO : IHasResponseStatus
{
    public GetWholeProbeResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
#pragma warning restore CA1034, CA1515

/// <summary>Endpoints under <c>/api/probe/whole</c> in each result shape a handler of the application has, and in
/// shapes none has. The fault is the payload's, built here: no handler of the application holds a hook for
/// it.</summary>
internal static class WholeProbe
{
#pragma warning disable CA2211 // a counter the payload's getter and the fixture share
    /// <summary>How often <see cref="GetWholeProbeResponse.End"/> was read, which is once per serialization.</summary>
    public static int Reads;

    /// <summary>How often a handler of the <c>/rebind</c> routes ran.</summary>
    public static int Handled;
#pragma warning restore CA2211

    public static void Map(WebApplication app)
    {
        var probe = app.MapGroup("/api/probe/whole");
        probe.MapGet("/direct", Ok<GetWholeProbeResponseDTO> (int records, int padding, bool fault) =>
                TypedResults.Ok(Envelope(records, padding, fault ? Bug() : null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeDirect");
        probe.MapGet("/union", Results<Ok<GetWholeProbeResponseDTO>, EnvelopeErrorResult> (int records, int padding,
                bool fault, string? refuse) => refuse is null
                ? TypedResults.Ok(Envelope(records, padding, fault ? Bug() : null))
                : EnvelopeErrorResult.NotFound("The probe refuses."))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeUnion");

        // A getter that throws an exception the error pipeline maps to a status and a message of its own.
        probe.MapGet("/declared/gone", () => TypedResults.Ok(Envelope(1, 0,
                new CursorExpiredException(GetterDetail, null))))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeDeclaredGone");
        probe.MapGet("/declared/unavailable", () => TypedResults.Ok(Envelope(1, 0,
                new SnapshotUnavailableException(GetterDetail, new IOException(Probe.LeakedPath)))))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeDeclaredUnavailable");
        probe.MapGet("/declared/teapot", () => TypedResults.Ok(Envelope(1, 0,
                new BadHttpRequestException(GetterDetail, StatusCodes.Status418ImATeapot))))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeDeclaredTeapot");

        // TypedResults.Empty under a status the handler set, which is not a parameter that did not bind.
        probe.MapGet("/conflict", (HttpContext context) =>
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                return TypedResults.Empty;
            })
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeConflict");

        // A filter inside the convention's that sets the status of a parameter that did not bind back to 200,
        // before it calls on, which has the framework run the handler without the parameter, and after.
        static GetWholeProbeResponseDTO Handle(int records)
        {
            Interlocked.Increment(ref Handled);
            return Envelope(records, 0, null);
        }

        probe.MapGet("/rebind/before", (int records) => TypedResults.Ok(Handle(records)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>()
            .AddEndpointFilter((context, next) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status200OK;
                return next(context);
            }).WithName("GetWholeProbeRebindBefore");
        probe.MapGet("/rebind/after", (int records) => TypedResults.Ok(Handle(records)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>()
            .AddEndpointFilter(async (context, next) =>
            {
                var result = await next(context).ConfigureAwait(false);
                context.HttpContext.Response.StatusCode = StatusCodes.Status200OK;
                return result;
            }).WithName("GetWholeProbeRebindAfter");
        probe.MapGet("/rebind/conflict", (int records) => TypedResults.Ok(Handle(records)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>()
            .AddEndpointFilter((context, _) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status409Conflict;
                return ValueTask.FromResult<object?>(TypedResults.Empty);
            }).WithName("GetWholeProbeRebindConflict");

        // Other filters: of a group, of a group inside a group, and of the endpoint on either side of the convention.
        static ValueTask<object?> Plain() => ValueTask.FromResult<object?>(TypedResults.Text("plain " + Probe.LeakedPath));
        app.MapGroup("/api/probe/outer").AddEndpointFilter((_, _) => Plain())
            .MapGet("/short", () => TypedResults.Ok(Envelope(1, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetOuterProbeShort");
        app.MapGroup("/api/probe/outer").AddEndpointFilter(async (context, next) =>
            {
                await next(context).ConfigureAwait(false);
                return await Plain().ConfigureAwait(false);
            })
            .MapGet("/replace", () => TypedResults.Ok(Envelope(1, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetOuterProbeReplace");
        app.MapGet("/api/probe/outer/before", () => TypedResults.Ok(Envelope(1, 0, null)))
            .AddEndpointFilter((_, _) => Plain())
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetOuterProbeBefore");
        app.MapGet("/api/probe/outer/after", () => TypedResults.Ok(Envelope(1, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>()
            .AddEndpointFilter((_, _) => Plain()).WithName("GetOuterProbeAfter");
        app.MapGroup("/api/probe/outer").AddEndpointFilter((_, _) => Plain()).MapGroup("/inner")
            .MapGet("/nested", () => TypedResults.Ok(Envelope(1, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetOuterProbeNested");
        app.MapGroup("/api/probe/outer").AddEndpointFilter((context, next) => next(context))
            .MapGet("/pass", () => TypedResults.Ok(Envelope(50, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetOuterProbePass");
        app.MapGroup("/api/probe/outer")
            .AddEndpointFilter((_, _) => ValueTask.FromResult<object?>(EnvelopeErrorResult.Forbidden("The group refuses.")))
            .MapGet("/refuse", () => TypedResults.Ok(Envelope(50, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetOuterProbeRefuse");

        // Shapes the convention does not know: each would write to the response by itself.
        probe.MapGet("/text", () => TypedResults.Text("plain " + Probe.LeakedPath))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeText");
        probe.MapGet("/json", IResult () => Results.Json(Envelope(1, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeJson");
        probe.MapGet("/object", () => Envelope(1, 0, null))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeObject");
        probe.MapGet("/other", () => TypedResults.Ok(new GetProbeResponseDTO()))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeOther");
        probe.MapGet("/null", () => TypedResults.Ok<GetWholeProbeResponseDTO>(null))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeNull");
        probe.MapGet("/created", () => TypedResults.Created("/api/probe/whole/direct", Envelope(1, 0, null)))
            .ProducesEnvelope<GetWholeProbeResponseDTO>().WithName("GetWholeProbeCreated");
    }

    /// <summary>What a getter's exception says, which no answer repeats.</summary>
    public const string GetterDetail = "getter detail";

    private static InvalidOperationException Bug() => new("the last getter failed at " + Probe.LeakedPath);

    private static GetWholeProbeResponseDTO Envelope(int records, int padding, Exception? failure) => new()
    {
        Result = new GetWholeProbeResponse
        {
            Padding = new string('p', padding),
            Items = [.. Enumerable.Range(0, records).Select(Record)],
            Failure = failure,
        },
    };

    // A row of the size the fixtures' layout report has.
    private static AtrRecord Record(int index) => new()
    {
        ObservedAt = new DateTimeOffset(2026, 11, 5, 12, 0, 4, TimeSpan.Zero),
        Code = "MSG-A7Z4",
        RecordId = index.ToString("x16", System.Globalization.CultureInfo.InvariantCulture),
        Severity = AtrRecordSeverity.Attention,
        Finding = "mode-drift",
        SubjectType = "directory",
        Item = [],
        Subject = new AtrRawText { Text = $"/opt/ai-tools/share/item-{index:d4}" },
        Detail = "mode 0775 where the manifest states 0755",
    };
}

/// <summary>
/// A success is written whole or not at all (<c>EndpointConventions.ProducesEnvelope</c>): a payload that fails
/// while it is serialized, however much was serialized before, is the ordinary 500 envelope alone, in the result
/// shapes the handlers return, over the test server and over Kestrel, whose response a client reads from
/// a socket. The sizes are a page of 1, 50 and 100 records and 128 KiB ahead of the fault: at these, a result that
/// writes as it serializes gives a whole 500, a 500 that begins with the success, and a 200 cut mid-body.
/// </summary>
[TestFixture(false)]
[TestFixture(true)]
[NonParallelizable]
public sealed class WholeEnvelopeTests(bool kestrel)
{
    private const int Padding = 128 * 1024;

    private IAsyncDisposable _host = null!;
    private HttpClient _client = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        static void Record(WebApplicationBuilder builder) => RecordingSink.Configure(builder.Configuration, "Verbose");
        if (kestrel)
        {
            var listener = await TlsTests.StartAsync(mapEndpoints: WholeProbe.Map, configure: Record).ConfigureAwait(false);
            _host = listener;
            _client = TlsTests.ClientFor(listener.Ports[0]);
            _client.DefaultRequestHeaders.Add("X-Api-Key", TestCredentials.ApiKey);
        }
        else
        {
            var host = await TestHost.StartAsync("Production", WholeProbe.Map, Record).ConfigureAwait(false);
            _host = host;
            _client = host.Client;
        }
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        if (kestrel)
        {
            _client.Dispose();
        }

        await _host.DisposeAsync().ConfigureAwait(false);
        RecordingSink.Instance.Clear();
    }

    [SetUp]
    public void Reset()
    {
        RecordingSink.Instance.Clear();
        Interlocked.Exchange(ref WholeProbe.Reads, 0);
        Interlocked.Exchange(ref WholeProbe.Handled, 0);
    }

    /// <summary>The response as a client meets it: the headers first, then the body to its end or to the failure
    /// of the read, so a body that was cut is seen as cut and not as an exception of the request.</summary>
    private async Task<(HttpResponseMessage Response, byte[] Body, Exception? ReadFailure)> GetAsync(string path)
    {
        var response = await _client.GetAsync(new Uri(path, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);
        using var body = new MemoryStream();
        Exception? failure = null;
        try
        {
            var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                await stream.CopyToAsync(body).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException)
        {
            failure = exception;
        }

        return (response, body.ToArray(), failure);
    }

    private static string Query(int records, int padding, bool fault) =>
        $"?records={records}&padding={padding}&fault={(fault ? "true" : "false")}";

    /// <summary>The whole body is the error envelope of a 500: it parses, it holds <c>responseStatus</c> alone, and
    /// no part of the success or of the exception is in it.</summary>
    private static void AssertWhole500(HttpResponseMessage response, byte[] body, Exception? readFailure)
    {
        Assert.That(readFailure, Is.Null, "the body is read to its end");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True, "Cache-Control: no-store");
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        JsonElement envelope = default;
        Assert.That(() =>
        {
            using var document = JsonDocument.Parse(body);
            envelope = document.RootElement.Clone();
        }, Throws.Nothing, "the whole body is one JSON document");
        Assert.That(envelope.EnumerateObject().Select(member => member.Name), Is.EqualTo(new[] { "responseStatus" }));
        var status = envelope.GetProperty("responseStatus");
        Assert.That(status.EnumerateObject().Select(member => member.Name), Is.EqualTo(new[] { "errorCode", "message", "meta" }));
        Assert.That((status.GetProperty("errorCode").GetString(), status.GetProperty("message").GetString()),
            Is.EqualTo(("InternalServerError", "An unexpected error occurred.")));
        Assert.That(status.GetProperty("meta").GetProperty("traceId").GetString(), Is.Not.Empty);
    }

    /// <summary>The 500 wrote the error writer's line with the exception, and no line holds what the log rules keep
    /// out: the key, the request's path or query, a framework event below Warning.</summary>
    private static void AssertTheLogHoldsTheFailureWithinItsRules(string route)
    {
        route = route.StartsWith('/') ? route : "/api/probe/whole/" + route;
        var events = RecordingSink.Instance.Events;
        var texts = RecordingSink.Instance.Texts;
        var errors = events.Where(logEvent => logEvent.Level >= LogEventLevel.Error).ToList();
        Assert.That(errors, Has.Count.EqualTo(1), string.Join("\n", texts));
        Assert.That(errors[0].RenderMessage(System.Globalization.CultureInfo.InvariantCulture),
            Does.StartWith($"\"GET\" \"{route}\" returned 500 \"InternalServerError\""));
        Assert.That(errors[0].Exception, Is.Not.Null);
        Assert.That(texts, Has.None.Contains(TestCredentials.ApiKey[13..]).And.None.Contains("records=").And.None.Contains("fault="),
            string.Join("\n", texts));
        Assert.That(events.SelectMany(logEvent => logEvent.Properties.Keys), Has.None.EqualTo("RequestPath"));
        Assert.That(events.Where(logEvent => logEvent.Level < LogEventLevel.Warning
            && logEvent.Properties.TryGetValue("SourceContext", out var source)
            && source is ScalarValue { Value: string name }
            && name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)), Is.Empty);
    }

    [Test]
    public async Task APayloadThatFailsAfterAnySizeIsAWhole500InBothShapes(
        [Values("direct", "union")] string shape, [Values(0, 1, 50, 100)] int records, [Values(0, Padding)] int padding)
    {
        var (response, body, readFailure) = await GetAsync($"/api/probe/whole/{shape}{Query(records, padding, true)}")
            .ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            AssertWhole500(response, body, readFailure);
            Assert.That(body, Has.Length.LessThan(1024), "nothing of the success precedes the envelope");
            Assert.That(System.Text.Encoding.UTF8.GetString(body), Does.Not.Contain(Probe.LeakedPath).And.Not.Contain("item-"));
            Assert.That(WholeProbe.Reads, Is.EqualTo(1), "the payload was serialized once and not again for the error");
            AssertTheLogHoldsTheFailureWithinItsRules(shape);
        }
    }

    [Test]
    public async Task APayloadOfAnySizeIsAWhole200SerializedOnceInBothShapes(
        [Values("direct", "union")] string shape, [Values(0, 1, 50, 100)] int records, [Values(0, Padding)] int padding)
    {
        var (response, body, readFailure) = await GetAsync($"/api/probe/whole/{shape}{Query(records, padding, false)}")
            .ConfigureAwait(false);
        using var _ = response;
        using var document = JsonDocument.Parse(body);
        var envelope = document.RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(readFailure, Is.Null);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType?.ToString(), Is.EqualTo("application/json; charset=utf-8"));
            Assert.That(response.Content.Headers.ContentLength, Is.EqualTo(body.Length), "the length is stated, not chunked");
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True, "Cache-Control: no-store");
            Assert.That(envelope.EnumerateObject().Select(member => member.Name), Is.EqualTo(new[] { "result" }));
            var result = envelope.GetProperty("result");
            Assert.That(result.EnumerateObject().Select(member => member.Name), Is.EqualTo(new[] { "padding", "items", "end" }));
            Assert.That((result.GetProperty("padding").GetString()!.Length, result.GetProperty("items").GetArrayLength(),
                result.GetProperty("end").GetString()), Is.EqualTo((padding, records, "end")));
            Assert.That(WholeProbe.Reads, Is.EqualTo(1), "one serialization");
            Assert.That(RecordingSink.Instance.Events.Where(logEvent => logEvent.Level >= LogEventLevel.Warning), Is.Empty);
        }
    }

    /// <summary>An expected failure of a union stays on the error writer, with its status and its envelope.</summary>
    [Test]
    public async Task AnExpectedErrorOfAUnionIsItsOwnEnvelope()
    {
        var (response, body, _) = await GetAsync($"/api/probe/whole/union{Query(50, Padding, true)}&refuse=yes")
            .ConfigureAwait(false);
        using var __ = response;
        using var document = JsonDocument.Parse(body);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(document.RootElement.GetProperty("responseStatus").GetProperty("message").GetString(),
                Is.EqualTo("The probe refuses."));
            Assert.That(WholeProbe.Reads, Is.Zero);
        }
    }

    /// <summary>A result the convention does not know is refused before it runs: it is not passed on to write its
    /// own body, whatever it holds.</summary>
    [TestCase("text")]
    [TestCase("json")]
    [TestCase("object")]
    [TestCase("other")]
    [TestCase("null")]
    [TestCase("created")]
    public async Task AResultOfAnotherShapeIsAWhole500AndIsNotRun(string shape)
    {
        var (response, body, readFailure) = await GetAsync($"/api/probe/whole/{shape}").ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            AssertWhole500(response, body, readFailure);
            Assert.That(System.Text.Encoding.UTF8.GetString(body), Does.Not.Contain("plain").And.Not.Contain("item-"));
            Assert.That(WholeProbe.Reads, Is.Zero, "the result's value was not serialized");
            AssertTheLogHoldsTheFailureWithinItsRules(shape);
        }
    }

    /// <summary>A failure while the envelope is serialized is a bug of the service whatever the exception says of
    /// itself: one that declares a status and a message for the client, as the reader's and the paging's do, is
    /// not answered with them from inside a getter.</summary>
    [TestCase("gone")]
    [TestCase("unavailable")]
    [TestCase("teapot")]
    public async Task AFailureWhileSerializingIsA500WhateverTheExceptionDeclares(string kind)
    {
        var (response, body, readFailure) = await GetAsync($"/api/probe/whole/declared/{kind}").ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            AssertWhole500(response, body, readFailure);
            Assert.That(System.Text.Encoding.UTF8.GetString(body), Does.Not.Contain(WholeProbe.GetterDetail));
            Assert.That(WholeProbe.Reads, Is.EqualTo(1));
            AssertTheLogHoldsTheFailureWithinItsRules("declared/" + kind);
        }
    }

    /// <summary>The handler set a status and returned <c>TypedResults.Empty</c>: that is a result of another shape,
    /// not a parameter that did not bind, for which the handler does not run.</summary>
    [Test]
    public async Task NoResultUnderAStatusTheHandlerSetIsAWhole500()
    {
        var (response, body, readFailure) = await GetAsync("/api/probe/whole/conflict").ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            AssertWhole500(response, body, readFailure);
            AssertTheLogHoldsTheFailureWithinItsRules("conflict");
        }
    }

    [Test]
    public async Task AParameterThatDoesNotBindIsStillA400Envelope()
    {
        var (response, body, _) = await GetAsync("/api/probe/whole/direct?records=many&padding=0&fault=false")
            .ConfigureAwait(false);
        using var __ = response;
        using var document = JsonDocument.Parse(body);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(document.RootElement.EnumerateObject().Select(member => member.Name), Is.EqualTo(new[] { "responseStatus" }));
            Assert.That(document.RootElement.GetProperty("responseStatus").GetProperty("errorCode").GetString(),
                Is.EqualTo("BadRequest"));
            Assert.That(WholeProbe.Reads, Is.Zero);
        }
    }

    /// <summary>A parameter that did not bind is answered before any other filter runs: one that sets the status
    /// back, before it calls on or after, neither has the handler run without its parameter nor turns the answer
    /// into an empty 200, and one that would answer with a status of its own is not asked.</summary>
    [TestCase("before")]
    [TestCase("after")]
    [TestCase("conflict")]
    public async Task AnInnerFilterDoesNotUndoAParameterThatDidNotBind(string route)
    {
        var (response, body, _) = await GetAsync($"/api/probe/whole/rebind/{route}?records=many").ConfigureAwait(false);
        using var __ = response;
        var (bound, boundBody, _) = await GetAsync($"/api/probe/whole/rebind/{route}?records=2").ConfigureAwait(false);
        using var ___ = bound;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(() =>
            {
                using var document = JsonDocument.Parse(body);
                return document.RootElement.GetProperty("responseStatus").GetProperty("errorCode").GetString();
            }, Is.EqualTo("BadRequest"));
            // With the parameter bound the filters run: two answer as the handler, the third's empty 409 is no result.
            Assert.That(bound.StatusCode, Is.EqualTo(route == "conflict" ? HttpStatusCode.InternalServerError : HttpStatusCode.OK));
            Assert.That(WholeProbe.Handled, Is.EqualTo(route == "conflict" ? 0 : 1), "the handler ran for the bound request alone");
            Assert.That(boundBody, Is.Not.Empty);
        }
    }

    /// <summary>A filter of a group, of a group inside a group, or of the endpoint, added ahead of
    /// <c>ProducesEnvelope</c> or after it, answers through the convention: what it returns in place of the
    /// handler's result, or after it, is refused when it is no envelope.</summary>
    [TestCase("short")]
    [TestCase("replace")]
    [TestCase("before")]
    [TestCase("after")]
    [TestCase("inner/nested")]
    public async Task AnOuterFilterDoesNotAnswerPastTheConvention(string route)
    {
        var (response, body, readFailure) = await GetAsync("/api/probe/outer/" + route).ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            AssertWhole500(response, body, readFailure);
            Assert.That(System.Text.Encoding.UTF8.GetString(body), Does.Not.Contain("plain"));
            AssertTheLogHoldsTheFailureWithinItsRules("/api/probe/outer/" + route);
        }
    }

    [Test]
    public async Task AnOuterFilterThatPassesOrRefusesWithAnEnvelopeAnswersAsAHandlerDoes()
    {
        var (passed, passedBody, _) = await GetAsync("/api/probe/outer/pass").ConfigureAwait(false);
        using var __ = passed;
        var (refused, refusedBody, _) = await GetAsync("/api/probe/outer/refuse").ConfigureAwait(false);
        using var ___ = refused;
        using var passedDocument = JsonDocument.Parse(passedBody);
        using var refusedDocument = JsonDocument.Parse(refusedBody);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(passed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(passed.Content.Headers.ContentLength, Is.EqualTo(passedBody.Length));
            Assert.That(passedDocument.RootElement.GetProperty("result").GetProperty("items").GetArrayLength(), Is.EqualTo(50));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(refusedDocument.RootElement.GetProperty("responseStatus").GetProperty("message").GetString(),
                Is.EqualTo("The group refuses."));
            Assert.That(WholeProbe.Reads, Is.EqualTo(1), "the pass serialized once, the refusal not at all");
        }
    }

    /// <summary>The application's own endpoints, in both shapes, answer with a stated length: each went through
    /// the whole write, not through a result that streams.</summary>
    [TestCase("/api/overview")]
    [TestCase("/api/reports")]
    [TestCase("/api/reports/layout")]
    [TestCase("/api/reports/layout/records?limit=100")]
    public async Task TheApplicationsEndpointsStateTheirLength(string path)
    {
        var (response, body, readFailure) = await GetAsync(path).ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(readFailure, Is.Null);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentLength, Is.EqualTo(body.Length));
            Assert.That(response.Headers.TransferEncodingChunked, Is.Not.True);
            Assert.That(response.Content.Headers.ContentType?.ToString(), Is.EqualTo("application/json; charset=utf-8"));
        }
    }
}
