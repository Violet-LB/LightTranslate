# Third-Party Notices

轻译包含或引用以下第三方组件。本文件提供归属和许可证入口；各许可证的完整条款以对应
上游项目为准。

## Tesseract .NET wrapper 5.2.0

- Project: <https://github.com/charlesw/tesseract>
- NuGet: <https://www.nuget.org/packages/Tesseract/5.2.0>
- Copyright: Charles Weld and contributors
- License: Apache License 2.0

NuGet 包同时提供轻译运行所需的 Windows Tesseract 5 和 Leptonica 原生二进制文件。

## Tesseract OCR

- Project: <https://github.com/tesseract-ocr/tesseract>
- Copyright: Google LLC and Tesseract contributors
- License: Apache License 2.0

## Leptonica

- Project: <https://github.com/DanBloomberg/leptonica>
- Copyright: Dan Bloomberg and contributors
- License: BSD 2-Clause

## tessdata_fast English model

- Project: <https://github.com/tesseract-ocr/tessdata_fast>
- File: `assets/tessdata/eng.traineddata`
- License: Apache License 2.0
- Bundled license text: `assets/tessdata/LICENSE`

该模型仅在本机执行 OCR，不在首次运行时下载。

## WpfMath / XamlMath.Shared 2.1.0

- Project: https://github.com/ForNeVeR/xaml-math/tree/v2.1.0
- Copyright: 2010 Alex Regueiro; 2023 WPF-Math Contributors; 2023 XAML-Math Contributors
- Code license: MIT
- Computer Modern fonts: Knuth License（字体未修改）
- jlm_msam10.ttf: SIL Open Font License 1.1, American Mathematical Society
- 完整许可证随应用放在 `licenses/XamlMath-MIT.txt` 与 `licenses/XamlMath-FONT-LICENSES.md`；
  源文件位于 `assets/licenses/`。

用于在本机排版数学公式，无运行时网络请求。

## PdfPig 0.1.9

- Project: <https://github.com/UglyToad/PdfPig>
- NuGet: <https://www.nuget.org/packages/PdfPig/0.1.9>
- Copyright: UglyToad and contributors
- License: Apache License 2.0
- 用途：文档对照翻译的 PDF 文本与坐标抽取（本机解析，无网络请求）。
- 完整许可证：`licenses/Apache-2.0.txt`（源文件 `assets/licenses/Apache-2.0.txt`）。

## PDFtoImage 4.1.0

- Project: <https://github.com/sungaila/PDFtoImage>
- NuGet: <https://www.nuget.org/packages/PDFtoImage/4.1.0>
- Copyright: David Sungaila
- License: MIT
- 用途：把 PDF 页渲染成位图，供内置阅读器与导出使用（本机渲染，无网络请求）。

## SkiaSharp 2.88.8

- Project: <https://github.com/mono/SkiaSharp>
- NuGet: <https://www.nuget.org/packages/SkiaSharp/2.88.8>
- Copyright: 2015–2016 Xamarin, Inc.；2017–2018 Microsoft Corporation
- License: MIT
- 用途：PDFtoImage 的位图后端。
- 完整许可证：`licenses/MIT.txt`、`licenses/SkiaSharp-LICENSE.txt`；Skia 与其余第三方组件的
  声明见 `licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt`（源文件均在 `assets/licenses/`）。

## PDFium（经 bblanchon.PDFium.Win32 128.0.6569 分发）

- Project: <https://pdfium.googlesource.com/pdfium/>（Chromium 项目）
- 分发包: <https://github.com/bblanchon/pdfium-binaries>
- Copyright: 2014 The PDFium Authors
- License: BSD 3-Clause（另含 Chromium 项目自身的第三方组件声明）
- 用途：PDF 页栅格化与文本层解析的原生库，随安装包一起分发在本机运行，不产生网络请求。
- 完整许可证：`licenses/PDFium-LICENSE.txt`；打包脚本本身为 MIT，见
  `licenses/PDFium-BSD-3-Clause.txt`。HarfBuzz（Old MIT）见 `licenses/HarfBuzz-OLD-MIT.txt`。


## PdfSharpCore 1.3.67（含传递依赖 SharpZipLib、SixLabors.ImageSharp、SixLabors.Fonts）

- Project: <https://github.com/ststeiger/PdfSharpCore>
- NuGet: <https://www.nuget.org/packages/PdfSharpCore/1.3.67>
- Copyright: 2005–2007 empira Software GmbH；2016 David Dunscombe 等
- License: MIT
- 用途：只在“矢量页导出”里修改 PDF 内容流（删除被翻译段的原文文字），运行在内存中，
  不访问网络。
- 完整许可证：`licenses/PdfSharpCore-MIT.txt`（源文件 `assets/licenses/`）。
- 传递依赖：SharpZipLib 1.4.2（MIT）、SixLabors.ImageSharp 1.0.4（Apache-2.0）、
  SixLabors.Fonts 1.0.0-beta17（Apache-2.0）；Apache-2.0 全文见
  `licenses/Apache-2.0.txt`，MIT 全文见 `licenses/MIT.txt`。

> 以上四个组件自 1.8.0 起随轻译分发；它们只在本机执行，不访问网络。原生的
> `pdfium.dll` 与 `libSkiaSharp.dll` 使自包含安装包体积增大。
