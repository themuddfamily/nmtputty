namespace NmTputty.Core.Models;

public sealed class TerminalPaneLayout
{
    public List<double> ColumnWeights { get; set; } = [];

    public List<double> RowWeights { get; set; } = [];

    public TerminalPaneLayout Copy()
    {
        return new TerminalPaneLayout
        {
            ColumnWeights = [.. ColumnWeights],
            RowWeights = [.. RowWeights]
        };
    }
}
