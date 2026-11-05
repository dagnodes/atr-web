namespace ATR.WebUI.ServiceModel.Types;

/// <summary>The envelope of a request that matched no endpoint, such as an unknown <c>/api/*</c> route.</summary>
public sealed class ErrorResponse : IHasResponseStatus
{
    public ResponseStatus? ResponseStatus { get; set; }
}
