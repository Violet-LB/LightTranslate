using LightTranslate.Core.Selection;

namespace LightTranslate.Core.Tests.Selection;

public sealed class SelectionAppPolicyTests
{
    [Theory]
    [InlineData("chrome")]
    [InlineData("msedge.exe")]
    [InlineData("firefox")]
    [InlineData("notepad.exe")]
    [InlineData("WINWORD")]
    public void IsAllowed_AcceptsApplicationsOutsideDisabledList(
        string processName)
    {
        var policy = new SelectionAppPolicy(["Zotero"]);

        Assert.True(policy.IsAllowed(processName));
    }

    [Theory]
    [InlineData("zotero")]
    [InlineData("ZOTERO.EXE")]
    [InlineData(@"C:\Program Files\Zotero\zotero.exe")]
    public void IsAllowed_RejectsNormalizedDisabledApplications(
        string processName)
    {
        var policy = new SelectionAppPolicy(["zotero.exe"]);

        Assert.False(policy.IsAllowed(processName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsAllowed_RejectsUnknownProcess(string? processName)
    {
        var policy = new SelectionAppPolicy([]);

        Assert.False(policy.IsAllowed(processName));
    }

    [Fact]
    public void ParseEntries_NormalizesSeparatorsAndDuplicates()
    {
        var entries = SelectionAppPolicy.ParseEntries(
            " Zotero.exe\r\nnotepad; ZOTERO, \"C:\\Apps\\WINWORD.exe\" ");

        Assert.Equal(
            ["Zotero", "notepad", "WINWORD"],
            entries);
    }

    [Theory]
    [InlineData("WindowsTerminal")]
    [InlineData("cmd.exe")]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public void CanUseClipboardFallback_BlocksTerminalProcesses(
        string processName)
    {
        var policy = new SelectionAppPolicy([]);

        Assert.True(policy.IsAllowed(processName));
        Assert.False(policy.CanUseClipboardFallback(processName));
    }

    [Fact]
    public void CanUseClipboardFallback_AllowsOrdinaryApplications()
    {
        var policy = new SelectionAppPolicy([]);

        Assert.True(policy.CanUseClipboardFallback("notepad.exe"));
    }

    [Theory]
    [InlineData("chrome")]
    [InlineData("msedge.exe")]
    public void CanUseUiAutomation_AllowsValidatedBrowsers(
        string processName)
    {
        var policy = new SelectionAppPolicy([]);

        Assert.True(policy.CanUseUiAutomation(processName));
    }

    [Theory]
    [InlineData("FoxitPDFEditor")]
    [InlineData("Obsidian.exe")]
    [InlineData("WINWORD")]
    [InlineData("notepad")]
    public void CanUseUiAutomation_SkipsOtherApplications(
        string processName)
    {
        var policy = new SelectionAppPolicy([]);

        Assert.False(policy.CanUseUiAutomation(processName));
        Assert.True(policy.CanUseClipboardFallback(processName));
    }

    [Fact]
    public void CanUseOcrFallback_AllowsFoxitWithoutUiAutomation()
    {
        var policy = new SelectionAppPolicy([]);

        Assert.False(policy.CanUseUiAutomation("FoxitPDFEditor"));
        Assert.True(policy.CanUseClipboardFallback("FoxitPDFEditor"));
        Assert.True(policy.CanUseOcrFallback("FoxitPDFEditor"));
    }

    [Fact]
    public void CanUseOcrFallback_RespectsDisabledList()
    {
        var policy = new SelectionAppPolicy(["FoxitPDFEditor"]);

        Assert.False(policy.CanUseOcrFallback("FoxitPDFEditor"));
    }

    [Fact]
    public void RequiresClipboardStabilization_OnlyForAllowedFoxit()
    {
        var policy = new SelectionAppPolicy([]);
        var disabledPolicy = new SelectionAppPolicy(
            ["FoxitPDFEditor"]);

        Assert.True(
            policy.RequiresClipboardStabilization(
                "FoxitPDFEditor.exe"));
        Assert.False(
            policy.RequiresClipboardStabilization("notepad"));
        Assert.False(
            disabledPolicy.RequiresClipboardStabilization(
                "FoxitPDFEditor"));
    }
}
