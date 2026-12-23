using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Core.Tests;

internal sealed class Gate : IModificationGate
{
    public string Result { get; set; } = RefusalCodes.None;

    public string CheckModificationsAllowed() => Result;
}

internal sealed class MemoryAudit : IAuditLog
{
    public List<(string Module, string Event, string Outcome, string? Target)> Entries { get; } = [];

    public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null) =>
        Entries.Add((module, evt, outcome, target));

    public IReadOnlyList<AuditEntry> ReadRecent(int max) => [];
}

/// <summary>Wires the real executor and handlers to the in-memory file system.</summary>
internal sealed class ExecutorHarness
{
    public const string Temp = @"C:\Users\mario\AppData\Local\Temp";
    public const string QRoot = @"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine";
    public const string Sandbox = @"C:\Users\mario";

    public ExecutorHarness()
    {
        Fs.AddDirectory(Temp);
        Fs.AddDirectory(QRoot);
        Policy = new ProtectionPolicy(TestLocations.Default());
        Store = new QuarantineStore(QRoot, new InMemoryQuarantineIndex());
        Executor = new OperationExecutor(
            [
                new QuarantineFileHandler(Policy, Fs, Store, Time),
                new QuarantineRestoreHandler(Policy, Fs, Store),
                new QuarantinePurgeHandler(Fs, Store),
                new RecycleFileHandler(Policy, Fs),
                new RenameFileHandler(Policy, Fs),
            ],
            Gate,
            Audit,
            Time);
    }

    public InMemoryFileSystem Fs { get; } = new();

    public FakeTime Time { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public Gate Gate { get; } = new();

    public MemoryAudit Audit { get; } = new();

    public ProtectionPolicy Policy { get; }

    public QuarantineStore Store { get; }

    public OperationExecutor Executor { get; }

    public OperationScope TempScope { get; } = new("cleaner", [Temp]);

    public PlannedAction Quarantine(string id, string path, RiskLevel risk = RiskLevel.Low)
    {
        var e = Fs.Probe(path);
        return new PlannedAction(id, ActionKind.QuarantineFile, path, e?.Identity, e?.Size ?? 0, risk, "test", true);
    }

    public OperationPlan Plan(params PlannedAction[] actions) => new("cleaner", "test", TempScope, actions, Time.Now);

    public Confirmation ConfirmAll(OperationPlan plan, RiskLevel ack = RiskLevel.Medium) =>
        Confirmation.For(plan, plan.Actions.Select(a => a.Id), ack, Time.Now);

    public void AssertNoMutationOutside(string root)
    {
        foreach (var m in Fs.Mutations)
        {
            Assert.True(WindowsPath.IsSameOrUnder(m, root), $"Mutation escaped the sandbox: {m}");
        }
    }
}
