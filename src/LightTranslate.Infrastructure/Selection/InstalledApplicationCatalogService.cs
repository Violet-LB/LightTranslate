using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LightTranslate.Core.Selection;
using Microsoft.Win32;

namespace LightTranslate.Infrastructure.Selection;

public sealed record InstalledApplicationInfo(
    string DisplayName,
    string ProcessName,
    string? ExecutablePath)
{
    public string DisplayText =>
        $"{DisplayName}  ·  {ProcessName}.exe";

    public override string ToString() => DisplayText;
}

public sealed class InstalledApplicationCatalogService
{
    private const int MaximumApplicationCount = 500;

    private static readonly HashSet<string> UnsupportedExecutables =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "chrome_proxy",
            "dllhost",
            "explorer",
            "msiexec",
            "rundll32"
        };

    public IReadOnlyList<InstalledApplicationInfo> Discover()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var applications =
            new Dictionary<string, RankedApplication>(
                StringComparer.OrdinalIgnoreCase);
        AddStartMenuApplications(applications);
        AddAppPathApplications(applications);
        AddUninstallApplications(applications);

        return applications.Values
            .Select(entry => entry.Application)
            .OrderBy(
                application => application.DisplayName,
                StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(
                application => application.ProcessName,
                StringComparer.OrdinalIgnoreCase)
            .Take(MaximumApplicationCount)
            .ToArray();
    }

    internal static InstalledApplicationInfo? TryCreateApplication(
        string? displayName,
        string? executableSource)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return null;
        }

        var executablePath =
            TryExtractExecutablePath(executableSource);
        var processName =
            SelectionAppPolicy.NormalizeProcessName(executablePath);
        if (!IsApplicationExecutable(processName))
        {
            return null;
        }

        return new InstalledApplicationInfo(
            displayName.Trim(),
            processName,
            executablePath);
    }

    internal static string? TryExtractExecutablePath(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        var value = Environment
            .ExpandEnvironmentVariables(source.Trim());
        if (value.StartsWith('"'))
        {
            var closingQuote = value.IndexOf('"', 1);
            if (closingQuote > 1)
            {
                value = value[1..closingQuote];
            }
        }
        else
        {
            var extensionIndex = value.IndexOf(
                ".exe",
                StringComparison.OrdinalIgnoreCase);
            if (extensionIndex >= 0)
            {
                value = value[..(extensionIndex + 4)];
            }
        }

        value = value.Trim().Trim('"');
        return value.EndsWith(
                ".exe",
                StringComparison.OrdinalIgnoreCase)
            ? value
            : null;
    }

    internal static string? TryExtractProcessStartExecutable(
        string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) ||
            !arguments.Contains(
                "--processStart",
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var match = Regex.Match(
            arguments,
            """
            --processStart(?:AndWait)?\s+(?:"(?<quoted>[^"]+\.exe)"|(?<plain>[^\s"]+\.exe))
            """,
            RegexOptions.IgnoreCase |
            RegexOptions.CultureInvariant |
            RegexOptions.IgnorePatternWhitespace);
        if (!match.Success)
        {
            return null;
        }

        var value = match.Groups["quoted"].Success
            ? match.Groups["quoted"].Value
            : match.Groups["plain"].Value;
        return TryExtractExecutablePath(value);
    }

    private static bool IsApplicationExecutable(string processName)
    {
        if (processName.Length == 0 ||
            UnsupportedExecutables.Contains(processName))
        {
            return false;
        }

        return !processName.StartsWith(
                   "unins",
                   StringComparison.OrdinalIgnoreCase) &&
               !processName.Contains(
                   "uninstall",
                   StringComparison.OrdinalIgnoreCase) &&
               !processName.Equals(
                   "setup",
                   StringComparison.OrdinalIgnoreCase) &&
               !processName.Equals(
                   "update",
                   StringComparison.OrdinalIgnoreCase) &&
               !processName.Equals(
                   "updater",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static void AddStartMenuApplications(
        IDictionary<string, RankedApplication> applications)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(
                Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(
                Environment.SpecialFolder.CommonPrograms)
        };

        foreach (var root in roots
                     .Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var shortcutPath in
                     EnumerateShortcutPaths(root))
            {
                var shortcut = TryReadShortcut(shortcutPath);
                if (shortcut is null)
                {
                    continue;
                }

                var executableSource =
                    TryExtractProcessStartExecutable(
                        shortcut.Arguments) ??
                    shortcut.TargetPath;
                AddCandidate(
                    applications,
                    Path.GetFileNameWithoutExtension(shortcutPath),
                    executableSource,
                    priority: 3);
            }
        }
    }

    private static IEnumerable<string> EnumerateShortcutPaths(
        string root)
    {
        var directories = new Stack<string>();
        directories.Push(root);
        var yielded = 0;

        while (directories.Count > 0 && yielded < 2_000)
        {
            var directory = directories.Pop();
            string[] shortcuts;
            string[] children;
            try
            {
                shortcuts = Directory.GetFiles(
                    directory,
                    "*.lnk",
                    SearchOption.TopDirectoryOnly);
                children = Directory.GetDirectories(
                    directory,
                    "*",
                    SearchOption.TopDirectoryOnly);
            }
            catch (Exception exception) when (
                exception is IOException or
                UnauthorizedAccessException)
            {
                // A single inaccessible Start Menu folder must not
                // prevent the rest of the catalog from loading.
                continue;
            }

            foreach (var shortcutPath in shortcuts)
            {
                yield return shortcutPath;
                yielded++;
                if (yielded == 2_000)
                {
                    yield break;
                }
            }

            foreach (var child in children)
            {
                directories.Push(child);
            }
        }
    }

    private static ShortcutInfo? TryReadShortcut(string shortcutPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            shell = Activator.CreateInstance(shellType);
            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                binder: null,
                shell,
                [shortcutPath]);
            if (shortcut is null)
            {
                return null;
            }

            var shortcutType = shortcut.GetType();
            var targetPath = shortcutType.InvokeMember(
                "TargetPath",
                BindingFlags.GetProperty,
                binder: null,
                shortcut,
                null) as string;
            var arguments = shortcutType.InvokeMember(
                "Arguments",
                BindingFlags.GetProperty,
                binder: null,
                shortcut,
                null) as string;
            return new ShortcutInfo(
                targetPath ?? string.Empty,
                arguments ?? string.Empty);
        }
        catch (Exception exception) when (
            exception is COMException or
            TargetInvocationException)
        {
            return null;
        }
        finally
        {
            ReleaseComObject(shortcut);
            ReleaseComObject(shell);
        }
    }

    private static void AddAppPathApplications(
        IDictionary<string, RankedApplication> applications)
    {
        const string appPaths =
            @"Software\Microsoft\Windows\CurrentVersion\App Paths";
        foreach (var hive in new[]
                 {
                     RegistryHive.CurrentUser,
                     RegistryHive.LocalMachine
                 })
        {
            foreach (var view in new[]
                     {
                         RegistryView.Registry64,
                         RegistryView.Registry32
                     })
            {
                try
                {
                    using var baseKey =
                        RegistryKey.OpenBaseKey(hive, view);
                    using var root = baseKey.OpenSubKey(appPaths);
                    if (root is null)
                    {
                        continue;
                    }

                    foreach (var subKeyName in root.GetSubKeyNames())
                    {
                        using var subKey =
                            root.OpenSubKey(subKeyName);
                        var executablePath =
                            subKey?.GetValue(null) as string;
                        var fallbackName =
                            Path.GetFileNameWithoutExtension(
                                subKeyName);
                        AddCandidate(
                            applications,
                            ReadFriendlyName(
                                executablePath,
                                fallbackName),
                            executablePath ?? subKeyName,
                            priority: 2);
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or
                    UnauthorizedAccessException or
                    System.Security.SecurityException)
                {
                    // Other registry sources may still provide entries.
                }
            }
        }
    }

    private static void AddUninstallApplications(
        IDictionary<string, RankedApplication> applications)
    {
        const string uninstall =
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var hive in new[]
                 {
                     RegistryHive.CurrentUser,
                     RegistryHive.LocalMachine
                 })
        {
            foreach (var view in new[]
                     {
                         RegistryView.Registry64,
                         RegistryView.Registry32
                     })
            {
                try
                {
                    using var baseKey =
                        RegistryKey.OpenBaseKey(hive, view);
                    using var root = baseKey.OpenSubKey(uninstall);
                    if (root is null)
                    {
                        continue;
                    }

                    foreach (var subKeyName in root.GetSubKeyNames())
                    {
                        using var subKey =
                            root.OpenSubKey(subKeyName);
                        if (subKey is null ||
                            IsHiddenUninstallEntry(subKey))
                        {
                            continue;
                        }

                        AddCandidate(
                            applications,
                            subKey.GetValue("DisplayName") as string,
                            subKey.GetValue("DisplayIcon") as string,
                            priority: 1);
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or
                    UnauthorizedAccessException or
                    System.Security.SecurityException)
                {
                    // A partial catalog is preferable to a failed page.
                }
            }
        }
    }

    private static bool IsHiddenUninstallEntry(RegistryKey key)
    {
        if (key.GetValue("SystemComponent") is int systemComponent &&
            systemComponent == 1)
        {
            return true;
        }

        return key.GetValue("ParentKeyName") is string ||
               key.GetValue("ReleaseType") is string releaseType &&
               (releaseType.Contains(
                    "Update",
                    StringComparison.OrdinalIgnoreCase) ||
                releaseType.Contains(
                    "Hotfix",
                    StringComparison.OrdinalIgnoreCase));
    }

    private static string ReadFriendlyName(
        string? executableSource,
        string fallback)
    {
        var executablePath =
            TryExtractExecutablePath(executableSource);
        if (executablePath is null || !File.Exists(executablePath))
        {
            return fallback;
        }

        try
        {
            var version =
                FileVersionInfo.GetVersionInfo(executablePath);
            return FirstNonEmpty(
                version.ProductName,
                version.FileDescription,
                fallback);
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException)
        {
            return fallback;
        }
    }

    private static string FirstNonEmpty(
        string? first,
        string? second,
        string fallback) =>
        !string.IsNullOrWhiteSpace(first)
            ? first.Trim()
            : !string.IsNullOrWhiteSpace(second)
                ? second.Trim()
                : fallback;

    private static void AddCandidate(
        IDictionary<string, RankedApplication> applications,
        string? displayName,
        string? executableSource,
        int priority)
    {
        var application = TryCreateApplication(
            displayName,
            executableSource);
        if (application is null)
        {
            return;
        }

        if (!applications.TryGetValue(
                application.ProcessName,
                out var existing) ||
            priority > existing.Priority)
        {
            applications[application.ProcessName] =
                new RankedApplication(application, priority);
        }
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.FinalReleaseComObject(value);
        }
    }

    private sealed record ShortcutInfo(
        string TargetPath,
        string Arguments);

    private sealed record RankedApplication(
        InstalledApplicationInfo Application,
        int Priority);
}
