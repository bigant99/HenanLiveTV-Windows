# 河南电视直播 · Windows 版

基于 [HenanLiveTV](https://github.com/bigant99/HenanLiveTV)（Google TV / 安卓电视版）移植的 Windows 桌面电视直播应用。WPF + LibVLC 实现，无需安装任何运行环境（自带 .NET 运行时与 VLC 播放内核），解压即用，离线运行，不采集任何数据。

## 功能特性

与安卓版对齐：

- **频道浏览**：分组标签（全部 / ★ 收藏 / 各分组）+ 卡片网格，方向键或鼠标操作，收藏置顶
- **多线路自动切换**：同一台标的多条地址自动合并，播放失败按“最近可用 > 未失败 > 刚失败”的顺序切换，直到出画
- **线路健康记忆**：每条地址记录最近成功/失败时间（15 分钟内成功过的优先），每台记住上次成功的首选线路，下次直接命中
- **播放前线路探测**：多线路台标起播前并发探测（HEAD/Range 轻量请求），直接用最先响应的线路，减少黑屏等待
- **播放看门狗**：20 秒内未出画面自动判失败切下一线路，不会无限转圈
- **频道面板**：播放中按 Enter 呼出左侧面板，分组 + 频道两级导航，Enter 切台，F 收藏
- **内置河南电信直播源**：随程序提供，可开关；支持添加网址源（m3u/txt）、导入本地文件，自动识别 UTF-8 / GBK 编码
- **在线更新直播源**：源管理 →「在线更新源」，从公开仓库按运营商分类（电信 / 联通 / 移动）点选下载，raw / jsdelivr / ghproxy 三镜像自动切换；下载后成为可开关、可删除、可重复更新的「在线」类源
- **导入导出**：频道列表导出为 M3U / TXT，附 TXT / M3U 源模板，方便 U 盘拷贝
- **上次频道自动续播**：启动后直接播放上次观看的频道（可关闭）
- **自动更新**：从公开更新仓库读取 update.json，下载更新包校验 SHA-256 后自动替换并重启

## 安装

1. 从 [Releases](https://github.com/bigant99/HenanLiveTV-Windows/releases) 下载 `HenanLiveTV-Windows-x.y.z-win-x64.zip`
2. 校验（可选）：`Get-FileHash xxx.zip -Algorithm SHA256` 与 `.sha256` 文件比对
3. 解压到任意**可写目录**（更新时需要覆盖文件，建议不要放 Program Files）
4. 双击 `HenanLiveTV.exe` 运行

> 解压时请完整解压整个文件夹（包含 `libvlc\`、`assets\`），不要只拷贝 exe。

## 快捷键

| 主界面 | |
| --- | --- |
| 方向键 | 在频道网格中移动 |
| Enter / 双击 | 播放选中频道 |
| F | 收藏 / 取消收藏 |
| F5 | 重新加载所有源 |
| Ctrl+S | 源管理 |

| 播放界面 | |
| --- | --- |
| ← / →（滚轮） | 上一个 / 下一个频道 |
| ↑ / ↓ | 显示 / 隐藏信息条 |
| Enter / 单击 | 呼出频道面板 |
| Esc | 关闭面板；再按返回频道列表 |
| F11 / 双击 | 全屏切换 |
| F | 收藏当前频道 |
| M | 静音 |
| Ctrl+↑ / ↓ | 音量调节 |
| 右键 | 菜单（频道列表 / 全屏 / 源管理 / 设置 / 退出） |

## 直播源格式

内置源为 `assets\henan_telecom.m3u`（GBK 编码）。自定义源支持三种写法，可混用：

```
[CCTV]
CCTV1,http://example.com/cctv1.m3u8
CCTV5|http://line1/cctv5.m3u8|http://line2/cctv5.m3u8   ← 推荐：一台多线路
```

M3U 格式支持 `tvg-name`、`group-title`、`#EXTGRP`。同一台标（同分组同名）的多个地址播放时作为备用线路。

所有数据保存在本机：`%APPDATA%\HenanLiveTV\`（设置、自定义源、收藏、线路记忆、日志），不上传任何内容。

## 自动更新

程序读取公开更新仓库 `HenanLiveTV-Windows-update` 的 `update.json`（三镜像自动切换：raw / jsdelivr / ghproxy），格式：

```json
{
  "version": "1.0.1",
  "notes": "更新说明",
  "size": 95000000,
  "sha256": "…",
  "downloadUrls": ["https://github.com/.../HenanLiveTV-Windows-1.0.1-win-x64.zip"]
}
```

用户确认后下载并校验，程序退出时由独立脚本完成目录替换并自动重启；用户数据不受影响。每 24 小时静默检查一次新版本。

## 从源码构建

本地（需 .NET 9 SDK，Windows x64）：

```powershell
dotnet publish src\HenanLiveTV.Windows.csproj -c Release -r win-x64 --self-contained true -o dist
```

推送到 `main` 分支或打 `v*` 标签会触发 GitHub Actions 自动构建（`.github/workflows/build.yml`）：

- 自包含发布（含 .NET 运行时 + VLC x64）
- 校验 `libvlc\win-x64\libvlc.dll` 与内置源存在
- 打包 zip 并生成 SHA-256
- `v*` 标签时附到 Release

版本号在 `src\HenanLiveTV.Windows.csproj` 的 `<Version>` 中维护，发版时递增。

## 与安卓版的关系

两版共用同一套直播源格式（`台名,地址` / `台名|线路1|线路2` / `[分组]`），导出的源文件可互相导入。安卓版见 [HenanLiveTV](https://github.com/bigant99/HenanLiveTV)。

## 版权

钢铁爬虫工作室版权所有 联系邮箱：430467@qq.com
