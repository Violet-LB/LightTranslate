using LightTranslate.Infrastructure.Settings;

namespace LightTranslate.Infrastructure.Tests.Settings;

public sealed class StartupRegistrationServiceTests
{
    [Fact]
    public void BuildCommand_UsesApplicationExecutable()
    {
        var command = StartupRegistrationService.BuildCommand(
            @"C:\Apps\LightTranslate\LightTranslate.exe",
            @"C:\Apps\LightTranslate\LightTranslate.dll");

        Assert.Equal(
            "\"C:\\Apps\\LightTranslate\\LightTranslate.exe\" --background",
            command);
    }

    [Fact]
    public void BuildCommand_IncludesEntryAssemblyForDotnetHost()
    {
        var command = StartupRegistrationService.BuildCommand(
            @"C:\Apps\LightTranslate\.dotnet\dotnet.exe",
            @"C:\Apps\LightTranslate\LightTranslate.dll");

        Assert.Equal(
            "\"C:\\Apps\\LightTranslate\\.dotnet\\dotnet.exe\" " +
            "\"C:\\Apps\\LightTranslate\\LightTranslate.dll\" --background",
            command);
    }
}
