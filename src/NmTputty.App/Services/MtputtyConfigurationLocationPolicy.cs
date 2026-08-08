using System.IO;

namespace NmTputty.App.Services;

public sealed record MtputtyConfigurationDialogDefaults(
    string InitialDirectory,
    string FileName);

public static class MtputtyConfigurationLocationPolicy
{
    public const string VendorDirectoryName = "TTYPlus";
    public const string ConfigurationFileName = "mtputty.xml";

    public static string ResolveDefaultFilePath(
        string roamingApplicationDataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            roamingApplicationDataDirectory);
        return Path.Combine(
            Path.GetFullPath(roamingApplicationDataDirectory),
            VendorDirectoryName,
            ConfigurationFileName);
    }

    public static MtputtyConfigurationDialogDefaults ResolveDialogDefaults(
        string roamingApplicationDataDirectory)
    {
        var defaultPath = ResolveDefaultFilePath(
            roamingApplicationDataDirectory);
        var ttyPlusDirectory = Path.GetDirectoryName(defaultPath)!;
        return new MtputtyConfigurationDialogDefaults(
            Directory.Exists(ttyPlusDirectory)
                ? ttyPlusDirectory
                : Path.GetFullPath(roamingApplicationDataDirectory),
            File.Exists(defaultPath)
                ? defaultPath
                : ConfigurationFileName);
    }
}
