# 品牌资源

当前图标源是 [folio-mark.xaml](folio-mark.xaml)。项目根目录的 [图标生成脚本](../../scripts/build-reading-icons.ps1) 在 Windows 上栅格化十种尺寸，同时重建正常、暂停两套 PNG 与 ICO。该命令会覆盖受版本控制的文件，只有更新图标时才需要执行。

[阅读封面](../../src/LightTranslate.App/Reading/ResearchPlate.cs) 使用程序绘制。可选的 [日间](../../src/LightTranslate.App/Assets/Lake.png) 与 [夜间](../../src/LightTranslate.App/Assets/LakeNight.png) 山水图沿用项目原有生成式插图。

[pine-mark.xaml](pine-mark.xaml) 和 [reading-master.png](reading-master.png) 是既有设计源，保留供作者确认。应用项目没有把它们声明为运行时资源。原始创作说明和生成提示保存在清理前的版本中。
