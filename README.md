<div align="center">

<img src="docs/icon.png" width="110" alt="NVCustomRes Icon" />

# NVCustomRes — NVIDIA 自定义分辨率小工具

**解决开启 DSC / 高刷显示器下 NVIDIA 控制面板「自定义分辨率」变灰不可用的问题**  
一款超轻量（~100 KB）、零依赖、原生 WPF 开发的 Windows 桌面小工具，通过安全写入驱动注册表 `NV_Modes` 一键恢复/添加窗口化游戏自定义分辨率。

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20x64-0078D6?style=flat-square)](#)
[![Framework](https://img.shields.io/badge/.NET%20Framework-4.x%20Built--in-76B900?style=flat-square)](#)
[![License](https://img.shields.io/badge/License-MIT-green?style=flat-square)](LICENSE)

</div>

---

## 界面预览

<div align="center">
  <img src="docs/preview.png" width="520" alt="NVCustomRes 界面预览" />
</div>

---

## 为什么需要这个工具？

在使用 4K 高刷（144Hz / 180Hz / 240Hz）或高色深 HDR 显示器时，显卡与显示器通常会自动启用 **DSC（显示流压缩）**。在 NVIDIA RTX 40 系及更早显卡驱动中，**只要链路开启了 DSC，NVIDIA 控制面板里的「自定义分辨率」按钮就会被强制置灰**。

通过在显卡驱动注册表项的 `NV_Modes`（`REG_MULTI_SZ`）中插入自定义分辨率，可以让 Windows 和游戏直接识别所需分辨率（非常适合单屏/大屏玩窗口化游戏，且保持桌面原生高刷不变）。  
但由于**每次更新 NVIDIA 显卡驱动后 `NV_Modes` 都会被重置**，手动 `Win+R -> regedit -> 搜索定位 -> 编辑多字符串` 非常繁琐——这就是本工具诞生的原因。

---

## 核心特性

- **单文件极简体验**：编译后仅 ~100 KB，基于 Windows 内置 `.NET Framework 4.x WPF`，无需额外安装任何运行库。
- **自动定位 NVIDIA 显卡项**：自动检索 `HKLM\SYSTEM\CurrentControlSet\Control\Class` 下包含 `NV_Modes` 的 NVIDIA 显卡子项（重装驱动后子项编号从 `0001` 变为 `0000`/`0002` 也能自动识别）。
- **兼容新旧驱动格式**：同时兼容 `{*}S 640x480x32,64 ...` 与 `{*}SHV 1280x720x8,16,32,64 ...` 格式，自动防重、严格保留 `REG_MULTI_SZ` 类型并写入后二次校验。
- **可视化分辨率管理**：
  - 实时检测每项分辨率状态（**已在注册表** / **待写入**）
  - 支持自由勾选、常见窗口化分辨率一键快捷添加、以及自定义输入任意 `宽 × 高`
  - 列表配置自动持久化保存在 `%LocalAppData%\NVCustomRes\presets.txt`
- **三种贴心应用方式**：
  - **应用并重启电脑**
  - **仅应用（稍后手动重启）**
  - **应用并关机**
- **安全备份与按需提权**：
  - 平时查看与编辑列表无需弹窗；仅实际写入注册表时自动弹出一次 UAC 管理员确认。
  - 每次写入前自动导出完整 `.reg` 备份至 `%LocalAppData%\NVCustomRes\Backups\`，随时可双击还原。

---

## 快速使用

1. 前往右侧 **[Releases](https://github.com/zhouwei-1019/NVCustomRes/releases)** 页面下载最新版的 `NVIDIA自定义分辨率.exe`。
2. 放到桌面或任意目录，双击打开即可使用。
3. 勾选你需要的分辨率（或新增自己的分辨率），点击底部任意应用按钮，重启或重新开机后即可在 **NVIDIA 控制面板** 和 **Windows 显示设置 / 游戏内分辨率选项** 中看到它们。

> **提示**：每次升级 NVIDIA 显卡驱动后，只需再次双击本工具并点一下应用即可一键恢复。

---

## 从源码编译

本项目不依赖 Visual Studio 或额外 SDK，只要是 Windows 10 / 11，在项目根目录直接运行 PowerShell 即可编译出独立的 `.exe`：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

如需重新生成高分辨率应用图标 `app.ico`（需 Python + Pillow）：

```powershell
python .\make_icon.py
```

---

## 参考与致谢

- B 站教程：[曲线救国，NVIDIA控制面板自定义灰色的情况下自定义窗口化游戏分辨率](https://www.bilibili.com/opus/937296992299646981)
- 原始技术讨论：[AVSForum - NV_Modes Custom Resolutions](https://www.avsforum.com/posts/59354962/)

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
