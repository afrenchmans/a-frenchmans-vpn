namespace VpnClient.Core.SingBox;

public static class SingBoxRelease
{
    public const string Version = "1.14.9";

    public const string RepositoryUrl = "https://github.com/SagerNet/sing-box";

    public const string OfficialReleaseUrl = "https://github.com/SagerNet/sing-box/releases/download/v" + Version;

    // Runtime checks verify extracted sing-box.exe; packaging separately verifies official release archives.
    public const string WindowsX64Sha256 = "3b05bed4dcbfcaf2cea3de786486d8bcc0354582b104a31db67c3a7c27ff9b2c";

    public const string WindowsX64ArchiveSha256 = "51fe912f6b357aca1863a747e9e521603c922fdc1557eecbef5f1271186c76f1";

    public const string WindowsArm64Sha256 = "5aa049e418fe6b0230a228cd656fba79fc47437746984aff86ef59c5633765fa";

    public const string WindowsArm64ArchiveSha256 = "6b7e7f617d02b80d62ea6c8feac940cfa476fd6c3006d75365caa38014a07d2d";

    public const string WintunVersion = "0.14.1";

    public const string WintunOfficialUrl = "https://www.wintun.net/builds/wintun-0.14.1.zip";

    public const string WintunSha256 = "07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51";

    public const string LicenseReviewRequired = "Review sing-box and Wintun redistribution licenses before shipping.";
}
