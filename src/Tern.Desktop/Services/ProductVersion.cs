using System.Reflection;

namespace Tern.Desktop.Services;

internal static class ProductVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var information = typeof(ProductVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(information))
            throw new InvalidOperationException("The application version metadata is missing.");
        return information.Split('+', 2)[0];
    }
}
