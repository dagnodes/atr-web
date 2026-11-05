namespace ATR.WebUI.ServiceModel.Types;

/// <summary>The severity of one record. A token outside this set reads as <see cref="Attention"/>.</summary>
public enum AtrSeverity
{
    Ok,
    Info,
    Attention,
    Unreadable,
}
