using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceModel;

/// <summary><c>POST /api/session</c>: exchanges an API key for the browser's session cookie.</summary>
public sealed class CreateSession
{
    /// <summary>The key as <c>install.sh</c> wrote it to the operator's <c>~/.config/atr-webui/api-key</c>.</summary>
    public required string ApiKey { get; set; }
}

/// <summary>The session the response's <c>Set-Cookie</c> starts. The cookie itself is not readable by a script.</summary>
public sealed class CreateSessionResponse
{
    /// <summary>When the session ends at the latest, UTC: the sign-in time plus the absolute lifetime. A session
    /// left unused for the idle timeout ends earlier.</summary>
    public required DateTimeOffset ExpiresAt { get; set; }
}

public sealed class CreateSessionResponseDTO : IHasResponseStatus
{
    public CreateSessionResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}

/// <summary><c>DELETE /api/session</c>: expires the session cookie.</summary>
public sealed class DeleteSession
{
}

/// <summary>Empty: the response's <c>Set-Cookie</c> is the whole effect.</summary>
public sealed class DeleteSessionResponse
{
}

public sealed class DeleteSessionResponseDTO : IHasResponseStatus
{
    public DeleteSessionResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
