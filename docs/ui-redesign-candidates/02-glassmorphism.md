# 轻译 1.3.0 UI 玻璃拟态设计规格（方案 B）

> 文档类型：实施规格（供实施者/验证者依据；用户已拍板：玻璃拟态全面重设计 + 版本 1.3.0）
> 状态：规格就绪 · 代码实施待下轮执行
> 依据：`WindFalcon/文档/research/ui-redesign-integration.md`（整合案）+ 现状代码勘查（App.xaml 单套浅色令牌、四窗口内联硬编码色值清单）

## 1. 设计目标

- 方向：Windows 11 亚克力（Acrylic）玻璃拟态风格，现代化、通透、柔和
- 覆盖面：设置页（MainWindow）、翻译卡片（TranslationCardWindow）、生词本（VocabularyBookWindow）、划词按钮（SelectionIconWindow）、选区覆盖层（ScreenSelectionOverlayWindow）、托盘（TrayIconService）
- 含深色模式：浅/深双套令牌，深色默认跟随 Windows 系统主题（可配置，默认开启）
- 硬约束：只改视觉呈现；不改变任何交互逻辑、数据绑定、code-behind 行为；x:Name / 事件名 / 结构元素一律保留

## 2. 令牌体系（浅/深双套）

命名约定：`语义 + 后缀`，浅深两套同键名、不同色值，运行时整体切换（App.xaml 两个 ResourceDictionary + ThemeManager 切换）。

### 2.1 表面与层次

| 令牌键 | 浅色 | 深色 | 用途 |
|---|---|---|---|
| `AppBackgroundBrush` | #FFF4F3F9 | #FF17171C | 窗口底色（亚克力基色） |
| `SurfaceBrush` | #E6FFFFFF | #E62A2A31 | 卡片主表面（半透明白，亚克力感） |
| `SurfaceElevatedBrush` | #F2FFFFFF | #F2363640 | 抬升表面（结果区/输入区内衬） |
| `PanelBrush` | #D9F7F6FB | #D92E2E37 | 面板/内嵌区 |
| `AccentSubtleBrush` | #E8F0EEFF | #332E3A66 | 强调极淡底（信息条） |
| `AccentSoftBrush` | #E0E3DFF7 | #402E3A66 | 强调淡底（徽标/悬停） |

### 2.2 边框与分隔

| 令牌键 | 浅色 | 深色 | 用途 |
|---|---|---|---|
| `BorderBrush` | #CCE4E1EC | #664B4B58 | 卡片描边 |
| `DividerBrush` | #66E1DEE9 | #334B4B58 | 分隔线 |
| `ControlBorderBrush` | #CCD8D5E2 | #66FFFFFF | 输入控件描边 |

### 2.3 文本

| 令牌键 | 浅色 | 深色 | 用途 |
|---|---|---|---|
| `TextBrush` | #FF1F2430 | #FFF0F0F5 | 主文本 |
| `MutedTextBrush` | #FF70788A | #FF9A9AA8 | 次级文本 |
| `CardSubtleTextBrush`（卡片私有） | #FF858EA0 | #FF8A8A99 | 卡片提示文本 |

### 2.4 强调与状态

| 令牌键 | 浅色 | 深色 | 用途 |
|---|---|---|---|
| `AccentBrush` | #FF6254D9 | #FF8B7FF5 | 主强调（保留现状品牌紫） |
| `AccentHoverBrush` | #FF5143C3 | #FF9C90F7 | 强调悬停 |
| `AccentPressedBrush` | #FF3E31AC | #FF6F63D9 | 强调按下 |
| `AccentTextBrush` | #FF6254D9 | #FFA99FF8 | 强调文字 |
| `SuccessBrush` | #FF16835B | #FF3DB783 | 成功态 |
| `SuccessSoftBrush` | #E0E5F6EC | #33346A4E | 成功淡底 |
| `DangerBrush` | #FFB84A43 | #FFF26C63 | 错误态 |

### 2.5 阴影与模糊

- 主阴影：`DropShadowEffect` BlurRadius 20–26、Opacity 0.12–0.18（浅）／0.35（深）、Direction 270、ShadowDepth 4–7
- 真模糊降级（详见 §4）：三档——亚克力 DWM → 半透明纯色 → 不透明纯色；**`DropShadowEffect.Color` 使用 DynamicResource 时 Freezable 不冻结，需运行时验证**（若报冻结异常改回静态值并按降级路径处理）

## 3. 控件模板（App.xaml 全局，8 件）

- `Button`（主按钮）：AccentBrush 底、白字、CornerRadius 10、悬停/按下/禁用态用 AccentHover/Pressed/透明度
- `SecondaryButton`：SurfaceElevatedBrush 底 + BorderBrush 描边、TextBrush 字、悬停 AccentSoftBrush
- `IconButton`：透明底、无边框、悬停 AccentSubtleBrush 圆角底
- `TextBox`：PanelBrush 底、ControlBorderBrush 描边、CornerRadius 8、聚焦时 AccentBrush 描边（VisualState）
- `PasswordBox`：同 TextBox
- `ComboBox` / `ComboBoxItem`：同输入控件体系，下拉 SurfaceBrush 底、悬停项 AccentSubtleBrush
- `CheckBox`：勾选盒使用 AccentBrush、圆角、悬停柔和

## 4. 真模糊三档降级（ThemeManager.cs）

1. **档一（目标）**：窗口支持亚克力/模糊时用半透明表面（`SurfaceBrush` 的 A 通道）+ 阴影，呈现通透玻璃感
2. **档二（AllowsTransparency 分层窗口，如翻译卡片）**：真模糊不可用 → 半透明纯色表面（提高 A 不透明度至 E6–F2）+ 阴影，仍具玻璃质感
3. **档三（降级底线）**：极端环境 → 全不透明纯色（F2–FF），保可用性
- 判定与切换封装在 `ThemeManager`（单例），App 启动时应用；`App.xaml.cs` 增加启动时读取系统主题并挂接 `SystemEvents.UserPreferenceChanged`（主题变更时切换）

## 5. 四界面改造要点

### 5.1 设置页（MainWindow）
- 顶部品牌区：Logo 阴影保留（阴影色改令牌）、「设置」徽标、状态胶囊收敛 `#FFD2EADF` → `SuccessSoftBrush`
- SectionCard：`SurfaceBrush` 半透明 + 阴影 + CornerRadius 14；内嵌信息条收敛 `#FFDCD7F5`/`#FFE0DCF3` → `AccentSubtleBrush`
- OCR 状态条收敛 `#FFA6F4C5` → `SuccessSoftBrush`
- 深色令牌切换后全部自动适配

### 5.2 翻译卡片（TranslationCardWindow，AllowsTransparency + SizeToContent）
- 私有令牌收敛：`CardHairlineBrush #FFE8E5ED` → DividerBrush；`CardSubtleTextBrush #FF858EA0` → 深色对应值；Status* 三组 → 状态令牌
- `SelectableResultText.SelectionBrush #FFD8D2F7` → AccentSoftBrush
- 关闭/动作按钮模板内的 `#FFF2F0F5`/`#FFE9E6ED`/`#FF4F586A`/`#FFE5E1F7` → 对应语义令牌
- 卡片主表面 `SurfaceBrush` 半透明 + 阴影（DropShadowEffect 0.14→令牌化深浅）；拖动手柄、四边四角缩放、生词抽屉、分隔条结构与事件全部保留
- 分隔条 `#FFF7F5FB`/`#FFD3CEE4` → PanelBrush/AccentSoftBrush

### 5.3 生词本（VocabularyBookWindow）
- 窗口内硬编码色值收敛为令牌；列表行分隔/悬停沿用 CardVocabularyRowButton 体系；整体随深色切换

### 5.4 划词按钮 / 选区覆盖层 / 托盘
- SelectionIconWindow：圆角/悬停态统一，色值走令牌
- ScreenSelectionOverlayWindow.cs：覆盖层颜色与主题一致（浅/深各一套，随系统主题）
- TrayIconService.cs：托盘菜单仅涉及颜色时收敛；**托盘深色策略**：优先挂钩 ThemeManager 事件换肤（方案 B），不可行则浅色常量（方案 A），实施时二选一并记录

## 6. 内联硬编码色值收敛清单（现状勘查）

以下色值必须替换为 §2 令牌（按 §5 逐窗口落实）：

- MainWindow：`#FFD2EADF`（状态胶囊描边）、`#FFDCD7F5`（翻译服务信息条）、`#FFE0DCF3`（划词信息条）、`#FFA6F4C5`（OCR 状态条）
- TranslationCardWindow：`#FFE8E5ED`（hairline）、`#FF858EA0`（subtle text）、`#FFD8D2F7`（选择色）、`#FFF2F0F5`/`#FFE9E6ED`/`#FF4F586A`（关闭按钮态）、`#FFE5E1F7`（次按钮按下）、`#FFF7F5FB`/`#FFD3CEE4`（分隔条）、`#FFAAA5BC`（缩放手柄）、`#FF5143C3`（译标阴影）、`#FF27232F`/`#FF383240`（卡片/结果区阴影）
- VocabularyBookWindow：勘查后按同规则收敛（约 2–6 处内联色）
- 各窗口 Status* 系列（Loading/Success/Error 的 Background/Border/Foreground）→ 状态令牌

## 7. 实施与验收

1. **实施顺序**：App.xaml 双套令牌 + 8 模板 → ThemeManager.cs + App.xaml.cs 补丁 → 四窗口收敛与玻璃层次 → 覆盖层/托盘 → 全量构建与测试
2. **验证命令**：`powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1`（restore + Release + 全量测试 155 项，exit 0）
3. **静态检查**：grep 确认 §6 清单内色值不再出现于四个窗口 XAML 与 App.xaml；x:Name/事件名未变
4. **打包**：`powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-release.ps1 -Version 1.3.0 -Publisher LightTranslate`，产物 `artifacts/installer/LightTranslate-Setup-1.3.0-x64.exe` + `.sha256`
5. **风险**：DropShadowEffect.Color 用 DynamicResource 的 Freezable 冻结问题需运行验证；托盘深色方案需拍板；AllowsTransparency 分层窗口无真模糊（降级档二）

## 8. 本回合执行记录（2026-08-18）

- 用户拍板：玻璃拟态全面重设计 + 版本 1.3.0
- 团队实施因平台运行时权限问题（设计/落盘 worker 被锁定为只读、无写文件工具）未能落盘代码，零源码改动
- 本规格文档已落盘，作为后续实施与验收的唯一依据；App.xaml 等代码实施待下一轮按本规格执行

### 后续实施（已完成）

- 双套令牌 `Themes/Light.xaml` / `Themes/Dark.xaml` 已接入；`ThemeManager` 按
  `FollowSystemTheme` 在启动与运行期切换，并监听 `SystemEvents.UserPreferenceChanged`。
- 四窗口（设置页、翻译卡片、生词本、划词按钮）与 OCR 覆盖层、托盘菜单已完成
  令牌化与深色适配；硬编码色值收敛，XAML 大量使用 `DynamicResource` 支持实时换肤。
- 版本号已提升至 `1.3.0`，Release 构建与全量测试通过。
