<p align="center">
  <img src="assets/taily-title.gif" width="680" alt="Taily · 像素字标与纯黑方块">
</p>

<p align="center">为 Windows 文字光标加上跟随打字、方向键和窗口切换的拖尾。</p>

<p align="center">
  <a href="https://github.com/Andante-Assai/Taily/releases/latest/download/Taily.exe"><img src="https://img.shields.io/badge/Download-Windows%20x64-0969da?style=flat-square" alt="下载 Windows x64 版"></a>
  <a href="https://github.com/Andante-Assai/Taily/releases"><img src="https://img.shields.io/github/v/release/Andante-Assai/Taily?style=flat-square&amp;label=Release&amp;color=0969da" alt="最新发布版本"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL%20v3-555?style=flat-square" alt="GNU GPL v3 许可证"></a>
</p>

<p align="center">
  <a href="#开始使用">开始使用</a> · <a href="#调整效果">调整效果</a> · <a href="#从源码构建">从源码构建</a>
</p>

<p align="center">
  <br>
  <img src="assets/preview.gif" width="760" alt="Taily 的文字光标在浅色和深色编辑区之间移动，拖尾逐渐收拢">
  <br>
  <sub>预览使用 Taily 的软件渲染路径和预设的光标位置生成。</sub>
</p>

## 开始使用

1. 把 `Taily.exe` 放到固定目录，双击运行。程序只在通知区域显示一个**纯黑正方形**，可以展开隐藏图标查找。
2. 点击图标打开菜单。建议先用「自动黑白」和「单字增强」，需要更明显的竖线时将「Windows 文字光标宽度」设为 4 像素。
3. 使用微信时，打开「系统光标常亮」，再切出输入框并重新聚焦。保留「微信备用定位（局部像素）」开启。

支持 Windows x64 和 .NET Framework 4.8，主要在 Windows 11 上测试。单文件便携版无需管理员权限。发布的 EXE 未做代码签名。

### 为什么微信推荐常亮

部分微信版本自己绘制绿色光标，Windows 在打字时可能拿不到标准插入点坐标。原生竖线闪灭时，定位也会中断。Taily 可以在当前用户的 Windows 设置里关闭文字光标闪烁，让遵循该设置的编辑器持续显示插入点。

微信备用定位使用原生绿色竖线确认位置。它不会把汉字笔画、历史行首或 Taily 自己画的黑白拖尾当作新坐标。输入法或应用没有提供可用位置时，效果可能暂时中断。

**系统常亮和宽度会影响其他应用，退出 Taily 后仍保留。** 首次运行不会自动更改这两项。再次点击「系统光标常亮」可以恢复之前的闪烁间隔，宽度可在原菜单中改回。若没有备份，恢复闪烁时使用 530 毫秒。

## 调整效果

| 选项 | 作用 |
| --- | --- |
| 配色 | 浅底黑线、深底白线，也可选择固定颜色。 |
| 光标与拖尾同色 | 在插入点补画实线。关闭后保留应用原生光标。 |
| 拖尾速度 | 轻快、Kitty 默认、舒缓、单字增强。 |
| 跨应用拖尾 | 从上一个有效插入点过渡到新输入框。 |
| 运动模糊 | 对移动中的尾部做时间采样。静止时没有辉光或描边。 |
| GPU 加速 | 用 Direct3D 11 和 DirectComposition 合成。不可用时回退到软件绘制。 |

## 自启与移除

按 `Win + R`，输入 `shell:startup`，把指向 `Taily.exe` 的快捷方式放到打开的文件夹中，即可登录时启动。删除快捷方式可取消自启。

要彻底移除，先按需还原系统光标设置，从托盘退出，再删除 EXE、快捷方式和 `%LOCALAPPDATA%\Taily` 中的配置。也可以运行 `Taily.exe --exit` 退出当前实例。

## 定位和隐私

Taily 使用 Win32、MSAA 和 UI Automation 查询前台插入点，必要时在内存中采样局部屏幕像素，用于背景配色、边缘对齐和微信定位。程序不保存屏幕截图、输入内容或按键记录，不联网。关闭微信备用定位后，自动配色和其他应用的边缘校准仍可能使用局部像素。

自绘控件、多光标编辑器、受保护窗口以及部分输入法可能无法可靠提供插入点。不同显示缩放下，原生竖线和覆盖层也可能有细小偏差。

## 从源码构建

在 Windows x64 上使用系统自带的 **Windows PowerShell 5.1** 和 .NET Framework 4.8。进入仓库根目录运行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

构建脚本从系统的 `UIAutomationCore.dll` 生成互操作声明，使用 .NET Framework 编译器将所需接口嵌入 `build\Taily.exe`。只需要 EXE 就能运行。省略 `-Test` 可跳过回归测试。

- `src/Tracking` 负责焦点、插入点、输入法和局部定位。
- `src/Rendering` 负责四角运动、抗锯齿、GPU 合成及软件回退。
- `src/Program.cs` 管理单实例、托盘菜单和帧调度。
- `tests/Regression.cs` 验证动画收尾、输入框切换、微信定位以及浏览器行首回跳保护。

## 许可与致谢

采用 [GNU GPL v3](LICENSE)。四角运动和拖尾收尾参考 Kovid Goyal 与 kitty 贡献者的 [cursor_trail.c](https://github.com/kovidgoyal/kitty/blob/2620b45b23e1da3f09fec845ff3f1bdb7b29ba34/kitty/cursor_trail.c) 和 [运动模糊着色器](https://github.com/kovidgoyal/kitty/blob/2620b45b23e1da3f09fec845ff3f1bdb7b29ba34/kitty/shaders/custom/cursor-trail-motion-blur.slang)，在 Windows 上用 C# 实现。

原着色器版权归 Kovid Goyal 所有，Copyright (C) 2026 Kovid Goyal。
