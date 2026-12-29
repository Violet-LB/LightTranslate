using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace LightTranslate.Infrastructure.Documents;

public sealed record BabelDocSetupResult(bool Succeeded, string Message);

/// <summary>
/// 不通过 uv 的 minor-version junction 启动 Python。所有写入均位于轻译自己的工具目录，
/// 不改 PATH、系统 Python、注册表和防护设置，也不在旧工具树中递归检索或删除。
/// </summary>
public sealed partial class BabelDocSetupService
{
    private static readonly Package OfflineAssets = new("BabelDOC 离线模型和字体",
        "offline_assets_b485a82328a20d1e4b5c37bb9c6472e7af9943333bdffd39a05b1f57d6d7a1da.zip", "", "bcbc6d783420a3f44f1a42f72c22131b5921912fbf4fab015dac9a888ab72774",227523001);
    private readonly string _installRoot;
    private readonly bool _skipExistingCheck;
    private readonly string? _bundle;

    public BabelDocSetupService(string? installRoot = null, bool skipExistingCheck = false, string? packageDirectory = null)
    {
        _installRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(installRoot) ? InstallRoot : installRoot);
        _skipExistingCheck = skipExistingCheck || installRoot != null;
        _bundle = string.IsNullOrWhiteSpace(packageDirectory) ? null : Path.GetFullPath(packageDirectory);
    }

    public static string InstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightTranslate", "tools");

    public static bool IsInstalled => BabelDocTranslationService.FindExecutable() is not null;

    internal static string PrimaryLauncher(string root) => Path.Combine(root, "babeldoc", "babeldoc.exe");
    private static string OldLauncher(string root) => Path.Combine(root, "babeldoc", "Scripts", "babeldoc.exe");

    private static bool Plain(string path, bool directory)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return !attributes.HasFlag(FileAttributes.ReparsePoint) && attributes.HasFlag(FileAttributes.Directory) == directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static void RequireDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        if (!Plain(directory, true))
            throw new IOException("轻译的工具位置不是普通目录。请检查当前用户的本地应用目录，不需要关闭 Windows 防护。");
    }

    internal static IEnumerable<string> LocalPythons(string root)
    {
        // Windows 448 可能发生在获取别名本身的元数据时。先根据叶名称过滤，再单独检查真实目录。
        var older = Path.Combine(root, "python");
        if (!Plain(older, true)) return [];
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint };
            return Directory.EnumerateDirectories(older, "cpython-3.12.*-windows-x86_64-none", options)
                .Where(dir => Regex.IsMatch(Path.GetFileName(dir), @"^cpython-3\.12\.[0-9]{1,3}-windows-x86_64-none$",
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                .Where(dir => Plain(dir,true))
                .Select(dir => Path.Combine(dir,"python.exe"))
                .Where(path => Plain(path,false))
                .OrderByDescending(file => int.Parse(Path.GetFileName(Path.GetDirectoryName(file))!.Split('.')[2].Split('-')[0],
                    System.Globalization.CultureInfo.InvariantCulture))
                .ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private IEnumerable<string> ManagedLaunchers()
    {
        var managed = Path.Combine(_installRoot,"babeldoc");
        if (!Plain(managed,true)) yield break;
        if (Plain(PrimaryLauncher(_installRoot),false)) yield return PrimaryLauncher(_installRoot);
        if (Plain(Path.Combine(managed,"Scripts"),true) && Plain(OldLauncher(_installRoot),false))
            yield return OldLauncher(_installRoot);
    }

    public async Task<BabelDocSetupResult> CheckAsync(CancellationToken token = default)
    {
        var candidates = ManagedLaunchers().ToArray();
        // 对用户显式配置的外部程序只检查发现路径，绝不因打开设置自动执行 PATH 上的陌生程序。
        if (!_skipExistingCheck && BabelDocTranslationService.FindExecutable() is { } selected &&
            !candidates.Contains(selected, StringComparer.OrdinalIgnoreCase))
            return new(true, "检测到外部配置的 BabelDOC。");
        foreach (var candidate in candidates)
        {
            var version = await ProbeAsync(candidate, token).ConfigureAwait(false);
            if (version != null) return new(true, $"BabelDOC {version} 可用。");
            // 应用按相同优先级找到第一个 EXE。即使旧目录有候选也不能把失效的优先入口当作成功。
            break;
        }
        return new(false, candidates.Length == 0 ? "尚未安装 BabelDOC。" :
            "发现无法启动的旧版环境。点击“修复安装”重新建立独立环境。");
    }

    public async Task<BabelDocSetupResult> EnsureInstalledAsync(IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var token = cancellationToken;
        try
        {
            token.ThrowIfCancellationRequested();
            RequireDirectory(_installRoot);
            var runtime = Path.Combine(_installRoot,"bd");
            RequireDirectory(runtime);
            using var guard = TryLock(Path.Combine(runtime, "install.lock"));
            if (guard == null) return new(false, "另一个安装窗口正在处理 BabelDOC，请等它完成再重试。");
            var check = await CheckAsync(token).ConfigureAwait(false);
            if (check.Succeeded) return check;
            var tools = Path.Combine(_installRoot,"babeldoc");
            RequireDirectory(tools);
            var cache = Path.Combine(runtime,"downloads");
            RequireDirectory(cache);
            progress?.Report("1/4  准备独立的 Python 3.12 环境");
            var python = await PreparePythonAsync(runtime,cache,progress,token).ConfigureAwait(false);
            progress?.Report("2/4  校验 BabelDOC 和依赖文件");
            var repository = await PreparePackagesAsync(cache,progress,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            // 每次重建使用全新目录。在新入口可运行前保持现有安装原样。失败时可复用已验证的下载。
            var name = Guid.NewGuid().ToString("N")[..12];
            var environment = Path.Combine(runtime,"env-"+name);
            progress?.Report("3/4  安装引擎及本地依赖");
            var created = await CommandAsync(python, ["-I","-X","utf8","-m","venv","--copies",environment],
                runtime, null, token, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
            if (created.Code != 0) return Failure("创建 Python 环境",created.Tail);
            var venv = Path.Combine(environment,"Scripts","python.exe");
            if (!Plain(venv,false)) return new(false,"没有找到新环境的 Python 程序，请检查可用磁盘空间和目录权限。");
            var requirements = Path.Combine(environment,"requirements.txt");
            await File.WriteAllLinesAsync(requirements, Packages.Select(p => p.Pin+" --hash=sha256:"+p.Sha256),
                new UTF8Encoding(false), token).ConfigureAwait(false);
            var install = await CommandAsync(venv,
                ["-I","-X","utf8","-m","pip","--isolated","--disable-pip-version-check","--no-input",
                 "install","--no-index","--no-cache-dir","--only-binary=:all:","--require-hashes",
                 "--find-links",repository,"--no-warn-script-location","--no-compile","-r",requirements],
                environment, progress, token, TimeSpan.FromMinutes(18)).ConfigureAwait(false);
            if (install.Code != 0) return Failure("安装依赖",install.Tail);
            progress?.Report("4/4  检查依赖并实际启动 BabelDOC");
            var verify = await CommandAsync(venv,["-I","-X","utf8","-m","pip","--isolated",
                "--disable-pip-version-check","check"],environment,null,token,TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            if (verify.Code != 0) return Failure("依赖完整性检查",verify.Tail);
            var command = Path.Combine(environment,"Scripts","babeldoc.exe");
            if (!Plain(command,false)) return new(false,"依赖安装结束，但 BabelDOC 启动器未生成。");
            // pip 的 Windows 启动器内嵌了真实解释器的绝对路径。复制后先实跑，再切换固定入口。
            var next = Path.Combine(tools, "check-"+name+".exe");
            File.Copy(command,next);
            var probe = await CommandAsync(next,["--version"],tools,null,token,TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            if (probe.Code != 0 || !probe.Tail.Contains(EngineVersion,StringComparison.Ordinal))
                return Failure("引擎启动检查",probe.Tail);
            var validation = await CommandAsync(venv,
                ["-I","-X","utf8","-c","import onnxruntime, cv2, pymupdf, babeldoc; print('OK')"],
                environment,null,token,TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            if (validation.Code != 0) return Failure("加载版面组件",validation.Tail);
            if (_bundle != null)
            {
                progress?.Report("安装版面模型、字体和字符映射…");
                var assets = await OfflineFileAsync(OfflineAssets,_bundle,token).ConfigureAwait(false);
                var restore = await CommandAsync(next,["--restore-offline-assets",assets],tools,
                    null,token,TimeSpan.FromMinutes(5)).ConfigureAwait(false);
                if(restore.Code!=0) return Failure("导入离线资源",restore.Tail);
            }
            token.ThrowIfCancellationRequested();
            File.Move(next,PrimaryLauncher(_installRoot),true);
            progress?.Report($"BabelDOC {EngineVersion} 安装和启动检查通过。");
            return new(true,_bundle==null ? $"BabelDOC {EngineVersion} 安装成功。首次翻译可能需要联网获取模型和字体。" :
                $"BabelDOC {EngineVersion}、版面模型和字体已就绪。请在轻译设置的“文档翻译”中选用 BabelDOC 并保存。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { return new(false, "已取消安装。已校验的文件可在下次重试时复用。"); }
        catch (OperationCanceledException)
        { return new(false, "下载超时，已完成的文件会保留。可稍后重试或使用独立离线包。"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return Failure("安装",ex.Message,ex.HResult & 0xffff); }
    }

    private static FileStream? TryLock(string file)
    {
        try { return File.Open(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) {return null;}
    }

    internal static BabelDocSetupResult Failure(string step,string text,int code=0)
    {
        var lower=text.ToLowerInvariant();
        if (code==448 || lower.Contains("untrusted mount point") || text.Contains("不受信任的装入点") ||
            lower.Contains("os error 448") || lower.Contains("winerror 448"))
            return new(false,$"{step}失败。Windows 无法访问当前路径中的目录链接（448）。请在本机普通目录下重试，或使用独立修复包。");
        if (code is 39 or 112 || lower.Contains("no space left") || lower.Contains("not enough space") || text.Contains("磁盘空间不足"))
            return new(false,"磁盘空间不足。请在当前用户所在磁盘至少预留 2 GB 后重试。");
        if (lower.Contains("dll load failed") || lower.Contains("vcruntime") || lower.Contains("msvcp140"))
            return new(false,$"{step}失败。缺少或无法加载运行库，请先安装微软 Visual C++ x64 运行库并核对 CPU 与系统兼容性。");
        if (code is 5 or 32 or 33 || lower.Contains("access is denied") || lower.Contains("permission denied"))
            return new(false,$"{step}时文件正在使用或目录不可写。请先结束外部引擎的任务，确认本机用户目录可写再重试。");
        if (code==206 || lower.Contains("winerror 206"))
            return new(false,"本机用户目录路径过长，无法创建引擎文件。请使用较短的本地路径。");
        var tail=string.Join(" ",text.Split(['\n','\r'],StringSplitOptions.RemoveEmptyEntries).TakeLast(2)).Trim();
        if (tail.Length>230) tail=tail[^230..];
        return new(false,step+"未完成。"+(tail.Length>0 ? tail : "未获取到有效的版本号，请查看安装日志或重试。"));
    }

    private static async Task<string?> ProbeAsync(string executable,CancellationToken token)
    {
        try
        {
            var result=await CommandAsync(executable,["--version"],Path.GetDirectoryName(executable)!,null,
                token,TimeSpan.FromSeconds(45)).ConfigureAwait(false);
            if (result.Code!=0) return null;
            var version=Regex.Match(result.Tail,@"\b\d+\.\d+\.\d+\b").Value;
            return version.Length>0 ? version : null;
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException)
        { return null; }
    }

    private static async Task<(int Code,string Tail)> CommandAsync(string exe,IEnumerable<string> args,
        string workingDirectory,IProgress<string>? progress,CancellationToken token,TimeSpan timeout)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=workingDirectory,
            RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.Where(k=>k.StartsWith("UV_",StringComparison.OrdinalIgnoreCase) ||
            k.StartsWith("PIP_",StringComparison.OrdinalIgnoreCase) || k.StartsWith("PYTHON",StringComparison.OrdinalIgnoreCase) ||
            k.Equals("VIRTUAL_ENV",StringComparison.OrdinalIgnoreCase) || k.Equals("CONDA_PREFIX",StringComparison.OrdinalIgnoreCase) ||
            k.EndsWith("API_KEY",StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["PYTHONUTF8"]="1";
        start.Environment["PYTHONIOENCODING"]="utf-8";
        start.Environment["PYTHONNOUSERSITE"]="1";
        start.Environment["PIP_CONFIG_FILE"]="NUL";
        start.Environment["NO_COLOR"]="1";
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(timeout);
        token.ThrowIfCancellationRequested();
        using var process=Process.Start(start) ?? throw new IOException("系统无法启动安装程序。");
        using var onStop=stop.Token.Register(()=>
        {
            try { if(!process.HasExited) process.Kill(entireProcessTree:true); }
            catch(Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        });
        var tail=new System.Collections.Concurrent.ConcurrentQueue<string>();
        async Task Pump(StreamReader input)
        {
            while(await input.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if(string.IsNullOrWhiteSpace(line)) continue;
                if (line.Length>500) line=line[..500]+"…";
                tail.Enqueue(line);
                while(tail.Count>10) tail.TryDequeue(out _);
                progress?.Report(line);
            }
        }
        var stdout=Pump(process.StandardOutput);
        var stderr=Pump(process.StandardError);
        try
        {
            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout,stderr).WaitAsync(stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return (process.ExitCode,string.Join("\n",tail));
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        { throw new TimeoutException("启动或安装超时，请检查磁盘空间、网络和本地目录。"); }
    }
}

