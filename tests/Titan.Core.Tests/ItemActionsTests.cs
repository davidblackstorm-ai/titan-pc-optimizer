using VoltMachyne.Titan.Core.Exclusions;
using VoltMachyne.Titan.Core.Items;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>Per-row actions on analysed files: Apri, Mostra nella cartella, Sposta in quarantena, Non toccare mai più.</summary>
public class ItemActionsTests
{
    private const string Docs = @"C:\Users\mario\Documents";
    private readonly ExecutorHarness _h = new();

    public ItemActionsTests() => _h.Fs.AddDirectory(Docs);

    [Fact]
    public void A_file_on_another_drive_than_the_quarantine_is_told_before_any_confirmation()
    {
        _h.Fs.AddFile(Docs + @"\video.mp4", 5_000_000);
        var plan = ItemActions.PlanQuarantine(_h.Policy, _h.Fs, Docs, [Docs + @"\video.mp4"], _h.Time.Now, @"D:\TITAN\Quarantine");
        var a = Assert.Single(plan.Actions);
        Assert.Equal(RiskLevel.Blocked, a.Risk);
        Assert.Equal(ReasonCodes.DifferentVolume, a.ReasonCode);
        var caps = ItemActions.Capabilities(_h.Policy, _h.Fs, Docs + @"\video.mp4", Docs, @"D:\TITAN\Quarantine");
        Assert.False(caps.CanQuarantine);
        Assert.True(ItemActions.Capabilities(_h.Policy, _h.Fs, Docs + @"\video.mp4", Docs, @"C:\TITAN\Quarantine").CanQuarantine);
    }

    [Fact]
    public void A_big_file_goes_to_quarantine_only_after_confirmation_and_comes_back()
    {
        _h.Fs.AddFile(Docs + @"\video.mp4", 5_000_000);
        var plan = ItemActions.PlanQuarantine(_h.Policy, _h.Fs, Docs, [Docs + @"\video.mp4"], _h.Time.Now);
        var a = Assert.Single(plan.Actions);
        Assert.Equal(RiskLevel.Medium, a.Risk);
        Assert.True(a.Reversible);
        Assert.Empty(_h.Fs.Mutations); // the dry-run changes nothing

        var report = _h.Executor.Execute(plan, _h.ConfirmAll(plan), CancellationToken.None);
        Assert.True(report.Executed);
        Assert.False(_h.Fs.Exists(Docs + @"\video.mp4"));
        var item = Assert.Single(_h.Store.Items);
        Assert.Equal(Docs + @"\video.mp4", item.OriginalPath);
        _h.AssertNoMutationOutside(@"C:\Users\mario");
    }

    [Fact]
    public void Nothing_moves_without_a_matching_confirmation()
    {
        _h.Fs.AddFile(Docs + @"\a.zip", 900);
        var plan = ItemActions.PlanQuarantine(_h.Policy, _h.Fs, Docs, [Docs + @"\a.zip"], _h.Time.Now);
        var other = ItemActions.PlanQuarantine(_h.Policy, _h.Fs, Docs, [Docs + @"\a.zip"], _h.Time.Now.AddSeconds(1));
        var report = _h.Executor.Execute(plan, _h.ConfirmAll(other), CancellationToken.None);
        Assert.False(report.Executed);
        Assert.True(_h.Fs.Exists(Docs + @"\a.zip"));
        Assert.Empty(_h.Fs.Mutations);
    }

    [Theory]
    [InlineData(@"C:\Users\mario\Documents\link.mp4", "reparse", ReasonCodes.ReparsePoint)]
    [InlineData(@"C:\Users\mario\Documents\hard.mp4", "hardlink", ReasonCodes.HardLink)]
    [InlineData(@"C:\Users\mario\Documents\cloud.mp4", "placeholder", ReasonCodes.CloudPlaceholder)]
    [InlineData(@"C:\Users\mario\Documents\gone.mp4", "missing", ReasonCodes.NotFound)]
    [InlineData(@"C:\Users\mario\Desktop\outside.mp4", "outside", ReasonCodes.OutsideAllowedScope)]
    [InlineData(@"C:\Windows\System32\kernel32.dll", "system", ReasonCodes.ProtectedLocation)]
    [InlineData(@"C:\Users\mario\Documents\..\..\luigi\x.mp4", "traversal", ReasonCodes.Traversal)]
    public void Unsafe_files_are_shown_blocked_with_the_reason_and_never_moved(string path, string kind, string reason)
    {
        switch (kind)
        {
            case "reparse": _h.Fs.AddFile(path, 10, reparse: true); break;
            case "hardlink": _h.Fs.AddFile(path, 10, links: 2); break;
            case "placeholder": _h.Fs.AddFile(path, 10, placeholder: true); break;
            case "outside": _h.Fs.AddDirectory(@"C:\Users\mario\Desktop"); _h.Fs.AddFile(path, 10); break;
        }

        var plan = ItemActions.PlanQuarantine(_h.Policy, _h.Fs, Docs, [path], _h.Time.Now);
        var a = Assert.Single(plan.Actions);
        Assert.Equal(RiskLevel.Blocked, a.Risk);
        Assert.Equal(reason, a.ReasonCode);
        var report = _h.Executor.Execute(plan, Confirmation.For(plan, plan.Actions.Select(x => x.Id), RiskLevel.Blocked, _h.Time.Now), CancellationToken.None);
        Assert.Empty(_h.Fs.Mutations);
        Assert.DoesNotContain(report.Outcomes, o => o.Status == ActionStatus.Succeeded);
    }

    [Fact]
    public void The_whole_drive_is_never_a_scope_each_file_s_own_folder_is_and_nothing_crashes()
    {
        var plan = ItemActions.PlanQuarantine(_h.Policy, _h.Fs, @"C:\", [Docs + @"\a", @"C:\loose.bin"], _h.Time.Now);
        Assert.DoesNotContain(plan.Scope.AllowedRoots, r => WindowsPath.IsDriveRoot(r));
        Assert.Contains(Docs, plan.Scope.AllowedRoots, StringComparer.OrdinalIgnoreCase);
        Assert.False(plan.Scope.ContainsStrictly(@"C:\loose.bin")); // a file directly on the drive root stays unreachable

        var none = OperationScope.ForTargets("items", @"D:\", [@"D:\x.bin"]);
        Assert.False(none.ContainsStrictly(@"D:\x.bin"));
        Assert.False(none.ContainsStrictly(@"D:\Musica\y.wav"));

        var caps = ItemActions.Capabilities(_h.Policy, _h.Fs, Docs + @"\a", @"C:\"); // the files page analysing C:\ (no throw)
        Assert.Equal(Docs + @"\a", caps.Path);

        var groups = new[] { (new VoltMachyne.Titan.Core.Duplicates.DuplicateGroup("h", 10, [new(@"D:\A\x.bin", 10, default, default), new(@"D:\B\x.bin", 10, default, default)], false), @"D:\A\x.bin") };
        var dup = VoltMachyne.Titan.Core.Duplicates.DuplicateFinder.CreatePlan(@"D:\", groups, _h.Time.Now);
        Assert.True(dup.Scope.ContainsStrictly(@"D:\B\x.bin"));
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("script.PS1")]
    [InlineData("doc.lnk")]
    [InlineData("macro.vbs")]
    [InlineData("disk.iso")]
    [InlineData("tool.pyw")]
    [InlineData("component.wsc")]
    [InlineData("addin.xll")]
    [InlineData("update.appinstaller")]
    [InlineData("noextension")]
    public void Programs_and_scripts_are_never_opened_but_can_be_shown_in_the_folder(string name)
    {
        _h.Fs.AddFile(Docs + @"\" + name, 10);
        var c = ItemActions.Capabilities(_h.Policy, _h.Fs, Docs + @"\" + name, Docs);
        Assert.False(c.CanOpen);
        Assert.Equal(ReasonCodes.RunnableFile, c.OpenReason);
        Assert.True(c.CanReveal);
    }

    [Fact]
    public void A_document_can_be_opened_and_once_excluded_cannot_be_quarantined()
    {
        _h.Fs.AddFile(Docs + @"\tesi.pdf", 10);
        var ex = new ExclusionService();
        var policy = new ProtectionPolicy(Testing.TestLocations.Default(), ex);
        var before = ItemActions.Capabilities(policy, _h.Fs, Docs + @"\tesi.pdf", Docs);
        Assert.True(before.CanOpen);
        Assert.True(before.CanQuarantine);
        Assert.True(before.CanExclude);

        ex.Add(ExclusionRule.PathRule(Docs + @"\tesi.pdf")!);
        var after = ItemActions.Capabilities(policy, _h.Fs, Docs + @"\tesi.pdf", Docs);
        Assert.False(after.CanQuarantine);
        Assert.Equal(ReasonCodes.UserExcluded, after.QuarantineReason);
        Assert.False(after.CanExclude);
    }

    [Fact]
    public void Duplicated_paths_in_a_multi_selection_become_one_action()
    {
        _h.Fs.AddFile(Docs + @"\a.zip", 10);
        var plan = ItemActions.PlanQuarantine(_h.Policy, _h.Fs, Docs, [Docs + @"\a.zip", Docs.ToUpperInvariant() + @"\A.ZIP"], _h.Time.Now);
        Assert.Single(plan.Actions);
    }
}
