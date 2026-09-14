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

## LaTeX 转换

“转 LaTeX”走的是与翻译并列的独立方法（`ITranslationService.ConvertToLatexAsync`），
**不是第三种 `TranslationMode`**。理由：`mode == Word ? ... : ...` 这类三元在四个位置
（system prompt 选择、`response_format` 开关、流式/非流式路由、卡片标题）都是二元的，
新增枚举值会让它们全部静默走段落分支且编译器抓不到。这四处现已改成显式 `switch` +
`ArgumentOutOfRangeException`。

请求特征：

- system prompt 是 `TranslationPrompts.LatexSystemPrompt`；正文译成简体中文，数学内容
  一律 LaTeX 化，只输出正文；
- **非流式**，`stream: false`，`Accept: application/json`；
- **不发送 `response_format`**——要的是 Markdown 正文，不是 JSON；
- 输入是文字时 `content` 为普通字符串；带截图时 `content` 变成数组，**图像在前、文字在后**：
  `[{"type":"image_url","image_url":{"url":"data:image/png;base64,..."}},{"type":"text","text":...}]`。
  文字不像正常英文散文（`LatexTextTrustPolicy.ContainsProseWord` 为假）时，text 部分改用固定
  提示语占位——截图在的时候它就是原文，把 OCR 的残缺片段放在前面会让模型照着它编。
  无文字时同样用固定提示语；
- base64 在请求体构造时**同步**编码完成（发生在第一个 `await` 之前）。这是有意的：卡片可能在
  请求在途时清零截图数组，惰性编码会静默发出一个全零的 PNG。

响应先经 `LatexResponsePolicy.Normalize` 剥离最外层代码围栏并归一 `\r\n`——模型经常无视
“不要用代码围栏”的要求。剥离后为空则按“服务返回空内容。”处理。

## 用户可见错误

| 条件 | 文案 |
|---|---|
| 未配置 Key | 尚未配置 API Key。 |
| 401 / 403 | API Key 无效或无权限。 |
| 计费或余额错误 | 余额不足或计费失败，请检查服务账户。 |
| 429 | 请求过于频繁，请稍后重试。 |
| 5xx | 翻译服务暂时不可用，请稍后重试。 |
| 其他 4xx（带截图的 LaTeX 请求） | 视觉模型拒绝了请求，请检查当前模型是否支持图片输入。 |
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
- 本机 TCP 假 HTTP 服务的流式段落、普通单词 JSON、LaTeX 转换（含多模态请求体上线）和请求取消。

自动化测试不读取真实 Key，也不访问真实 DeepSeek。真实在线连接需要用户在设置页输入自己的
Key 后点击“测试连接”；成功时界面会显示服务实际返回的模型名称。
