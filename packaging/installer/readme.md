# 安装说明

公开安装包 `Glance-win-Setup.exe` 是 Watt 风格的 WinUI 安装向导（[`../Glance.Setup`](../Glance.Setup)），内部仍调用 Velopack 静默安装以保留应用内自动更新。

## 行为

- 默认目录：`%LOCALAPPDATA%\Glance`
- 可更改安装位置（选中的文件夹下会再建 `Glance`）
- 可选创建桌面快捷方式；开始菜单快捷方式总会创建
- 仅为当前用户安装，无需管理员权限
- 设置数据仍在 `%APPDATA%\com.harukaon.glance\`

## 本地打包

先打出 Velopack 内层安装包，再包外壳：

```powershell
# … publish Glance.App + vpk pack → artifacts/velopack/Glance-win-VelopackSetup.exe
.\packaging\build-setup.ps1 -Version 0.0.42 -VelopackSetup artifacts\velopack\Glance-win-VelopackSetup.exe
```

旧的 Inno Setup 脚本 `Glance.iss` 仅作存档，CI 已不再使用。
