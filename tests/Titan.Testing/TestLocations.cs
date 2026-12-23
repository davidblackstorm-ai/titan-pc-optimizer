using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Testing;

public static class TestLocations
{
    public static KnownLocations Default(string user = "mario") => new()
    {
        WindowsDirectory = @"C:\Windows",
        UsersRoot = @"C:\Users",
        CurrentUserProfile = $@"C:\Users\{user}",
        LocalAppData = $@"C:\Users\{user}\AppData\Local",
        RoamingAppData = $@"C:\Users\{user}\AppData\Roaming",
        UserTemp = $@"C:\Users\{user}\AppData\Local\Temp",
        AppDataRoot = $@"C:\Users\{user}\AppData\Local\VoltMachyne\TitanEdition",
        ProgramFiles = [@"C:\Program Files", @"C:\Program Files (x86)"],
        ProgramData = @"C:\ProgramData",
        AppInstallDirectory = $@"C:\Users\{user}\AppData\Local\Programs\PC Optimizer Pro Titan",
        CloudFolders = [$@"C:\Users\{user}\OneDrive", $@"C:\Users\{user}\Dropbox"],
        BrowserProfileFolders = [$@"C:\Users\{user}\AppData\Local\Google\Chrome\User Data", $@"C:\Users\{user}\AppData\Roaming\Mozilla\Firefox"],
        StudioFolders = [@"C:\Program Files\Common Files\VST3", $@"C:\Users\{user}\Documents\Ableton"],
    };
}

public sealed class FakeTime : TimeProvider
{
    public FakeTime(DateTimeOffset now) => Now = now;

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;
}
