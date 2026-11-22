# 星伴桌宠（StarCompanion）v0.1.0

面向《吉星派对》HybridCLR / IL2CPP 热更新运行时的 CesiumLoader MOD，按 **CesiumLoader SDK 3.8.10** 的公开 API 与旧 MOD 项目结构编写。

## 功能

- 在 `HomePanel` 右下角、`BottomMenuPanel` 上方显示一个使用游戏原生 `GGraph` 播放的动态角色桌宠，优先尝试 Idle；缺少 Idle 动画时回退到游戏原生预览常用的 Walk 动画；如动态资源失败，显示角色的静态立绘。
- **右键桌宠**打开 FairyGUI 风格菜单，从角色资料中列出所有可预览角色（未拥有角色只做预览，不能投喂），并按背包列出可用皮肤，使用静态立绘作为选择缩略图。只切换桌宠预览，不更换账号装备皮肤。
- 角色或皮肤切换时播放入场（Show）动作；也可主动播放待机、走路、受伤、负面事件、技能、攻击、闪避、欢呼、进食等动作，动作结束后返回待机。不同角色动作资源可能不齐全。
- 从背包读取实际持有的礼物，**仅在角色已解锁且好感度未满时显示投喂选择**。每次投喂 1 件礼物，原生服务器接口确认成功后播放进食动画。特殊礼物沿用原版 5 级门槛。
- 保存角色/皮肤选择；离开主界面或卸载 MOD 时清理动态资源和菜单。

## 操作

鼠标**右键桌宠**：打开菜单；左键桌宠：欢呼动作。长列表有上一页与下一页。菜单可关闭。

## 配置

CesiumLoader 自动管理的 `config.json`：

| 设置 | 默认值 | 含义 |
|---|---|---|
| `companion.visible` | `true` | 是否在首页显示（关闭需重新进入首页） |
| `companion.heroId` | `0` | 保存的角色 ID，首次自动选一个已解锁角色 |
| `companion.skinId` | `0` | 保存的皮肤 ID，无效或未拥有时采用可用皮肤 |

## 构建

将 **CesiumLoader 3.8.10** SDK 与当前游戏匹配的引用放入 `refs/`：

- `CesiumLoader.SDK.dll`（使用 3.8.10）
- `AstralParty.Runtime.dll`（与当前游戏版本一致的**编译程序集**，只有反编译 `.cs` 文件还不够）
- `UnityEngine.CoreModule.dll`、`UnityEngine.InputLegacyModule.dll`
- `UniTask.dll`、`Google.Protobuf.Runtime.dll`
- 如运行时拆分了 FairyGUI，另放 `FairyGUI.dll`

在配备 .NET SDK 的 Windows 环境中执行 `dotnet build -c Release`。生成后把 `StarCompanion.dll`、`StarCompanion.json` 放进 CesiumLoader 的 MOD 目录，并由启动器管理启用。

> 此源码增量包不包含第三方 DLL、游戏完整源码和编译产物。这里无法执行带目标游戏 DLL 的实际编译或游戏内运行测试；使用前应自行编译并确认 API、UI 尺寸和资源可用性。特别是部分角色没有所有动作片段。
