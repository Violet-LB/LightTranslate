using Microsoft.Win32;

namespace LightTranslate.Infrastructure.Settings;

public sealed class StartupRegistrationService
{
    private const string RunKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LightTranslate";

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(ValueName) is string value &&
               !string.IsNullOrWhiteSpace(value);
    }

    public void SetEnabled(
        bool enabled,
        string executablePath,
        string? entryAssemblyPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enabled)
        {
            key.SetValue(
                ValueName,
                BuildCommand(
                    executablePath,
                    entryAssemblyPath));
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    internal static string BuildCommand(
        string executablePath,
        string? entryAssemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var executable = executablePath.Trim();
        var isDotnetHost = string.Equals(
            Path.GetFileNameWithoutExtension(executable),
            "dotnet",
            StringComparison.OrdinalIgnoreCase);
        if (isDotnetHost &&
            !string.IsNullOrWhiteSpace(entryAssemblyPath) &&
            string.Equals(
                Path.GetExtension(entryAssemblyPath),
                ".dll",
                StringComparison.OrdinalIgnoreCase))
        {
            return $"\"{executable}\" \"{entryAssemblyPath.Trim()}\" --background";
        }

        return $"\"{executable}\" --background";
    }
}
