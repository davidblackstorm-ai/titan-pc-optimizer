using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VoltMachyne.Titan.Core.Resources;

namespace VoltMachyne.Titan.App.Infrastructure;

public enum MotionLevel
{
    /// <summary>Content simply appears.</summary>
    Off,

    /// <summary>Opacity only, 120 ms.</summary>
    Reduced,

    /// <summary>Opacity + 12 px slide, 200 ms, decelerating.</summary>
    Full,
}

/// <summary>
/// The only place that starts an animation. Only opacity and transforms are animated (no layout), at most 30 frames per
/// second. Automatic level: Full on Balanced/Performance, Reduced on Low power, Off on Very low. Always Off when Windows
/// animations are off («Effetti animazione»), with high contrast, or while Titan is paused (fullscreen, DAW, battery):
/// the user's choice in Settings can lower the level, never raise it past those rules.
/// </summary>
public static class MotionManager
{
    public const int MaxFramesPerSecond = 30;

    public static readonly Duration FullDuration = new(TimeSpan.FromMilliseconds(200));
    public static readonly Duration ReducedDuration = new(TimeSpan.FromMilliseconds(120));

    /// <summary>
    /// Set by the UI test host to false, so screenshots and contrast checks always see the final frame; null follows Windows.
    /// </summary>
    internal static bool? WindowsAnimationsOverride { get; set; }

    /// <param name="setting">«auto», «full», «reduced» or «off» (Settings › Animazioni).</param>
    public static MotionLevel Level(ResourceGovernor? governor, string? setting = "auto", bool? windowsAnimations = null)
    {
        var windows = windowsAnimations ?? WindowsAnimationsOverride ?? (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast);
        if (!windows || governor is null || governor.LastPauseReason != PauseReason.None || setting == "off")
        {
            return MotionLevel.Off;
        }

        var auto = governor.Profile switch
        {
            ResourceProfile.VeryLow => MotionLevel.Off,
            ResourceProfile.LowPower => MotionLevel.Reduced,
            _ => MotionLevel.Full,
        };
        return setting == "reduced" && auto == MotionLevel.Full ? MotionLevel.Reduced : auto;
    }

    public static bool Allowed(ResourceGovernor? governor, bool? windowsAnimations = null) => Level(governor, "auto", windowsAnimations) != MotionLevel.Off;

    /// <summary>Page change. Always ends at full opacity and no offset, also when motion is off or the animation is cut.</summary>
    public static void PageIn(FrameworkElement host, ResourceGovernor? governor, string? setting = "auto")
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.RenderTransform is not TranslateTransform shift || shift.IsFrozen)
        {
            shift = new TranslateTransform();
            host.RenderTransform = shift;
        }

        host.BeginAnimation(UIElement.OpacityProperty, null);
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        host.Opacity = 1;
        shift.Y = 0;
        var level = Level(governor, setting);
        if (level == MotionLevel.Off)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = level == MotionLevel.Full ? FullDuration : ReducedDuration;
        host.BeginAnimation(UIElement.OpacityProperty, Capped(new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }));
        if (level == MotionLevel.Full)
        {
            shift.BeginAnimation(TranslateTransform.YProperty, Capped(new DoubleAnimation(12, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }));
        }
    }

    /// <summary>The window's resource governor and animation setting: read by controls that animate on their own (busy ring).</summary>
    public static ResourceGovernor? Governor { get; set; }

    public static string? Setting { get; set; } = "auto";

    /// <summary>
    /// Light effects (card glow) only where motion is allowed: on a weak PC, with Windows animations off, high contrast or a
    /// pause there is no glow at all.
    /// </summary>
    public static void ApplyEffects(ResourceDictionary appResources)
    {
        ArgumentNullException.ThrowIfNull(appResources);
        // The themes only offer their glow (Effect.CardGlow.Theme); the key the styles use, Effect.CardGlow, exists only here and
        // only while motion is allowed. Absent, it resolves to no effect in every window, the tray flyout included. (A null value
        // would not hide anything: a dictionary lookup that finds null goes on into the merged theme dictionaries.)
        var wanted = Level(Governor, Setting) == MotionLevel.Off ? null : appResources["Effect.CardGlow.Theme"];
        var own = appResources.Keys.Cast<object>().Any(k => Equals(k, "Effect.CardGlow"));
        if (wanted is null)
        {
            if (own)
            {
                appResources.Remove("Effect.CardGlow");
            }

            return;
        }

        if (!own || !ReferenceEquals(appResources["Effect.CardGlow"], wanted))
        {
            appResources["Effect.CardGlow"] = wanted; // changed only when needed (each change makes WPF walk every window)
        }
    }

    private static readonly List<WeakReference<Controls.ProgressRing>> Rings = [];

    internal static void Track(Controls.ProgressRing ring)
    {
        Rings.RemoveAll(w => !w.TryGetTarget(out var r) || ReferenceEquals(r, ring));
        Rings.Add(new WeakReference<Controls.ProgressRing>(ring));
    }

    internal static void Untrack(Controls.ProgressRing ring) => Rings.RemoveAll(w => !w.TryGetTarget(out var r) || ReferenceEquals(r, ring));

    /// <summary>
    /// Re-applies the motion rules to what is on screen now: busy rings stop the moment a pause starts (music program,
    /// fullscreen, battery), Windows animations or high contrast are switched off, or the PC tier drops; the card glow goes
    /// too. Called by the window on those events and every few seconds (UI thread only).
    /// </summary>
    public static void Refresh(ResourceDictionary? appResources)
    {
        foreach (var w in Rings.ToList())
        {
            if (w.TryGetTarget(out var ring))
            {
                ring.Update();
            }
        }

        Rings.RemoveAll(w => !w.TryGetTarget(out _));
        if (appResources is not null)
        {
            ApplyEffects(appResources);
        }
    }

    /// <summary>Endless rotation of a busy ring (transform only, 30 fps cap). Nothing moves when motion is off.</summary>
    public static void Spin(RotateTransform spin)
    {
        ArgumentNullException.ThrowIfNull(spin);
        if (Level(Governor, Setting) == MotionLevel.Off)
        {
            StopSpin(spin);
            return;
        }

        if (spin.HasAnimatedProperties)
        {
            return; // already turning: a refresh never restarts it (no jump back to 0°)
        }

        var a = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(1.1))) { RepeatBehavior = RepeatBehavior.Forever };
        spin.BeginAnimation(RotateTransform.AngleProperty, Capped(a));
    }

    public static void StopSpin(RotateTransform spin)
    {
        ArgumentNullException.ThrowIfNull(spin);
        spin.BeginAnimation(RotateTransform.AngleProperty, null);
        spin.Angle = 0;
    }

    private static DoubleAnimation Capped(DoubleAnimation a)
    {
        Timeline.SetDesiredFrameRate(a, MaxFramesPerSecond);
        return a;
    }
}
