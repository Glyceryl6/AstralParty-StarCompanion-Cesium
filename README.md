# 星伴桌宠（StarCompanion）v0.1.1

面向《吉星派对》Unity IL2CPP / HybridCLR 的 CesiumLoader Mod。基于 **StarCompanion v0.1.0** 修复；目标 SDK 仍为 **CesiumLoader 3.8.10**。本包为源码增量，不包含游戏资产、CesiumLoader SDK DLL 或编译后的 Mod DLL。

## 本次更新

- 默认显示在 **HomePanel 中 UI_Home_Button_PlayerInfo（装扮/玩家资料按钮）左侧**，不再按页面最右边缘摆放。根据实际按钮位置确定初始区域，并避开底栏。
- **按住角色左键拖动**即可移动桌宠；位置以首页可用范围的相对比例保存，改变分辨率或重新进入首页后会自动还原。右键菜单可选择「重置桌宠位置」，回到装扮按钮左侧。
- 移除角色下方的提示文字。角色整个显示区域使用可响应鼠标的透明组件；**直接右键角色**打开菜单，单击角色播放欢呼动作。
- 动作改为加载与对局相同的 `CharacterAsset` 动画控制器，不再为攻击、受伤、技能等动作尝试请求不存在的独立 UI 预览资源。优先使用原生触发器/状态，个别动作允许播放角色已打包的动画片段；结束后恢复原版角色状态机待机。角色与皮肤不同，动作列表仍可能存在不可用项目，选择时显示提示，不会持续重复加载。
- 角色菜单优先显示角色头像立绘，皮肤菜单显示相应的准备立绘。增加缩略图空间，修正动态创建 `GLoader` 时图片加载和尺寸设置的顺序。
- 保持原有投喂礼物与角色/皮肤选择功能。

## 操作

- **右键桌宠本体**：互动菜单，可切换角色、皮肤、动作、投喂礼物、恢复默认位置。
- **左键单击桌宠**：欢呼；**按住左键拖动**：调整位置并自动保存。
- 角色/皮肤选择菜单采用分页，显示图片和名称。只改变桌宠预览，不更改账号实际装备的皮肤。

## 配置

下列配置通过 CesiumLoader 的 `ModConfig` 保存（通常在该 Mod 的 `config.json` 中）：

| 键 | 默认值 | 用途 |
|---|---|---|
| `companion.visible` | `true` | 显示或隐藏桌宠 |
| `companion.heroId` | `0` | 上次选择的角色 |
| `companion.skinId` | `0` | 上次选择的皮肤 |
| `companion.positionX` | `-1` | 横向相对位置，-1 = 自动跟随装扮按钮定位 |
| `companion.positionY` | `-1` | 纵向相对位置，-1 = 自动跟随装扮按钮定位 |

拖动后横纵位置保存为 0–10000 的整数比例。点击「重置桌宠位置」会把两项恢复为 `-1`。

## 构建所需引用

将匹配的 DLL 放入项目 `refs/`，使用 .NET SDK 构建 `netstandard2.0` 项目：

- `CesiumLoader.SDK.dll`（SDK 3.8.10）
- `AstralParty.Runtime.dll`（当前游戏版本编译程序集，**只有反编译源码不足以编译**）
- `UnityEngine.CoreModule.dll`、`UnityEngine.AnimationModule.dll`、`UnityEngine.InputLegacyModule.dll`
- `Unity.Addressables.dll`、`Unity.ResourceManager.dll`（本次对局动画资源加载新增引用）
- `UniTask.dll`、`Google.Protobuf.Runtime.dll`
- 若运行时将 FairyGUI 独立打包，还需 `FairyGUI.dll`

在 Windows 上执行 `dotnet build StarCompanion.csproj -c Release`，将编译后的 `StarCompanion.dll` 和 `StarCompanion.json` 安装至 CesiumLoader 的 `mods/StarCompanion/`，随后重启游戏。

## 测试与限制

本次已检查源码所引用的游戏成员和 FairyGUI 事件模式，并验证 Git 补丁对 v0.1.0 的应用；**没有完整的目标游戏 DLL、资源包和可运行游戏环境，无法在此进行真实编译、资源存在性及运行时点击测试**。

建议在游戏首页验证四项：①角色是否出现在装扮按钮左侧；②直接右键角色是否显示菜单，拖动后是否记住位置；③角色与皮肤是否显示相应立绘；④入场、受伤、技能、进食等动作对当前角色是否有效。部分角色或特殊皮肤在对局本身可能缺少特定动作，代码只会提示不可用，不会伪造资源。
