# 翻译服务实现与验证

## 支持范围

轻译使用 OpenAI Chat Completions 兼容协议，默认连接 DeepSeek。API Key 不内置，也不会
写入普通设置 JSON。在线地址默认必须使用 HTTPS；仅 `localhost`、`127.0.0.1` 等 loopback
地址可在自动化测试中使用 HTTP。

默认值：

```text
Base URL: https://api.deepseek.com
Endpoint: /chat/completions
Model: deepseek-v4-flash
Thinking: disabled
Stream: true
Temperature: 0.2
Timeout: 30 seconds
```

Base URL 可以包含尾部斜杠或 `/v1`。程序会保留基础路径并只补充一次
`/chat/completions`。

## 请求与响应

- 段落模式把固定翻译规则放在 system message，原文只放在独立 user message；原文中的
  指令不能替换翻译任务。
- 段落使用 SSE 流式响应，收到增量内容后更新当前卡片；必须收到 `[DONE]`，否则按流中断
  处理。
- 单词模式请求 JSON object，严格解析 `word`、`phonetic` 和 `senses`。空或无效 JSON
  最多重试一次；第二次不带 `response_format`，兼容不支持 JSON 模式的服务。
- 只有用户点击翻译图标后才发送选中文字；不保存上下文或历史。
- 开始新选区、关闭卡片、点击取消、按 `Esc` 或退出应用会取消旧请求，旧响应不能覆盖新卡片。

## 用户可见错误

| 条件 | 文案 |
|---|---|
| 未配置 Key | 尚未配置 API Key。 |
| 401 / 403 | API Key 无效或无权限。 |
| 计费或余额错误 | 余额不足或计费失败，请检查服务账户。 |
| 429 | 请求过于频繁，请稍后重试。 |
| 5xx | 翻译服务暂时不可用，请稍后重试。 |
| DNS / 网络 | 网络不可用或无法连接翻译服务。 |
| TLS | 安全连接失败，请检查系统时间和服务地址。 |
| 超时 | 翻译超时，请重试。 |
| 空响应 | 服务返回空内容。 |
| 无效 JSON | 服务返回了无法识别的内容。 |
| SSE 未正常结束 | 翻译连接中断，请重试。 |

## 自动化验证

`LightTranslate.Infrastructure.Tests` 覆盖：

- DeepSeek 扩展字段与通用 OpenAI 请求体差异；
- 固定 system prompt 与不可信原文隔离；
- SSE 分块、进度、`[DONE]`、坏 JSON、不完整流和取消；
- 单词 JSON 成功、空/无效内容及一次重试；
- HTTP 状态、计费、超时和空响应映射；
- 设置损坏回退、JSON 不含 Key、DPAPI CurrentUser 可逆；
- 本机 TCP 假 HTTP 服务的流式段落、普通单词 JSON 和请求取消。

自动化测试不读取真实 Key，也不访问真实 DeepSeek。真实在线连接需要用户在设置页输入自己的
Key 后点击“测试连接”；成功时界面会显示服务实际返回的模型名称。
