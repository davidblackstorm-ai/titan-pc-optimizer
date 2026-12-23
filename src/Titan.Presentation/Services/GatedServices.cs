using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Utilities;

namespace VoltMachyne.Titan.Presentation.Services;

/// <summary>Starts read-only tools freely; a tool that changes the PC only while changes are allowed.</summary>
internal sealed class GatedToolLauncher(IToolLauncher inner, Func<string> refusal) : IToolLauncher
{
    public static bool ChangesThePc(ToolKind kind) =>
        kind is ToolKind.SystemFileChecker or ToolKind.DismRestoreHealth or ToolKind.Uninstaller or ToolKind.WingetUpgrade;
    // Disk Cleanup (cleanmgr) is Windows' own tool, opened like Storage settings: the user chooses and confirms there.

    public bool Launch(ToolCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return (!ChangesThePc(command.Kind) || refusal() == RefusalCodes.None) && inner.Launch(command);
    }
}

/// <summary>The Recycle Bin is read freely and emptied only while changes are allowed.</summary>
internal sealed class GatedRecycleBin(IRecycleBin inner, Func<string> refusal) : IRecycleBin
{
    public (long Bytes, long Items)? Query() => inner.Query();

    public FsResult Empty() => refusal() is var r && r != RefusalCodes.None ? FsResult.Fail(r) : inner.Empty();
}
