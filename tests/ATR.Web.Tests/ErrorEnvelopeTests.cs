using System.Net;
using System.Text.Json;
using ATR.Web.Platform.Endpoints;
using ATR.Web.Platform.Errors;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ATR.Web.Tests;

/// <summary>Every path of the error pipeline writes the envelope, in Production and in Development.</summary>
[TestFixture("Production")]
[TestFixture("Development")]
public sealed class ErrorEnvelopeTests(string environment)
{
    private TestHost _host = null!;

    private bool Development => environment == "Development";

    [OneTimeSetUp]
    public async Task StartAsync() => _host = await TestHost.StartAsync(environment, Probe.Map).ConfigureAwait(false);

    [OneTimeTearDown]
    public async Task StopAsync() => await _host.DisposeAsync().ConfigureAwait(false);

    private async Task<(HttpResponseMessage Response, JsonElement Body)> SendAsync(HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (method != HttpMethod.Get)
        {
            // The access gate refuses a request that is not a GET without the service's own origin.
            request.Headers.Add("Origin", TestHost.Origin);
        }

        var response = await _host.Client.SendAsync(request).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        return (response, document.RootElement.Clone());
    }

    private static void AssertError(HttpResponseMessage response, JsonElement body, HttpStatusCode status, string errorCode)
    {
        Assert.That(response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True, "Cache-Control: no-store");
        Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "responseStatus" }),
            "the envelope carries responseStatus and no result");
        var responseStatus = body.GetProperty("responseStatus");
        Assert.That(responseStatus.GetProperty("errorCode").GetString(), Is.EqualTo(errorCode));
        Assert.That(responseStatus.GetProperty("meta").GetProperty("traceId").GetString(), Is.Not.Empty);
    }

    [Test]
    public async Task ASuccessIsTheEnvelopeWithResultAlone()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/probe/ok").ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "result" }));
            var summary = body.GetProperty("result").GetProperty("summary");
            Assert.That(summary.GetProperty("verdict").GetString(), Is.EqualTo("NotCollected"), "an enum is its member's name");
            Assert.That(summary.GetProperty("kind").GetString(), Is.EqualTo("Records"));
            Assert.That(summary.GetProperty("name").GetString(), Is.EqualTo("post-upgrade"));
            Assert.That(summary.TryGetProperty("counts", out var _), Is.False, "a null is omitted");
            Assert.That(summary.GetProperty("stale").GetBoolean(), Is.False, "a false is written");
        }
    }

    [Test]
    public async Task AnUnhandledExceptionIsA500WhoseDetailStaysInTheLogOutsideDevelopment()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/probe/throw").ConfigureAwait(false);
        using var _ = response;
        var status = body.GetProperty("responseStatus");
        using (Assert.EnterMultipleScope())
        {
            AssertError(response, body, HttpStatusCode.InternalServerError, "InternalServerError");
            if (Development)
            {
                Assert.That(status.GetProperty("stackTrace").GetString(), Does.Contain(nameof(InvalidOperationException)));
            }
            else
            {
                Assert.That(status.GetProperty("message").GetString(), Is.EqualTo(ExceptionMapper.GenericMessage));
                Assert.That(status.TryGetProperty("stackTrace", out var _), Is.False);
                Assert.That(body.GetRawText(), Does.Not.Contain(Probe.LeakedPath));
            }
        }
    }

    [Test]
    public async Task AnUnavailableSnapshotIsA503WithItsOwnMessageAndWithoutThePath()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/probe/unavailable").ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            AssertError(response, body, HttpStatusCode.ServiceUnavailable, "SnapshotUnavailable");
            Assert.That(body.GetProperty("responseStatus").GetProperty("message").GetString(),
                Is.EqualTo("The report snapshot could not be read."));
            if (!Development)
            {
                Assert.That(body.GetRawText(), Does.Not.Contain(Probe.LeakedPath));
            }
        }
    }

    [Test]
    public async Task AValidationResultIsA400WithOneErrorPerField()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/probe/validation").ConfigureAwait(false);
        using var _ = response;
        using (Assert.EnterMultipleScope())
        {
            AssertError(response, body, HttpStatusCode.BadRequest, "InclusiveBetween");
            var status = body.GetProperty("responseStatus");
            Assert.That(status.GetProperty("message").GetString(), Is.EqualTo("take is 1 to 100."));
            var error = status.GetProperty("errors").EnumerateArray().Single();
            Assert.That(error.GetProperty("fieldName").GetString(), Is.EqualTo("Take"));
            Assert.That(error.GetProperty("errorCode").GetString(), Is.EqualTo("InclusiveBetween"));
        }
    }

    [Test]
    public void AValidationResultWithoutAFieldIsRefused() =>
        Assert.That(() => EnvelopeErrorResult.Validation([]), Throws.TypeOf<ArgumentException>());

    /// <summary>The code of a failure without one of its own is the framework's name of its status.</summary>
    [TestCase(400, "BadRequest")]
    [TestCase(404, "NotFound")]
    [TestCase(405, "MethodNotAllowed")]
    [TestCase(413, "RequestEntityTooLarge")]
    [TestCase(415, "UnsupportedMediaType")]
    [TestCase(500, "InternalServerError")]
    [TestCase(503, "ServiceUnavailable")]
    [TestCase(599, "Error")]
    public void AStatusHasTheCodeOfItsName(int statusCode, string errorCode) =>
        Assert.That(EnvelopeErrorWriter.ErrorCodeFor(statusCode), Is.EqualTo(errorCode));

    [Test]
    public async Task ANotFoundResultIsA404()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/probe/missing").ConfigureAwait(false);
        using var _ = response;
        AssertError(response, body, HttpStatusCode.NotFound, "NotFound");
    }

    [Test]
    public async Task AParameterTheFrameworkCannotBindIsA400Envelope()
    {
        // Development throws BadHttpRequestException into the exception handler; Production returns an empty 400
        // that the status-code pages hand to the problem-details writer.
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/probe/bind?take=abc").ConfigureAwait(false);
        using var _ = response;
        AssertError(response, body, HttpStatusCode.BadRequest, "BadRequest");
    }

    [TestCase("GET", "/api/x")]
    [TestCase("GET", "/api")]
    [TestCase("POST", "/api/probe/ok")]
    [TestCase("DELETE", "/api/reports/layout")]
    public async Task AnApiRouteWithoutAnEndpointIsA404ErrorResponse(string method, string path)
    {
        var (response, body) = await SendAsync(new HttpMethod(method), path).ConfigureAwait(false);
        using var _ = response;
        AssertError(response, body, HttpStatusCode.NotFound, "NotFound");
    }
}

/// <summary>The host refuses to start with an <c>/api</c> endpoint that would answer an error outside the
/// envelope.</summary>
[TestFixture]
public sealed class EnvelopeStartupCheckTests
{
    [Test]
    public void AnApiEndpointWithoutProducesEnvelopeStopsTheBuild()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/api/bare", () => "x").WithName("GetBare")));
        Assert.That(thrown!.Message, Does.Contain("/api/bare"));
    }

    [Test]
    public void AnUppercaseApiEndpointWithoutProducesEnvelopeStopsTheBuild()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/API/bare", () => "x").WithName("GetBare")));
        Assert.That(thrown!.Message, Does.Contain("/API/bare"));
    }

    [Test]
    public void AnApiEndpointWithoutANameStopsTheBuild()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/api/anonymous", () => TypedResults.Ok(new GetProbeResponse()))
                .ProducesEnvelope<GetProbeResponse>()));
        Assert.That(thrown!.Message, Does.Contain("/api/anonymous"));
    }

    /// <summary>The metadata is public, so a route can carry it without the convention that installs the whole
    /// write beside it: such a route would answer 200 with a plain-text body. The start reads the convention's own
    /// mark.</summary>
    [Test]
    public void AnApiEndpointWithTheEnvelopeMetadataAloneStopsTheBuild()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/api/marked", () => "x")
                .WithMetadata(new EnvelopeMetadata(typeof(GetProbeResponse)))
                .Produces<GetProbeResponse>(StatusCodes.Status200OK, "application/json")
                .WithName("GetMarked")));
        Assert.That(thrown!.Message, Does.Contain("/api/marked"));
    }

    /// <summary>The error writer reads the last metadata of an endpoint: a second one, of another envelope, would
    /// have it write an envelope the convention did not declare.</summary>
    [Test]
    public void AnApiEndpointWhoseEnvelopeMetadataIsNotTheConventionsStopsTheBuild()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/api/remarked", () => TypedResults.Ok(new GetProbeResponse()))
                .ProducesEnvelope<GetProbeResponse>()
                .WithMetadata(new EnvelopeMetadata(typeof(ErrorResponse)))
                .WithName("GetRemarked")));
        Assert.That(thrown!.Message, Does.Contain("/api/remarked"));
    }

    /// <summary>A filter that a convention after <c>ProducesEnvelope</c> puts at the head of the endpoint's list
    /// would stand outside the whole write; <c>AddEndpointFilter</c> appends. The endpoint is not built.</summary>
    [Test]
    public void AFilterPlacedAheadOfTheConventionsStopsTheBuild()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/api/ahead", () => TypedResults.Ok(new GetProbeResponse()))
                .ProducesEnvelope<GetProbeResponse>()
                .WithName("GetAhead")
                .Add(endpoint => endpoint.FilterFactories.Insert(0,
                    (_, _) => _ => ValueTask.FromResult<object?>(TypedResults.Text("bypassed"))))));
        Assert.That(thrown!.Message, Does.Contain("/api/ahead"));
    }

    /// <summary>Declared twice, the second filter would stand outside the first and be handed the bytes the first
    /// made, which is no result it knows: every answer would be a 500.</summary>
    [Test]
    public void AnEndpointThatDeclaresAnEnvelopeTwiceStopsTheBuild()
    {
        var same = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/api/twice", () => TypedResults.Ok(new GetProbeResponse()))
                .ProducesEnvelope<GetProbeResponse>()
                .ProducesEnvelope<GetProbeResponse>()
                .WithName("GetTwice")));
        var other = Assert.Throws<InvalidOperationException>(() =>
            TestHost.Build("Production", app => app.MapGet("/api/two", () => TypedResults.Ok(new GetProbeResponse()))
                .ProducesEnvelope<GetProbeResponse>()
                .ProducesEnvelope<ErrorResponse>()
                .WithName("GetTwo")));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(same!.Message, Does.Contain("/api/twice"));
            Assert.That(other!.Message, Does.Contain("/api/two"));
        }
    }

    [Test]
    public async Task AnEndpointOutsideApiIsNotChecked()
    {
        await using var app = TestHost.Build("Production", app => app.MapGet("/elsewhere", () => "x"));
        Assert.That(app, Is.Not.Null);
    }
}
