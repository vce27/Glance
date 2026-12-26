# Glance (WinUI 3)

Screenshot OCR / translate desktop app for Windows. Native **WinUI 3 + Mica** rewrite of the former Tauri/WebView build.

## Screenshot

![Glance translating English text into Simplified Chinese](docs/screenshots/glance-translation.jpg)

## Requirements

- Windows 10 1809+ (Windows 11 recommended)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build
- Developer Mode recommended for first-run tooling

## Build & run

```powershell
cd winui
dotnet restore Glance.sln
dotnet build Glance.sln -c Release -p:Platform=x64
dotnet run --project Glance.App -c Release -p:Platform=x64
```

Publish self-contained:

```powershell
cd winui
dotnet publish Glance.App\Glance.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:PublishTrimmed=false -o .\publish\win-x64
```

Install (Velopack, enables auto-update):

```powershell
# after vpk pack … -o .\publish\velopack
.\winui\publish\velopack\Glance-win-Setup.exe
# or silent:
.\winui\publish\velopack\Glance-win-Setup.exe --silent
```

App installs to `%LOCALAPPDATA%\Glance\`. Do **not** manually copy `publish\win-x64\*` into that folder — it breaks Velopack.

## Features (MVP)

- Light **Mica** main window (Fluent controls)
- Text translate via **Bing**
- Screenshot region translate via **Youdao** image OCR
- OCR-copy hotkey → clipboard
- Tray (close hides to tray), single instance, autostart `--minimized`
- Settings at `%APPDATA%\com.harukaon.glance\`
- **Velopack** auto-update from GitHub Releases (Setup installer); `v*` tags publish Setup + portable ZIP

## Project layout

```
winui/
  Glance.App/       WinUI shell (Mica, tray, hotkeys, main UI, Velopack)
  Glance.Core/      settings JSON, Youdao, Bing, proxy, LLM
  Glance.Capture/   BitBlt + selection overlay
legacy-tauri/       archived Tauri 2 + WebView sources
```

## Updates (Velopack)

Install via the `Glance-win-Setup.exe` from GitHub Releases (not the portable ZIP). Then:

- Settings → **自动检查**: startup check, notify when a newer release exists
- **检查更新**: download + restart into the new version

Update feed defaults to `https://github.com/vce27/Glance` Releases. Override locally with `GLANCE_UPDATE_SOURCE`.

## Hotkeys

Configured in settings (Tauri-style strings still accepted), e.g. `F4`, `Alt+M`, `CommandOrControl+Shift+X`.

## Legacy

The previous Tauri implementation lives under `legacy-tauri/` for reference. Windows development continues on this WinUI tree.

### 小体积框架依赖版（可选）

默认发布仍包含运行时，适合直接安装。开发者也可以使用框架依赖发布配置生成较小的版本。

```powershell
dotnet publish winui/Glance.App/Glance.App.csproj -c Release -r win-x64 -p:Platform=x64 -p:PublishProfile=FrameworkDependent -o publish/framework-dependent
vpk pack --packId Glance --packVersion 1.0.0 --packDir publish/framework-dependent --mainExe Glance.exe --packTitle Glance --packAuthors vce27 --outputDir artifacts/framework-dependent --runtime win-x64
```

目标电脑需要安装匹配架构的 .NET 10 Desktop Runtime 和与项目所用 Windows App SDK 版本兼容的 Windows App Runtime。上述测试打包命令不会自动安装这些运行时。便携版同样需要它们。


## 离线翻译

在设置中的「离线翻译语言包」下载英↔中语言包。语言包独立于安装包，首次下载需要联网。安装后可在文本引擎中选择「离线」，在线引擎失败时也会对支持的英中方向尝试离线翻译。

语言包约 391 MiB，来自 [Glance offline-mt-v1](https://github.com/vce27/Glance/releases/tag/offline-mt-v1)。离线翻译仅覆盖文本英中互译，截图识别仍取决于现有 OCR 服务。
