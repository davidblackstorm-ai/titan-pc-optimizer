using VoltMachyne.Titan.Core.Studio;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class StudioTuningTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("titan-studio-").FullName;

    private string Snap => Path.Combine(_dir, "studio-snapshot.json");

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Apply_then_revert_puts_back_the_plan_and_the_usb_setting()
    {
        var p = new FakePower();
        var r = StudioTuning.Apply(p, Snap, plan: true, usb: true, DateTimeOffset.UnixEpoch);
        Assert.True(r.Ok, r.Code);
        Assert.Equal(StudioTuning.HighPerformance, p.Current);
        Assert.Equal(0u, p.Usb[StudioTuning.HighPerformance]);
        Assert.True(File.Exists(Snap));
        Assert.Equal("studio.already-on", StudioTuning.Apply(p, Snap, true, true, DateTimeOffset.UnixEpoch).Code);

        Assert.True(StudioTuning.Revert(p, Snap).Ok);
        Assert.Equal(StudioTuning.Balanced, p.Current);
        Assert.Equal(1u, p.Usb[StudioTuning.HighPerformance]);
        Assert.False(File.Exists(Snap));
    }

    [Fact]
    public void A_change_that_does_not_take_is_rolled_back_at_once()
    {
        var p = new FakePower { IgnoreSetActive = true };
        var r = StudioTuning.Apply(p, Snap, plan: true, usb: true, DateTimeOffset.UnixEpoch);
        Assert.False(r.Ok);
        Assert.Equal("studio.apply-failed", r.Code);
        Assert.Equal(StudioTuning.Balanced, p.Current);
        Assert.Equal(1u, p.Usb[StudioTuning.HighPerformance]); // USB write undone too
        Assert.False(File.Exists(Snap));
    }

    [Fact]
    public void Without_a_performance_plan_nothing_is_created_and_usb_only_uses_the_active_plan()
    {
        var p = new FakePower();
        p.Plans.RemoveAll(x => x.Id == StudioTuning.HighPerformance);
        Assert.Equal("studio.no-performance-plan", StudioTuning.Apply(p, Snap, plan: true, usb: false, DateTimeOffset.UnixEpoch).Code);
        Assert.Equal(2, p.Plans.Count);
        Assert.False(File.Exists(Snap));

        Assert.True(StudioTuning.Apply(p, Snap, plan: false, usb: true, DateTimeOffset.UnixEpoch).Ok);
        Assert.Equal(StudioTuning.Balanced, p.Current);
        Assert.Equal(0u, p.Usb[StudioTuning.Balanced]);
        Assert.True(StudioTuning.Revert(p, Snap).Ok);
        Assert.Equal(1u, p.Usb[StudioTuning.Balanced]);
    }

    [Fact]
    public void The_snapshot_survives_a_restart_and_a_failed_revert_keeps_it()
    {
        var p = new FakePower();
        Assert.True(StudioTuning.Apply(p, Snap, true, false, DateTimeOffset.UnixEpoch).Ok);
        var after = new FakePower { Current = StudioTuning.HighPerformance, IgnoreSetActive = true }; // «new process»
        Assert.False(StudioTuning.Revert(after, Snap).Ok);
        Assert.True(File.Exists(Snap));
        after.IgnoreSetActive = false;
        Assert.True(StudioTuning.Revert(after, Snap).Ok);
        Assert.Equal(StudioTuning.Balanced, after.Current);
    }

    [Fact]
    public void A_refused_plan_change_is_put_back_honestly_and_studio_is_off_again()
    {
        var p = new FakePower { IgnoreSetActive = true }; // group policy forces the plan
        var r = StudioTuning.Apply(p, Snap, plan: true, usb: true, DateTimeOffset.UnixEpoch);
        Assert.Equal("studio.apply-failed", r.Code); // the plan never changed, the USB setting was put back
        Assert.Equal(1u, p.Usb[StudioTuning.HighPerformance]);
        Assert.False(StudioTuning.IsOn(Snap));
    }

    [Fact]
    public void A_torn_way_back_is_never_built_on_and_undo_puts_windows_defaults_back()
    {
        var p = new FakePower();
        Assert.True(StudioTuning.Apply(p, Snap, plan: true, usb: true, DateTimeOffset.UnixEpoch).Ok);
        var bytes = File.ReadAllBytes(Snap);
        File.WriteAllBytes(Snap, bytes[..(bytes.Length / 2)]); // power cut
        Assert.True(StudioTuning.IsOn(Snap));
        Assert.Equal("studio.snapshot-damaged", StudioTuning.Apply(p, Snap, true, true, DateTimeOffset.UnixEpoch).Code);
        var back = StudioTuning.Revert(p, Snap);
        Assert.Equal("studio.reverted-defaults", back.Code);
        Assert.Equal(StudioTuning.Balanced, p.Current);
        Assert.Equal(1u, p.Usb[StudioTuning.HighPerformance]);
        Assert.False(StudioTuning.IsOn(Snap));
        Assert.Equal(bytes[..(bytes.Length / 2)], File.ReadAllBytes(Snap + ".corrupt")); // the damaged file is kept exactly
    }

    [Fact]
    public void A_torn_way_back_on_a_pc_without_balanced_still_turns_studio_off_honestly()
    {
        var p = new FakePower();
        p.Plans.RemoveAll(x => x.Id == StudioTuning.Balanced);
        p.Plans.RemoveAll(x => x.Id != StudioTuning.HighPerformance);
        var oem = Guid.NewGuid();
        p.Plans.Add(new PowerPlan(oem, "OEM"));
        p.Current = oem;
        p.Usb[oem] = 1;
        Assert.True(StudioTuning.Apply(p, Snap, plan: true, usb: true, DateTimeOffset.UnixEpoch).Ok);
        File.WriteAllText(Snap, "{ torn");
        var r = StudioTuning.Revert(p, Snap);
        Assert.True(r.Ok, r.Code);
        Assert.Equal("studio.reverted-defaults", r.Code); // back to the PC's own, non-performance plan
        Assert.Equal(oem, p.Current);
        Assert.False(StudioTuning.IsOn(Snap));
    }

    private sealed class FakePower : IPowerPlanProvider
    {
        public List<PowerPlan> Plans { get; } =
        [
            new(StudioTuning.Balanced, "Bilanciato"), new(StudioTuning.HighPerformance, "Prestazioni elevate"), new(Guid.NewGuid(), "Risparmio energia"),
        ];

        public Dictionary<Guid, uint> Usb { get; } = new() { [StudioTuning.Balanced] = 1, [StudioTuning.HighPerformance] = 1 };

        public Guid Current { get; set; } = StudioTuning.Balanced;

        public bool IgnoreSetActive { get; set; }

        public IReadOnlyList<PowerPlan>? List() => Plans;

        public Guid? Active() => Current;

        public bool SetActive(Guid plan)
        {
            if (!IgnoreSetActive)
            {
                Current = plan;
            }

            return true;
        }

        public uint? ReadUsbSuspend(Guid plan) => Usb.TryGetValue(plan, out var v) ? v : null;

        public bool WriteUsbSuspend(Guid plan, uint value)
        {
            Usb[plan] = value;
            return true;
        }
    }
}
