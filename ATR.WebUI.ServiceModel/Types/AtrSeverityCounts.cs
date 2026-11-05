namespace ATR.WebUI.ServiceModel.Types;

/// <summary>Records per severity, counted after an unknown severity folds to attention.</summary>
public sealed class AtrSeverityCounts
{
    public int Ok { get; set; }

    public int Info { get; set; }

    public int Attention { get; set; }

    public int Unreadable { get; set; }
}
