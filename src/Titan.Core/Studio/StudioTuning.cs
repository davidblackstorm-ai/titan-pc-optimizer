using VoltMachyne.Titan.Core.Storage;

namespace VoltMachyne.Titan.Core.Studio;

public sealed record PowerPlan(Guid Id, string Name);

/// <summary>Windows power plans through the documented power API (powrprof). Null or false: not readable / refused.</summary>
public interface IPowerPlanProvider
{
    IReadOnlyList<PowerPlan>? List();

    Guid? Active();

    bool SetActive(Guid plan);

    /// <summary>USB selective suspend on mains power for that plan: 0 off, 1 on.</summary>
    uint? ReadUsbSuspend(Guid plan);

    bool WriteUsbSuspend(Guid plan, uint value);
}

public sealed class NoPowerPlanProvider : IPowerPlanProvider
{
    public IReadOnlyList<PowerPlan>? List() => null;

    public Guid? Active() => null;

    public bool SetActive(Guid plan) => false;

    public uint? ReadUsbSuspend(Guid plan) => null;

    public bool WriteUsbSuspend(Guid plan, uint value) => false;
}

/// <summary>What was there before Studio Mode changed anything: written to disk BEFORE the first change, so Annulla works after a crash too.</summary>
/// <remarks><see cref="UsbPlan"/>: the plan whose USB setting was changed (the plan active while Studio Mode is on).</remarks>
public sealed record StudioSnapshot(Guid PreviousPlan, Guid TargetPlan, Guid UsbPlan, uint? UsbSuspendBefore, bool PlanChanged, bool UsbChanged, DateTimeOffset Taken);

public sealed record StudioResult(bool Ok, string Code);

/// <summary>
/// Studio Mode tuning: only the power plan (switch to the existing «High performance» / «Ultimate performance» plan) and USB
/// selective suspend on mains power, both reversible with one click. Never creates or deletes plans, never touches audio devices,
/// drivers, ARC or notifications (Windows has no supported API to switch notifications off for another app).
/// </summary>
public static class StudioTuning
{
    private static bool DropDamaged(string file)
    {
        try
        {
            if (!AtomicFile.KeepCorruptCopy(file, File.ReadAllBytes(file)))
            {
                return false;
            }

            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    /// <summary>The existing performance plan to use, or null (the PC has none: Titan does not create one).</summary>
    public static PowerPlan? Target(IReadOnlyList<PowerPlan>? plans) =>
        plans?.FirstOrDefault(p => p.Id == HighPerformance) ?? plans?.FirstOrDefault(p => p.Id == UltimatePerformance);

    public static StudioSnapshot? ReadSnapshot(string file) => ReadSnapshot(file, out _);

    /// <summary>
    /// The way back, if any. <paramref name="damaged"/>: a file is there but cannot be read whole (torn, held): Studio Mode
    /// counts as on, nothing new is applied over it, and Annulla puts Windows' own defaults back.
    /// </summary>
    public static StudioSnapshot? ReadSnapshot(string file, out bool damaged)
    {
        damaged = false;
        if (!File.Exists(file))
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            damaged = true;
            return null;
        }

        try
        {
            var s = System.Text.Json.JsonSerializer.Deserialize<StudioSnapshot>(AtomicFile.Decode(bytes), AtomicFile.JsonOptions);
            damaged = s is null;
            return s;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            damaged = true;
            _ = AtomicFile.KeepCorruptCopy(file, bytes);
            return null;
        }
    }

    /// <summary>On while a way back (whole or damaged) is on disk.</summary>
    public static bool IsOn(string file) => File.Exists(file);

    public static StudioResult Apply(IPowerPlanProvider power, string snapshotFile, bool plan, bool usb, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(power);
        if (ReadSnapshot(snapshotFile, out var damaged) is not null || damaged)
        {
            return new StudioResult(false, damaged ? "studio.snapshot-damaged" : "studio.already-on");
        }

        if (!plan && !usb)
        {
            return new StudioResult(false, "studio.nothing-chosen");
        }

        if (power.Active() is not { } active)
        {
            return new StudioResult(false, "studio.power-unreadable");
        }

        var target = plan ? Target(power.List())?.Id : active;
        if (target is not { } targetId)
        {
            return new StudioResult(false, "studio.no-performance-plan");
        }

        var usbBefore = usb ? power.ReadUsbSuspend(targetId) : null;
        if (usb && usbBefore is null)
        {
            return new StudioResult(false, "studio.power-unreadable");
        }

        var snap = new StudioSnapshot(active, targetId, targetId, usbBefore, plan && active != targetId, usb && usbBefore != 0, now);
        if (!snap.PlanChanged && !snap.UsbChanged)
        {
            return new StudioResult(true, "studio.already-set");
        }

        AtomicFile.WriteJson(snapshotFile, snap); // first the way back, then the change
        var ok = (!snap.UsbChanged || power.WriteUsbSuspend(targetId, 0))
            && (!snap.PlanChanged || power.SetActive(targetId))
            && power.Active() == targetId
            && (!snap.UsbChanged || power.ReadUsbSuspend(targetId) == 0);
        if (!ok)
        {
            // Verified failure: put everything back, and say what really happened.
            var back = Revert(power, snapshotFile);
            return new StudioResult(false, back.Ok ? "studio.apply-failed" : "studio.apply-failed-not-reverted");
        }

        return new StudioResult(true, "studio.applied");
    }

    public static StudioResult Revert(IPowerPlanProvider power, string snapshotFile)
    {
        ArgumentNullException.ThrowIfNull(power);
        if (ReadSnapshot(snapshotFile, out var damaged) is not { } snap)
        {
            if (!damaged)
            {
                return new StudioResult(false, "studio.nothing-to-revert");
            }

            // What was there before cannot be read any more: Windows' own defaults (Balanced plan, USB selective suspend on)
            // are put back. The damaged file goes only once a byte-exact copy of it exists.
            if (power.Active() is not { } now)
            {
                return new StudioResult(false, "studio.revert-failed");
            }

            // Balanced if the PC has it; otherwise the first plan that is not a performance plan; otherwise the plan stays.
            var plans = power.List() ?? [];
            var back = plans.Any(p => p.Id == Balanced) ? Balanced
                : plans.FirstOrDefault(p => p.Id != HighPerformance && p.Id != UltimatePerformance)?.Id;
            var usbOk = power.ReadUsbSuspend(now) == 1 || (power.WriteUsbSuspend(now, 1) && power.ReadUsbSuspend(now) == 1);
            var planOk = back is not { } b || now == b || (power.SetActive(b) && power.Active() == b);
            if (!usbOk || !planOk || !DropDamaged(snapshotFile))
            {
                return new StudioResult(false, "studio.revert-failed-damaged");
            }

            return new StudioResult(true, back is null ? "studio.reverted-defaults-plan-kept" : "studio.reverted-defaults");
        }

        var ok = true;
        if (snap.UsbChanged && snap.UsbSuspendBefore is { } before && power.ReadUsbSuspend(snap.UsbPlan) != before)
        {
            ok &= power.WriteUsbSuspend(snap.UsbPlan, before) && power.ReadUsbSuspend(snap.UsbPlan) == before;
        }

        // A step whose state is already back (e.g. the plan change was never accepted) is not asked again.
        if (snap.PlanChanged && power.Active() != snap.PreviousPlan)
        {
            ok &= power.SetActive(snap.PreviousPlan) && power.Active() == snap.PreviousPlan;
        }

        if (!ok)
        {
            return new StudioResult(false, "studio.revert-failed"); // snapshot kept: the user can try again
        }

        File.Delete(snapshotFile);
        return new StudioResult(true, "studio.reverted");
    }
}
