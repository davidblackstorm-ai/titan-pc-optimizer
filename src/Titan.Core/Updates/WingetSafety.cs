namespace VoltMachyne.Titan.Core.Updates;

/// <summary>
/// Packages whose update can change how a music PC sounds or works mid-project: DAWs, audio interface software and drivers,
/// room correction (IK Multimedia ARC, SoundID). They are «escluso» by default: listed, never offered as one click, and
/// refused while a DAW is running. Matched on the WinGet id (vendor prefix) or on words in the name.
/// </summary>
public static class WingetSafety
{
    private static readonly string[] IdPrefixes =
    [
        "Ableton.", "ImageLine.", "Image-Line.", "Cockos.", "Steinberg.", "PreSonus.", "Bitwig.", "Avid.", "Apple.Logic", "Reason",
        "IKMultimedia.", "IK.Multimedia", "Sonarworks.", "Focusrite.", "UniversalAudio.", "RME.", "Native-Instruments.Kontrol", "Realtek.",
        "Behringer.", "Audient.", "MOTU.", "SteinbergMediaTechnologies.", "Cakewalk.", "Magix.", "Acon", "AsioForAll", "ASIO4ALL",
    ];

    private static readonly string[] NameWords =
    [
        "Ableton", "FL Studio", "REAPER", "Cubase", "Nuendo", "Studio One", "Bitwig", "Pro Tools", "Cakewalk", "ARC System", "ARC 4",
        "IK Multimedia", "SoundID", "Focusrite", "Universal Audio", "UAD", "RME", "TotalMix", "ASIO", "Audio Driver", "Realtek Audio",
    ];

    public static bool IsAudioCritical(WingetPackage p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return IdPrefixes.Any(x => p.Id.StartsWith(x, StringComparison.OrdinalIgnoreCase))
            || NameWords.Any(w => ContainsWord(p.Name, w));
    }

    /// <summary>
    /// Installed programs that other programs or the audio chain depend on: removing one can break the DAW, the interface, ARC
    /// or many apps at once (Visual C++ and .NET runtimes, DirectX, WebView2). The uninstall asks twice, with the reason.
    /// </summary>
    public static bool IsProtectedProgram(string name, string? publisher)
    {
        ArgumentNullException.ThrowIfNull(name);
        return NameWords.Any(w => ContainsWord(name, w))
            || RuntimeWords.Any(w => ContainsWord(name, w))
            || (publisher is not null && AudioPublishers.Any(w => ContainsWord(publisher, w)));
    }

    private static readonly string[] RuntimeWords =
    [
        "Microsoft Visual C++", "Visual C++ Redistributable", "Microsoft .NET", ".NET Runtime", ".NET Desktop Runtime", "Windows Desktop Runtime",
        "ASP.NET Core", "DirectX", "WebView2", "Microsoft Edge WebView2", "Windows App Runtime", "VC_redist",
    ];

    private static readonly string[] AudioPublishers =
    [
        "IK Multimedia", "Ableton", "Image-Line", "Cockos", "Steinberg", "PreSonus", "Bitwig", "Avid", "Focusrite", "Universal Audio", "RME",
        "Sonarworks", "Realtek", "Native Instruments", "MOTU", "Audient", "Behringer",
    ];

    public static bool ContainsWord(string text, string word)
    {
        var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        while (i >= 0)
        {
            var before = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
            var end = i + word.Length;
            var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (before && after)
            {
                return true;
            }

            i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
