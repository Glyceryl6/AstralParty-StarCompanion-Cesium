# 星伴桌宠 StarCompanion v0.1.6

适用：游戏《吉星派对》（Astral Party），Unity IL2CPP + HybridCLR，目标 CesiumLoader SDK **3.8.10**。本次源码增量仅用于从 **v0.1.5** 更新到 **v0.1.6**；不包含游戏资源、引用 DLL 或编译好的 Mod DLL。

## 本版更新

- **角色、礼物贴图**：使用游戏原生 `UI.TextureLoader` 加载外部贴图，避免直接创建普通 `GLoader` 导致没有图片。角色和皮肤的静态图优先取 `SkinStandingPaintingConfigureItem.GetCharacterLevelUp()`（通常是 `UT_Hero_LevelUp_` 资源），缺少该项时才回退其他原生资源；礼物来自 `ItemInfoConfigure.ShowIcon`。实际文件是否存在仍由游戏资源包决定。
- **四列角色选择**：角色列表固定为横向四列，右侧纵向滚动条可拖动，支持滚轮。提供“默认、友情等级、PVE 等级”三种排序和升/降序，调用 `HeroCardLogic` 与原版角色面板相同的比较函数（`CompareTo`、`CompareToLVAndExp`、`CompareToPve`）。角色列表排序分别存储在 `companion.heroSort` 和 `companion.heroSortAscending`。
- **完整皮肤列表**：读取角色对应 `StaticConfigure.Skin.StandingPaintingDict` 的全部皮肤配置，不再仅列出拥有的皮肤。已拥有的排在前面；未获得的明确标记“未拥有·仅预览”，本地预览不会装备皮肤、购买物品或发出请求。资源确实缺失时仍无法显示。
- **礼物选择与确认**：鼠标经过“投喂礼物”时不提示；好感等级达到上限或角色未解锁时入口置灰。点击礼物只选择，底部显示名称、是否角色偏好、库存、好感等级、当前经验、预计经验、可投喂上限；可以使用“最少 / − / + / 最多”调节数量，再点击“确认赠送”才发送。特殊礼物保留额外的游戏原生确认框。服务端返回成功后才播放进食动画。经验预览上限按原版的当前等级计算，不预估突破后的数值。
- **动作菜单悬停高亮**：鼠标移至动作及其他自绘按钮时显示高亮，移出恢复。连续播放动作无需重复打开菜单。
- **多个角色同时显示**：右键菜单提供“增加一位桌宠”和“移除最后一位桌宠”；额外桌宠的菜单还可直接“移除当前桌宠”。最多同时显示 **4** 个，每个具有独立角色、皮肤、动画、拖动与位置记忆。新增桌宠首次优先选不同的已拥有角色。多个动画会增加游戏的资源开销。
- **动作语音匹配**：只为原生配置有明确对应语音的入场、走路、攻击、技能和欢呼尝试播放语音。受伤、闪避、死亡、进食等没有专属映射时不再强行替换成通用事件、商店或防御语音。动作无法启动时不会播放附加语音。角色切换或关闭语音时停止桌宠自己播放的语音；原生动画自带的音效仍按既有过滤逻辑处理。
- **清理日志**：移除右键点击与菜单创建的调试信息，错误日志仍用于定位资源加载异常。

## 操作

在 HomePanel 的装扮按钮左侧找到桌宠。按住角色左键拖动，松开后保存位置；单击播放欢呼。右键角色打开菜单，鼠标移入分类或点击分类可展示子菜单；点击菜单外的空白处可关闭。角色列表为四列纵向滚动，皮肤和礼物列表仍是可横向滚动的图片列表。

在礼物列表中，先点击一件礼物，再调整数量、查看角色偏好和预计好感经验，最后点击“确认赠送”。**任何礼物卡片的单击行为都不会直接扣除礼物**。好感度已满或未拥有的角色不能投喂。

需要多角色时，右键任意桌宠，点击“增加一位桌宠”。之后分别右键每个角色，可独立设置各自角色、皮肤和动作及位置；移除额外桌宠时保留剩余角色的设置。

## 配置文件

路径：`AstralParty_ModLoader/mods/StarCompanion/config.json`。这是运行配置；`StarCompanion.json` 是 Mod 元数据，不是运行配置。

| 配置项 | 默认值 | 作用 |
|---|---|---|
| `companion.visible` | `true` | 首页桌宠总开关 |
| `companion.voiceEnabled` | `true` | 是否播放桌宠动作语音；`false` 时仍尝试过滤本次动作中的原生音效 |
| `companion.count` | `1` | 同时显示桌宠数量，1–4 |
| `companion.heroSort` | `0` | 角色排序：0 默认、1 友情等级、2 PVE 等级 |
| `companion.heroSortAscending` | `true` | 角色列表是否升序 |
| `companion.heroId`、`companion.skinId` | `0` | 第一位桌宠选择 |
| `companion.positionX/Y`、`companion.positionVisualX/Y` | `-1` | 第一位桌宠位置（`-1` = 默认） |
| `companion.slot1.heroId`、`companion.slot1.skinId` | `0` | 第二位桌宠角色及皮肤 |
| `companion.slot1.positionX/Y`、`companion.slot1.positionVisualX/Y` | `-1` | 第二位桌宠的位置 |
| `companion.slot2.*`、`companion.slot3.*` | 与 `slot1` 相同 | 第三、四位桌宠的独立设置 |

配置保存和热重载继续使用 CesiumLoader 的 ModConfig。`companion.count` 与 `companion.voiceEnabled` 可在运行时调整；修改角色选择和位置请优先使用右键菜单。

## 编译

`StarCompanion.csproj` 目标 `netstandard2.0`，引用 SDK 3.8.10 和与游戏版本相同的 `AstralParty.Runtime.dll`、FairyGUI、UniTask、Unity 引用、Google.Protobuf 等 DLL（见项目中的 `refs/` 引用配置）。准备齐全后在 Windows 开发机运行：

```sh
dotnet build StarCompanion.csproj -c Release
```

源码增量包只包含本次新增/修改的文件；如从 v0.1.5 升级，先保留原项目未修改文件，再覆盖本增量文件。

## 验证边界

可根据用户提供的热更新反编译源码检查接口、配置和流程，但当前环境缺少目标游戏的运行资源、完整编译引用 DLL 与 .NET 编译器，**本次没有完成真实编译或游戏内测试**。角色/皮肤图像需要资源包中存在；游戏更新后某些配置项和角色动画也可能不同。多角色同屏主要涉及多个动画实例，建议先在实际游戏中试 2 个角色，再增加到 3–4 个并观察资源占用、音效与菜单遮挡。
