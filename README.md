# 魔法水桶

《最终幻想 XIV》国服的卫月 S 怪计时与触发助手。可查看四大区开闸、条件订阅、地图点位和尝试记录。

## 安装

在卫月的「设置 → 第三方插件库」添加以下地址，刷新后搜索 **魔法水桶**。

```text
https://raw.githubusercontent.com/Laficia/DalamudPlugins/main/pluginmaster.json
```

旧订阅和单插件订阅现仅显示迁移提示。已安装的插件可以继续使用。请先添加主库并刷新，再停用旧订阅。如安装来源仍为旧地址，请先备份并保留配置，再从主库重装。详见[换源步骤](https://github.com/Laficia/DalamudPlugins/blob/main/MIGRATION.md)。安装后输入 `/水桶` 或 `/srankflag` 打开主窗口。

[使用指南](docs/USER_GUIDE.zh-CN.md) · [下载安装包](https://github.com/Laficia/MagicBucket/releases/latest)

## 开发与来源

使用 .NET 10 SDK 和国服 Dalamud API 15。运行 `./build-local.ps1` 生成开发插件，运行 `./build-release.ps1` 生成发布包与 SHA-256 校验文件。SDK 不在默认位置时，使用脚本参数 `-DalamudLibPath`。

确认安装包可下载后，在发行目录的 `release-manifest.json` 中补充更新说明，用它更新 `Laficia/DalamudPlugins` 的 `plugins/SrankFlag/manifest.json`，再在主库运行 `scripts/Sync-Feeds.ps1` 生成正式订阅。本仓库根目录的 `repo.json` 仅用于迁移提示，请保留原文件。

本仓库基于 [MiSaKaQAQ/MagicBucket v1.2.13](https://github.com/MiSaKaQAQ/MagicBucket/releases/tag/v1.2.13) 发布包恢复。这里的工程由反编译后修复整理，插件清单保留原作者 `hunhuan`。依赖与原始声明见 [第三方来源说明](THIRD-PARTY-NOTICES.md)。
