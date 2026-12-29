using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Translation;

public sealed class LocalHttpServerIntegrationTests
{
    [Fact]
    public async Task ParagraphTranslation_StreamsFromLocalHttpServer()
    {
        const string sse =
            """
            data: {"model":"fake-sse-model","choices":[{"delta":{"content":"严谨"}}]}

            data: {"choices":[{"delta":{"content":"翻译"}}]}

            data: [DONE]

            """;
        await using var server = new LocalFakeChatServer(
            "text/event-stream",
            sse);
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var service = new OpenAiCompatibleTranslationService(httpClient);
        var updates = new List<string>();

        var result = await service.TranslateAsync(
            "A rigorous translation.",
            TranslationMode.Paragraph,
            CreateOptions(server.BaseUrl),
            new ImmediateProgress<string>(updates.Add),
            CancellationToken.None);
        await server.Completion;

        Assert.Equal("严谨翻译", result.Text);
        Assert.Equal(["严谨", "严谨翻译"], updates);
        Assert.Equal(
            "/chat/completions",
            server.RequestTarget);
        Assert.Equal(
            "Bearer integration-test-key",
            server.Authorization);
        Assert.Contains(
            "A rigorous translation.",
            server.RequestBody);
    }

    [Fact]
    public async Task WordTranslation_ReadsJsonFromLocalHttpServer()
    {
        const string response =
            """
            {
              "model": "fake-json-model",
              "choices": [
                {
                  "message": {
                    "content": "{\"word\":\"paper\",\"phonetic\":\"/ˈpeɪpər/\",\"senses\":[{\"partOfSpeech\":\"名词\",\"meanings\":[\"论文\",\"纸\"]}]}"
                  }
                }
              ]
            }
            """;
        await using var server = new LocalFakeChatServer(
            "application/json",
            response);
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var service = new OpenAiCompatibleTranslationService(httpClient);

        var result = await service.TranslateAsync(
            "paper",
            TranslationMode.Word,
            CreateOptions(server.BaseUrl),
            progress: null,
            CancellationToken.None);
        await server.Completion;

        Assert.Equal("paper", result.Word!.Word);
        Assert.Equal(["论文", "纸"], result.Word.Senses[0].Meanings);
        Assert.Contains("\"response_format\"", server.RequestBody);
    }

    [Fact]
    public async Task LatexConversion_WithProseTextAndImage_SendsBothOverTheWire()
    {
        const string response =
            """
            {
              "model": "fake-vision-model",
              "choices": [
                { "message": { "content": "质能关系为 $E = mc^2$。" } }
              ]
            }
            """;
        const string prose =
            "The energy of the system satisfies the relation below.";
        await using var server = new LocalFakeChatServer(
            "application/json",
            response);
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var service = new OpenAiCompatibleTranslationService(httpClient);

        var latex = await service.ConvertToLatexAsync(
            new LatexConversionRequest
            {
                Text = prose,
                Png = new byte[] { 137, 80, 78, 71 }
            },
            CreateOptions(server.BaseUrl),
            CancellationToken.None);
        await server.Completion;

        // 这条测试的价值在于：多模态请求体真的上了线，而不只是在工厂里长对了样子。
        Assert.Equal("质能关系为 $E = mc^2$。", latex);
        Assert.Contains("\"image_url\"", server.RequestBody);
        Assert.Contains(
            "\"data:image/png;base64,",
            server.RequestBody);
        // 像散文的 OCR 文字仍然一并送出。
        Assert.Contains(prose, server.RequestBody);
        Assert.Equal("Bearer integration-test-key", server.Authorization);
    }

    [Fact]
    public async Task LatexConversion_WithFormulaGarbageAndImage_DropsOcrTextOverTheWire()
    {
        const string response =
            """
            {
              "model": "fake-vision-model",
              "choices": [
                { "message": { "content": "$\\hat{y}_i = f_\\theta(\\mathbf{x}_i)$" } }
              ]
            }
            """;
        const string garbage = "Gi = fo(xi)";
        await using var server = new LocalFakeChatServer(
            "application/json",
            response);
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var service = new OpenAiCompatibleTranslationService(httpClient);

        await service.ConvertToLatexAsync(
            new LatexConversionRequest
            {
                Text = garbage,
                Png = new byte[] { 137, 80, 78, 71 }
            },
            CreateOptions(server.BaseUrl),
            CancellationToken.None);
        await server.Completion;

        // 本轮公式质量修复的核心闸门：被 OCR 弄坏的片段不能上到线上，
        // 否则模型会锚定它，把 ŷ_i = f_θ(x_i) 抄成 G_i = f_o(x_i)。
        Assert.DoesNotContain(garbage, server.RequestBody);
        Assert.Contains("\"image_url\"", server.RequestBody);
    }

    [Fact]
    public async Task LatexConversion_TextOnly_SendsNoImagePart()
    {
        const string response =
            """
            {
              "model": "fake-model",
              "choices": [
                { "message": { "content": "$x^2$" } }
              ]
            }
            """;
        await using var server = new LocalFakeChatServer(
            "application/json",
            response);
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var service = new OpenAiCompatibleTranslationService(httpClient);

        await service.ConvertToLatexAsync(
            new LatexConversionRequest { Text = "x^2" },
            CreateOptions(server.BaseUrl),
            CancellationToken.None);
        await server.Completion;

        // 隐私开关关闭路径的自动化闸门：截图字节根本不会被复制，
        // 因此请求体里不能出现任何图像字段。
        Assert.DoesNotContain("image_url", server.RequestBody);
        Assert.DoesNotContain("base64", server.RequestBody);
    }

    [Fact]
    public async Task Translation_CanBeCancelledWhileServerIsWaiting()
    {
        await using var server = new LocalFakeChatServer(
            "text/event-stream",
            "data: [DONE]\n\n",
            TimeSpan.FromSeconds(5));
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        var service = new OpenAiCompatibleTranslationService(httpClient);
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.TranslateAsync(
                "Cancel this request.",
                TranslationMode.Paragraph,
                CreateOptions(server.BaseUrl),
                progress: null,
                cancellation.Token));
    }

    [Fact]
    public async Task ParagraphTranslation_MapsMalformedSseChunkToInvalidResponse()
    {
        const string sse =
            """
            data: {not-json}

            data: [DONE]

            """;
        await using var server = new LocalFakeChatServer(
            "text/event-stream",
            sse);
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var service = new OpenAiCompatibleTranslationService(httpClient);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.TranslateAsync(
                "Broken chunk.",
                TranslationMode.Paragraph,
                CreateOptions(server.BaseUrl),
                progress: null,
                CancellationToken.None));

        // InvalidDataException 继承自 SystemException 而不是 IOException，
        // 曾经整条逃出错误映射，丢掉 InvalidResponse 分类并显示通用文案。
        Assert.Equal(
            TranslationFailureKind.InvalidResponse,
            exception.Kind);
    }

    private static TranslationServiceOptions CreateOptions(string baseUrl) =>
        new()
        {
            ApiKey = "integration-test-key",
            BaseUrl = baseUrl,
            Model = "fake-model",
            ThinkingMode = ThinkingMode.Disabled
        };

    private sealed class ImmediateProgress<T>(Action<T> report)
        : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class LocalFakeChatServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly string _contentType;
        private readonly string _responseBody;
        private readonly TimeSpan _responseDelay;

        internal LocalFakeChatServer(
            string contentType,
            string responseBody,
            TimeSpan? responseDelay = null)
        {
            _contentType = contentType;
            _responseBody = responseBody;
            _responseDelay = responseDelay ?? TimeSpan.Zero;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            BaseUrl = $"http://127.0.0.1:{endpoint.Port}";
            Completion = RunAsync(_cancellation.Token);
        }

        internal string BaseUrl { get; }

        internal string RequestTarget { get; private set; } = string.Empty;

        internal string Authorization { get; private set; } = string.Empty;

        internal string RequestBody { get; private set; } = string.Empty;

        internal Task Completion { get; }

        public async ValueTask DisposeAsync()
        {
            _cancellation.Cancel();
            _listener.Stop();
            try
            {
                await Completion;
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }

            _cancellation.Dispose();
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            using var client = await _listener.AcceptTcpClientAsync(
                cancellationToken);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(
                stream,
                Encoding.ASCII,
                detectEncodingFromByteOrderMarks: false,
                leaveOpen: true);

            var requestLine = await reader.ReadLineAsync(cancellationToken) ??
                              throw new InvalidDataException(
                                  "缺少 HTTP 请求行。");
            var requestParts = requestLine.Split(' ');
            RequestTarget = requestParts.Length >= 2
                ? requestParts[1]
                : string.Empty;

            var contentLength = 0;
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (string.IsNullOrEmpty(line))
                {
                    break;
                }

                var separator = line.IndexOf(':');
                if (separator <= 0)
                {
                    continue;
                }

                var name = line[..separator];
                var value = line[(separator + 1)..].Trim();
                if (name.Equals(
                        "Content-Length",
                        StringComparison.OrdinalIgnoreCase))
                {
                    contentLength = int.Parse(
                        value,
                        System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (name.Equals(
                             "Authorization",
                             StringComparison.OrdinalIgnoreCase))
                {
                    Authorization = value;
                }
            }

            if (contentLength > 0)
            {
                var buffer = new char[contentLength];
                var read = 0;
                while (read < buffer.Length)
                {
                    var count = await reader.ReadAsync(
                        buffer.AsMemory(read),
                        cancellationToken);
                    if (count == 0)
                    {
                        break;
                    }

                    read += count;
                }

                RequestBody = new string(buffer, 0, read);
            }

            if (_responseDelay > TimeSpan.Zero)
            {
                await Task.Delay(_responseDelay, cancellationToken);
            }

            var responseBytes = Encoding.UTF8.GetBytes(_responseBody);
            var headers = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                $"Content-Type: {_contentType}; charset=utf-8\r\n" +
                $"Content-Length: {responseBytes.Length}\r\n" +
                "Connection: close\r\n\r\n");
            await stream.WriteAsync(headers, cancellationToken);
            await stream.WriteAsync(responseBytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
    }
}
