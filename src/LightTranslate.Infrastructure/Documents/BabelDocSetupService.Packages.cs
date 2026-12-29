using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LightTranslate.Infrastructure.Documents;

public sealed partial class BabelDocSetupService
{
    internal const string EngineVersion = "0.8.2";
    internal sealed record Package(string Pin, string Name, string Url, string Sha256, long Size);

    internal static readonly Package Python = new("cpython==3.12.16", "python.tar.gz",
        "https://github.com/astral-sh/python-build-standalone/releases/download/20261215/cpython-3.12.16%2B20261215-x86_64-pc-windows-msvc-install_only_stripped.tar.gz",
        "51ce1061f62891598a63d3adefd55d4e6381ac82f2d2dbc7fe352511789831da",22404750);
    private static readonly Lazy<Package[]> PackageData = new(() =>
    {
        using var source = typeof(BabelDocSetupService).Assembly.GetManifestResourceStream("LightTranslate.BabelDocPackages.json")
            ?? throw new InvalidDataException("安装清单缺失，请使用完整的轻译安装包。");
        var packages=JsonSerializer.Deserialize<Package[]>(source) ?? [];
        if (packages.Length==0 || !packages.Any(p=>p.Pin=="babeldoc=="+EngineVersion) ||
            packages.DistinctBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Count()!=packages.Length ||
            packages.Any(p=>!Regex.IsMatch(p.Name,@"^[a-zA-Z0-9][a-zA-Z0-9_+.-]*\.whl$") ||
                    !Regex.IsMatch(p.Pin,@"^[a-zA-Z0-9._-]+==[a-zA-Z0-9._+!-]+$") ||
                    !Regex.IsMatch(p.Sha256,"^[0-9a-f]{64}$") || p.Size<=0 ||
                    !p.Url.StartsWith("https://files.pythonhosted.org/packages/",StringComparison.Ordinal) ||
                    !p.Url.EndsWith("/"+p.Name,StringComparison.Ordinal)))
            throw new InvalidDataException("安装清单校验失败。");
        return packages;
    });
    internal static IReadOnlyList<Package> Packages => PackageData.Value;
    private static readonly HttpClient Download = new() {Timeout=TimeSpan.FromMinutes(8)};

    private async Task<string> PreparePythonAsync(string runtime,string cache,IProgress<string>? progress,CancellationToken token)
    {
        var directory=Path.Combine(runtime,"py31216");
        var actual=Path.Combine(directory,"python.exe");
        if(Plain(directory,true) && await IsPythonAsync(actual,token).ConfigureAwait(false))
        {
            progress?.Report("已检测到轻译专用 Python 3.12.16。");
            return actual;
        }
        // 离线包固定使用经校验的解释器。在线重试可复用旧引导程序已解压到真实版本号目录的运行时。
        if(_bundle==null)
        {
            foreach(var exe in LocalPythons(_installRoot))
            {
                if(!await IsPythonAsync(exe,token).ConfigureAwait(false))continue;
                progress?.Report("复用已有的 Python 3.12 实体目录，已跳过版本别名。");
                return exe;
            }
        }
        if (Directory.Exists(directory) || File.Exists(directory))
            directory=Path.Combine(runtime,"py-"+Guid.NewGuid().ToString("N")[..10]);
        progress?.Report(_bundle==null?"获取 Python 3.12.16（约 22 MB）…":"校验离线 Python 3.12.16…");
        var archive=_bundle==null?await GetFileAsync(Python,cache,token).ConfigureAwait(false):
            await OfflineFileAsync(Python,_bundle,token).ConfigureAwait(false);
        var stage=Path.Combine(runtime,"unpack-"+Guid.NewGuid().ToString("N")[..10]);
        await Task.Run(()=>UnpackPython(archive,stage,token),token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Directory.Move(stage,directory);
        actual=Path.Combine(directory,"python.exe");
        if(!await IsPythonAsync(actual,token).ConfigureAwait(false))
            throw new InvalidDataException("本机未能启动 Python 3.12，请检查系统版本和应用程序控制策略。");
        return actual;
    }

    private static async Task<bool> IsPythonAsync(string exe,CancellationToken token)
    {
        if(!Plain(exe,false))return false;
        try
        {
            var check=await CommandAsync(exe,["-I","-X","utf8","-c",
                "import sys,struct,venv,ensurepip,ssl; assert sys.version_info[:2]==(3,12) and struct.calcsize('P')==8; print('CP312')"],
                Path.GetDirectoryName(exe)!,null,token,TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            return check.Code==0 && check.Tail.Contains("CP312",StringComparison.Ordinal);
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException)
        {return false;}
    }

    internal static void UnpackPython(string archive,string staging,CancellationToken token)
    {
        if(Directory.Exists(staging)||File.Exists(staging))throw new IOException("Python 临时目录冲突，请重试。");
        RequireDirectory(staging);
        var parent=Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging))+Path.DirectorySeparatorChar;
        using var source=File.OpenRead(archive);
        using var gzip=new GZipStream(source,CompressionMode.Decompress);
        using var reader=new TarReader(gzip);
        long bytes=0;
        while (reader.GetNextEntry() is { } entry)
        {
            token.ThrowIfCancellationRequested();
            if(entry.EntryType==TarEntryType.Directory)continue;
            // 有些 ustar 文件名字段在 NUL 终止符后带有旧的填充字节。.NET 8 可能把它们一并返回。
            var entryName=entry.Name.Split('\0',2)[0];
            if(entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                !entryName.StartsWith("python/",StringComparison.Ordinal) ||
                entryName.Contains('\\') || entryName.Contains(':') || entryName.Split('/').Any(s=>s is "." or ".." or ""))
                throw new InvalidDataException("解释器压缩包包含非普通文件或异常路径。");
            var name=Path.GetFullPath(Path.Combine(staging,entryName[7..]));
            if(!name.StartsWith(parent,StringComparison.OrdinalIgnoreCase)||entry.Length>256L*1024*1024 ||
                (bytes+=entry.Length)>512L*1024*1024)
                throw new InvalidDataException("解释器文件位置或体积异常。");
            Directory.CreateDirectory(Path.GetDirectoryName(name)!);
            using var output=new FileStream(name,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            entry.DataStream?.CopyTo(output);
        }
        if(!Plain(Path.Combine(staging,"python.exe"),false))throw new InvalidDataException("解释器文件不完整。");
    }

    private async Task<string> PreparePackagesAsync(string cache,IProgress<string>? progress,CancellationToken token)
    {
        var directory=Path.Combine(_bundle??cache,"wheelhouse");
        if(_bundle==null)RequireDirectory(directory);
        else if(!Plain(directory,true))throw new InvalidDataException("请完整解压离线包，依赖目录缺失。");
        var count=0;
        using var canceled=CancellationTokenSource.CreateLinkedTokenSource(token);
        var parallel=new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=canceled.Token};
        await Parallel.ForEachAsync(Packages,parallel,async(item,ct)=>
        {
            if (_bundle!=null)await OfflineFileAsync(item,directory,ct).ConfigureAwait(false);
            else await GetFileAsync(item,directory,ct).ConfigureAwait(false);
            var n=Interlocked.Increment(ref count);
            if(n==1||n%4==0||n==Packages.Count)progress?.Report($"已校验 {n}/{Packages.Count}　{item.Pin}");
        }).ConfigureAwait(false);
        return directory;
    }

    internal static async Task<bool> VerifiedAsync(string path,Package spec,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Plain(path,false) || new FileInfo(path).Length!=spec.Size) return false;
        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash=await SHA256.HashDataAsync(file,token).ConfigureAwait(false);
        return Convert.ToHexString(hash).Equals(spec.Sha256,StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> OfflineFileAsync(Package spec,string directory,CancellationToken token)
    {
        var path=Path.Combine(directory,spec.Name);
        if(!await VerifiedAsync(path,spec,token).ConfigureAwait(false))
            throw new InvalidDataException($"离线文件缺失或校验失败（{spec.Pin}）。请重新传输完整的修复包。");
        return path;
    }

    private static async Task<string> GetFileAsync(Package spec,string directory,CancellationToken token)
    {
        var target=Path.Combine(directory,spec.Name);
        if(await VerifiedAsync(target,spec,token).ConfigureAwait(false))return target;
        var urls=spec==Python
            ? new[]{spec.Url,spec.Url.Replace("https://github.com/","https://releases.astral.sh/github/",StringComparison.Ordinal)}
            : new[]{spec.Url,spec.Url.Replace("https://files.pythonhosted.org/","https://mirrors.aliyun.com/pypi/",StringComparison.Ordinal),
                spec.Url.Replace("https://files.pythonhosted.org/","https://pypi.tuna.tsinghua.edu.cn/",StringComparison.Ordinal)};
        var bad=false;
        foreach(var url in urls.Prepend(spec.Url))
        {
            token.ThrowIfCancellationRequested();
            var part=Path.Combine(directory,"partial-"+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMinutes(10));
                using var response=await Download.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if(response.RequestMessage?.RequestUri?.Scheme!=Uri.UriSchemeHttps ||
                    response.Content.Headers.ContentLength is { } length && length!=spec.Size)
                { bad=true;continue; }
                await using(var input=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false))
                await using(var output=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous))
                {
                    var buffer=new byte[131072];
                    int read;
                    while((read=await input.ReadAsync(buffer,deadline.Token).ConfigureAwait(false))>0)
                    {
                        if(output.Length+read>spec.Size){bad=true;break;}
                        await output.WriteAsync(buffer.AsMemory(0,read),deadline.Token).ConfigureAwait(false);
                    }
                }
                if(!await VerifiedAsync(part,spec,token).ConfigureAwait(false)){bad=true;continue;}
                File.Move(part,target,true);
                return target;
            }
            catch(HttpRequestException) { }
            catch(OperationCanceledException) when(!token.IsCancellationRequested) { }
            catch(IOException ex) when (ex.InnerException is System.Net.Sockets.SocketException or HttpRequestException ||
                ex is HttpIOException) { }
            finally
            {
                try{ File.Delete(part); }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException) { }
            }
        }
        throw new IOException(bad ? $"{spec.Pin} 下载不完整或未通过校验，已停止安装。请重试或使用离线修复包。" :
            $"无法下载 {spec.Pin}。可重试或改用独立的离线修复包。");
    }
}

