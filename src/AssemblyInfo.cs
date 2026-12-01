using System.Reflection;

[assembly: AssemblyTitle("ScreenStats")]
[assembly: AssemblyProduct("ScreenStats")]
[assembly: AssemblyDescription("A Windows overlay for screen FPS, hardware readings, and the clock.")]
[assembly: AssemblyVersion(BuildVersion.Number + ".0")]
[assembly: AssemblyFileVersion(BuildVersion.Number + ".0")]
[assembly: AssemblyInformationalVersion(BuildVersion.Number)]

internal static class BuildVersion
{
    public const string Number = "0.1.0";
}
