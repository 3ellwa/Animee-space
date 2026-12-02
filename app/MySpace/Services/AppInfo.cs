using System.Reflection;

namespace MySpace.Services;

public static class AppInfo
{
    public const string Name = "my space";

    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";
}
