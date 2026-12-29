using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using LightTranslate.Infrastructure.Documents;
using Xunit;

namespace LightTranslate.Infrastructure.Tests.Documents;

public sealed class BabelDocSetupTests : IDisposable
{
    private readonly string _root=Path.Combine(Path.GetTempPath(),"babeldoc-test-"+Guid.NewGuid().ToString("N"),"用户 12","tools");
    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root,name)).FullName;
    private void MockPython(string name) => File.WriteAllText(Path.Combine(Folder("python/"+name),"python.exe"),"fixture");

    [Fact]
    public void OnlyExplicitCanonicalPatchDirectoriesAreCandidates()
    {
        MockPython("cpython-3.12-windows-x86_64-none");
        MockPython("cpython-3.12.9-windows-x86_64-none");
        MockPython("cpython-3.12.16-windows-x86_64-none");
        MockPython("cpython-3.12.16-windows-arm64-none");
        MockPython("cpython-3.13.2-windows-x86_64-none");
        MockPython("cpython-3.12.other-windows-x86_64-none");
        var candidates=BabelDocSetupService.LocalPythons(_root).ToArray();
        Assert.Equal(2,candidates.Length);
        Assert.Contains("3.12.16-",candidates[0]);
        Assert.Contains("3.12.9-",candidates[1]);
    }

    [Fact]
    public async Task MissingKitNeverRemovesInterruptedFoldersOrSelectsAnUnrelatedExecutable()
    {
        var nested=Path.Combine(Folder("babeldoc/previous"),"keep.txt");
        File.WriteAllText(nested,"notes");
        var unrelated=Path.Combine(Folder("uv-cache/example"),"babeldoc.exe");
        File.WriteAllText(unrelated,"unrelated");
        var service=new BabelDocSetupService(_root,packageDirectory:Folder("missing files"));
        Assert.False((await service.CheckAsync()).Succeeded);
        var result=await service.EnsureInstalledAsync();
        Assert.False(result.Succeeded);
        Assert.Contains("离线文件",result.Message);
        Assert.Equal("notes",File.ReadAllText(nested));
        Assert.Equal("unrelated",File.ReadAllText(unrelated));
    }

    [Fact]
    public async Task CompetingInstallerIsReportedBeforeDownloads()
    {
        using var held=File.Open(Path.Combine(Folder("bd"),"install.lock"),FileMode.Create,FileAccess.ReadWrite,FileShare.None);
        var result=await new BabelDocSetupService(_root,packageDirectory:_root).EnsureInstalledAsync();
        Assert.False(result.Succeeded);
        Assert.Contains("另一个安装窗口",result.Message);
    }

    [Fact]
    public async Task CancelStopsBeforeCreatingToolFolder()
    {
        var result=await new BabelDocSetupService(_root).EnsureInstalledAsync(cancellationToken:new CancellationToken(true));
        Assert.False(result.Succeeded);
        Assert.Contains("取消",result.Message);
        Assert.False(Directory.Exists(_root));
    }

    [Theory]
    [InlineData("untrusted mount point",0)]
    [InlineData("无法遍历该路径，因为它包含不受信任的装入点。",0)]
    [InlineData("device error",448)]
    [InlineData("os error 448",0)]
    public void JunctionErrorsAreNotClassifiedAsNetworkFailures(string text,int code)
    {
        var result=BabelDocSetupService.Failure("准备",text,code);
        Assert.False(result.Succeeded);
        Assert.Contains("448",result.Message);
        Assert.DoesNotContain("代理",result.Message);
    }

    [Fact]
    public void PackageManifestIsCompleteAndPinned()
    {
        var packages=BabelDocSetupService.Packages;
        Assert.Equal(68,packages.Count);
        Assert.Single(packages,p=>p.Pin=="babeldoc=="+BabelDocSetupService.EngineVersion);
        Assert.All(packages,p=>{Assert.EndsWith(".whl",p.Name);Assert.Equal(64,p.Sha256.Length);Assert.True(p.Size>0);});
    }

    [Fact]
    public async Task RejectsCorruptedOrTruncatedPackagesEvenAtSameFileSize()
    {
        var path=Path.Combine(Folder("downloads"),"python");
        var bytes="testdata"u8.ToArray();
        var package=new BabelDocSetupService.Package("python","python","",Convert.ToHexString(SHA256.HashData(bytes)),bytes.Length);
        File.WriteAllBytes(path,bytes);
        Assert.True(await BabelDocSetupService.VerifiedAsync(path,package,default));
        File.WriteAllText(path,"badbytes");
        Assert.False(await BabelDocSetupService.VerifiedAsync(path,package,default));
        File.WriteAllText(path,"");
        Assert.False(await BabelDocSetupService.VerifiedAsync(path,package,default));
    }

    [Theory]
    [InlineData("python/../outside.exe")]
    [InlineData("python/../../hidden.exe")]
    [InlineData("other/python.exe")]
    [InlineData("python/C:/python.exe")]
    public void PythonExtractionRejectsOutsidePaths(string name)
    {
        var archive=Path.Combine(Folder("cache"),"test.tar.gz");
        using(var data=File.Create(archive))
        using(var gzip=new GZipStream(data,CompressionLevel.Fastest))
        using(var tar=new TarWriter(gzip))
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile,name){DataStream=new MemoryStream([1,2,3])});
        Assert.Throws<InvalidDataException>(()=>BabelDocSetupService.UnpackPython(archive,Path.Combine(_root,"test"),default));
        Assert.False(File.Exists(Path.Combine(_root,"outside.exe")));
    }

    public void Dispose()
    {
        var directory=Path.GetFullPath(Path.Combine(_root,"..",".."));
        if (Path.GetFileName(directory).StartsWith("babeldoc-test-",StringComparison.Ordinal)
            && Path.GetDirectoryName(directory)==Path.TrimEndingDirectorySeparator(Path.GetTempPath())
            && Directory.Exists(directory)) Directory.Delete(directory,true);
    }
}

