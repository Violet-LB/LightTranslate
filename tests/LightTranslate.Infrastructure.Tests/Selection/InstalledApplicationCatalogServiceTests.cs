using LightTranslate.Infrastructure.Selection;

namespace LightTranslate.Infrastructure.Tests.Selection;

public sealed class InstalledApplicationCatalogServiceTests
{
    [Theory]
    [InlineData(
        "\"C:\\Program Files\\Zotero\\zotero.exe\",0",
        @"C:\Program Files\Zotero\zotero.exe")]
    [InlineData(
        @"C:\Apps\Example\Example.exe --background",
        @"C:\Apps\Example\Example.exe")]
    [InlineData(
        @"C:\Apps\Example\Example.dll,0",
        null)]
    public void TryExtractExecutablePath_HandlesRegistryFormats(
        string source,
        string? expected)
    {
        var result =
            InstalledApplicationCatalogService
                .TryExtractExecutablePath(source);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(
        "--processStart Discord.exe",
        "Discord.exe")]
    [InlineData(
        "--processStartAndWait \"My App.exe\"",
        "My App.exe")]
    [InlineData("--silent", null)]
    public void TryExtractProcessStartExecutable_HandlesSquirrelApps(
        string arguments,
        string? expected)
    {
        var result =
            InstalledApplicationCatalogService
                .TryExtractProcessStartExecutable(arguments);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("Google Chrome", @"C:\Apps\chrome.exe", "chrome")]
    [InlineData("Zotero", "\"C:\\Apps\\zotero.exe\",0", "zotero")]
    public void TryCreateApplication_MapsExecutableToProcessName(
        string displayName,
        string executableSource,
        string expectedProcessName)
    {
        var application =
            InstalledApplicationCatalogService.TryCreateApplication(
                displayName,
                executableSource);

        Assert.NotNull(application);
        Assert.Equal(displayName, application.DisplayName);
        Assert.Equal(
            expectedProcessName,
            application.ProcessName);
    }

    [Theory]
    [InlineData("Updater", @"C:\Apps\Update.exe")]
    [InlineData("Uninstaller", @"C:\Apps\unins000.exe")]
    [InlineData("Packaged app", @"C:\Windows\explorer.exe")]
    public void TryCreateApplication_RejectsLauncherAndMaintenanceHosts(
        string displayName,
        string executableSource)
    {
        var application =
            InstalledApplicationCatalogService.TryCreateApplication(
                displayName,
                executableSource);

        Assert.Null(application);
    }
}
