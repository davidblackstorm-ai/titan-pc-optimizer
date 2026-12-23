using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Presentation.Localization;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>One plugin removal kept in the quarantine: every file of that plugin, restorable together.</summary>
public sealed record QuarantinedPlugin(string OperationId, string Name, IReadOnlyList<QuarantineItem> Items, long Bytes, DateTimeOffset When, string OriginalPath)
{
    public string Display => Name + " · " + Format.Bytes(Bytes) + " · " + Format.Date(When) + "\n" + OriginalPath;

    public static QuarantinedPlugin From(string operationId, IReadOnlyList<QuarantineItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        // The plugin is the outermost path segment ending in .vst3, .clap or .dll (a bundle holds many files).
        var first = items.OrderBy(i => i.OriginalPath.Length).First().OriginalPath;
        var parts = first.Split('\\');
        var at = Array.FindIndex(parts, p => p.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".clap", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        var path = at >= 0 ? string.Join('\\', parts.Take(at + 1)) : first;
        var name = at >= 0 ? System.IO.Path.GetFileNameWithoutExtension(parts[at]) : System.IO.Path.GetFileName(first);
        return new QuarantinedPlugin(operationId, name, items, items.Sum(i => i.Size), items.Max(i => i.QuarantinedUtc), path);
    }
}
