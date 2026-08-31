# 多模型配置

轻译可以在设置页保存多套 OpenAI Chat Completions 兼容配置。每套配置包含：

- 配置名称；
- API Key；
- Base URL；
- 模型名；
- 思考模式：服务默认、关闭或开启；
- 思考等级：服务默认、`none`、`minimal`、`low`、`medium`、`high`、`xhigh` 或 `max`。

从“当前模型配置”下拉框选择一项后，页面会显示该配置自己的字段。切换前的编辑内容会
暂存在当前设置窗口中；点击底部“保存设置”后，当前选中的配置立即成为划词翻译和 OCR
翻译所使用的配置。

“服务默认”表示不发送相应字段。选择“关闭”或“开启”时会发送
`thinking.type=disabled/enabled`；选择具体思考等级时会发送 `reasoning_effort`。
思考模式和等级彼此独立，便于兼容只接受其中一个参数的服务。若服务不支持某个参数，
将对应选项保持为“服务默认”即可。

“新建配置”会加入一套空白接口配置；“删除”会在确认后移除当前配置。为了保证应用始终
有可编辑的翻译服务入口，最后一套配置不能删除。配置名称不允许重复，最多保存 30 套。

普通配置元数据保存在：

```text
%LocalAppData%\LightTranslate\settings.json
```

API Key 不写入该 JSON。所有配置的 Key 按配置 ID 组成版本化凭据文档，再由 Windows
DPAPI CurrentUser 加密到：

```text
%LocalAppData%\LightTranslate\credentials.dat
```

旧版 `credentials.dat` 中的单个 API Key 会在读取时关联到自动生成的默认配置；下一次
保存设置时升级为多配置凭据格式。
