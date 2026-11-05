namespace ATR.WebUI.ServiceModel.Types;

/// <summary>
/// An envelope whose <see cref="ResponseStatus"/> the error pipeline sets. Server-side only: OpenAPI does not emit
/// interfaces, so the schema shows each envelope as a concrete object.
/// </summary>
public interface IHasResponseStatus
{
    ResponseStatus? ResponseStatus { get; set; }
}
