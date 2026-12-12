using ATR.WebUI.ServiceInterface.Access;
using ATR.WebUI.ServiceInterface.Errors;
using ATR.WebUI.ServiceModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace ATR.WebUI.ServiceInterface.Endpoints;

public static class SessionEndpoints
{
    /// <summary>The largest sign-in body read. A key is 77 characters; the endpoint answers before any credential
    /// is checked, so it does not read what a client chooses to send.</summary>
    public const long MaxSignInBodyLength = 1024;

    /// <summary>
    /// <c>POST /api/session</c> and <c>DELETE /api/session</c>, the browser's sign-in and sign-out. Both answer
    /// without a credential and, as every route that is not a GET, only to a request from the service's own origin
    /// (<see cref="AccessGate"/>). A script does not use them: it sends its key in <c>X-Api-Key</c> on each request.
    /// </summary>
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/session", SignIn)
            .ProducesEnvelope<CreateSessionResponseDTO>()
            .AllowWithoutCredential()
            .WithMetadata(new SignInBodyLimit())
            .WithTags("Session")
            .WithName("CreateSession");
        endpoints.MapDelete("/api/session", SignOut)
            .ProducesEnvelope<DeleteSessionResponseDTO>()
            .AllowWithoutCredential()
            .WithTags("Session")
            .WithName("DeleteSession");
        return endpoints;
    }

    /// <summary>Answers a valid key with the session cookie, so the page that sent the key does not keep it.</summary>
    private static Results<Ok<CreateSessionResponseDTO>, EnvelopeErrorResult> SignIn(CreateSession request,
        HttpContext context, AccessGate gate)
    {
        // Before the key is looked at: a sign-in under the wrong name is not a failed key.
        if (!gate.IsSessionHost(context.Request))
        {
            return gate.RefuseOtherHost(context.Request);
        }

        var (key, refusal) = gate.CheckKey(request.ApiKey);
        if (key is null)
        {
            return refusal!;
        }

        return TypedResults.Ok(new CreateSessionResponseDTO
        {
            Result = new CreateSessionResponse { ExpiresAt = gate.SignIn(context, key) },
        });
    }

    private static Ok<DeleteSessionResponseDTO> SignOut(HttpContext context)
    {
        AccessGate.ExpireCookie(context);
        return TypedResults.Ok(new DeleteSessionResponseDTO { Result = new DeleteSessionResponse() });
    }

    /// <summary>Routing sets the server's body limit for the request from this, before the body is bound.</summary>
    private sealed class SignInBodyLimit : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => MaxSignInBodyLength;
    }
}
