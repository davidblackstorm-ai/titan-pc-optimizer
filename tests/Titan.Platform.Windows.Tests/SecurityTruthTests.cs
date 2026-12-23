using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Platform.Windows.Providers;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

public sealed class SecurityTruthTests
{
    [Theory]
    [InlineData(0, false, SignatureStatus.Valid)]
    [InlineData(unchecked((int)0x800B0100), false, SignatureStatus.NotSigned)]   // TRUST_E_NOSIGNATURE
    [InlineData(unchecked((int)0x800B0003), false, SignatureStatus.NotSigned)]   // TRUST_E_SUBJECT_FORM_UNKNOWN
    [InlineData(unchecked((int)0x80070005), false, SignatureStatus.Error)]       // access denied: nothing measured
    [InlineData(unchecked((int)0x80092003), false, SignatureStatus.Error)]       // CRYPT_E_FILE_ERROR
    [InlineData(unchecked((int)0x80070005), true, SignatureStatus.Invalid)]
    [InlineData(unchecked((int)0x800B010A), true, SignatureStatus.Untrusted)]
    public void A_check_that_could_not_be_done_is_never_called_not_signed(int rc, bool hasSigner, SignatureStatus expected) =>
        Assert.Equal(expected, WindowsAuthenticodeVerifier.Classify(rc, hasSigner));

    [Theory]
    [InlineData("Deny", "Allow", false)] // the device switch is off: off, whatever the user value
    [InlineData("Allow", "Deny", false)]
    [InlineData("Allow", "Allow", true)]
    [InlineData(null, "Allow", true)]
    [InlineData("Allow", null, true)]
    [InlineData(null, null, null)]
    public void The_device_wide_privacy_switch_wins(string? device, string? user, bool? expected) =>
        Assert.Equal(expected, WindowsPrivacyInspector.CombineConsent(device, user));
}
