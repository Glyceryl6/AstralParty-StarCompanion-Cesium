# 星伴桌宠（StarCompanion）

**星伴桌宠** 是面向《吉星派对》的 CesiumLoader Mod，在游戏首页展示可交互的动态角色与怪物桌宠。项目面向 Unity IL2CPP / HybridCLR，使用 CesiumLoader SDK **4.1.4**。

## 功能

- 支持多个桌宠同时显示，每个桌宠独立保存角色、皮肤、位置、大小、朝向和语音设置。可自由拖动、缩放及切换朝向。
- 右键桌宠打开交互菜单，点击分类展开或收起。子窗口可通过右上角关闭按钮或点击空白处关闭。
- 角色列表支持默认、友情等级和 PVE 等级排序；角色和怪物可连续点击预览，确认后保存，取消时恢复原选择。皮肤列表支持横向滚动和查看图片。
- 怪物列表显示完整待机姿态，不使用未经处理的精灵碎片。提供高清静态图片缓存、按需冻结动画两种模式；使用相同动画资源的怪物在名称后标注 ID（括号），相同资源及截图参数共用静态缩略图，仍可分别选择。
- 动作列表根据实际动画资源生成。单次动画播放完后保持末帧，等待相关语音及主动播放的音效结束；循环动画在声音结束后完成当前一轮再回到待机。切换动作或角色时停止旧的主动播放声音。
- 仅登录后首次进入首页自动播放入场动画。正常返回首页、切换角色或皮肤、新增桌宠时使用待机状态。多桌宠普通自动入场语音避免重叠，原版配置的联动语音可选开启。手动选取入场动作不受这一限制。
- 投喂窗口复用原版礼物组件，展示库存、偏好、数量调整和好感经验预览；赠礼成功时刷新库存与经验并播放欢呼及对应语音。怪物不提供换肤或投喂。
- 支持裁判艾米（Referee Amy，1061）的专属动作语音和技能音效。同一动作有多条可用台词时随机播放一条；技能音效独立播放。
- 角色的攻击准备、防御准备及对应战斗动作支持播放原版语音。
- 支持预览动作并导出为无声 GIF 图片。
- 动作名称跟随游戏语言；内嵌简体中文、繁体中文、日文、韩文 JSON 词条，英文和缺失词条直接显示原动画名称。

## 安装与编译

将编译后的 `StarCompanion.dll` 和 `StarCompanion.json` 安装到 CesiumLoader 的 `mods/StarCompanion` 目录，使用兼容 SDK 4.1.4 的 Loader。语言文件已内嵌 DLL，无需单独分发。自行编译时，请将 `StarCompanion.csproj` 中列出的引用放入 `refs/`，包括与游戏版本一致的运行时、Unity、Wwise、URP 和 SDK 程序集；然后使用 .NET SDK 执行 `dotnet build -c Release`。源码包不包含这些第三方 DLL。

## 配置

CesiumLoader 的 `config.json` 位于 Mod 安装目录。以下为相关配置项，编辑时保留原文件的其他设置。

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `companion.visible` | `true` | 是否显示桌宠 |
| `companion.voiceEnabled` | `true` | 全局动作语音及音效开关 |
| `companion.logActionVoiceIds` | `true` | 测试用：记录动作语音 ID、名称及候选（可关闭） |
| `companion.linkageVoiceEnabled` | `true` | 是否允许角色联动语音 |
| `companion.playLinkageOnHomeEnter` | `false` | 登录后首次首页是否播放联动语音 |
| `companion.heroSort` | `0` | 0 默认；1 友情等级；2 PVE 等级 |
| `companion.heroSortAscending` | `false` | 升序排列 |
| `companion.monsterPortraitMode` | `0` | 0 高清截图及磁盘缓存；1 按需冻结待机首帧 |
| `companion.exportMissingActionTranslations` | `false` | 开发用：打开动作列表时导出缺失的本地化键 |

怪物图片模式在关闭并重新打开怪物列表时切换：

- **模式 0（v0.1.31 方案）**：高清完整截图、透明留白裁剪、512 像素最长边、内存及磁盘缓存。首次生成较耗时，后续优先复用缓存，跨首页保留可复用资源。
- **模式 1（v0.1.32 方案）**：复用原版动画预览并冻结待机首帧，仅在可视范围及相邻区域加载，远离时释放。不进行截图、像素裁剪或磁盘写入。

### 裁判艾米的动作声音

选中裁判艾米桌宠后，在普通动作菜单选择解说、红牌、黄牌等动作时，会自动尝试播放游戏提供的对应语音与技能音效。若有多条可用台词，每次随机选择一条。声音仍受全局和独立桌宠的语音开关控制；切换动作、角色或离开首页时停止本次主动播放的声音。首次播放可能需要加载音频资源；缺少资源或无法匹配时保留原来的动作。GIF 预览与导出保持原有静音处理。

裁判的语音名单保存在桌宠数据目录（`companions.xml` 同级）的 `referee_voices.json`。首次播放能匹配到语音的动作时自动生成该动作的候选名单；不同动作的名单独立保存。试听后可以删除不符合当前动作的语音 ID，后续只从保留的有效名单中随机播放一条。文件在下次开始动作时重新读取，不需要重启游戏；修改后的已有名单不会自动被覆盖。删除某个动作键可重新生成候选；空数组表示不主动播放该动作的名单语音，技能音效和未分类原生声音不受此设置影响。

开发测试时可以在控制台搜索“裁判音频候选”“裁判本次选中语音”“裁判语音已提交”，获取实际动作键及配置 ID。若运行时提供音频素材回调，还会显示“裁判实际音频素材”。名单中的数字必须是日志中的配置 ID，不是 Wwise EventID、AudioNodeID、MediaID 或 PlayingID。一个 Wwise 事件可能内部随机播放多条素材，此时名单只能控制事件，不能保证选中内部某一句。初始名单由游戏配表生成，实际台词适配仍以试听为准。

旧的通用 `action_sounds.json` 不会重新启用；该文件可自行删除。

### 动作本地化

`Localization/lang/` 中的 UTF-8 JSON 使用 Minecraft 风格的扁平键值对象，编译时嵌入 DLL。示例：

```json
{
  "animation.starcompanion.cheer": "欢呼",
  "animation.starcompanion.Character1001.special_action": "角色专属动作",
  "animation.starcompanion.Character1001.Skin2001.special_attack_02": "皮肤专属动作",
  "animation.starcompanion.Monster1050.special_action": "怪物专属动作"
}
```

专属示例的 ID 和动作仅用于说明格式。皮肤专属优先于角色/怪物专属，再回退至通用键；通用动作不必重复编写 ID。动作名称规范为小写加下划线，例如 `FightHit01` → `fight_hit_01`。`Character`、`Skin`、`Monster` 前缀大小写保持不变。英文直接显示动画原名，不再维护英文词条文件，也不使用硬编码翻译。打开缺失翻译导出开关后，可在桌宠数据目录的 `ActionLocalization/missing_<语言>.json` 中收集真实动作键，复制到源码语言文件并翻译后重新编译。

## 数据与缓存

桌宠独立配置 `companions.xml` 保存于游戏持久数据目录 `StarCompanion/` 中；怪物截图缓存位于同级 `MonsterPortraitCache/v5/`。Windows 国服通常位于 `%USERPROFILE%\AppData\LocalLow\feimo\AstralParty_CN\StarCompanion\`。

静态模式按实际资源标签、游戏资源版本、平台、和谐设置和截图比例共享缓存；旧版按怪物 ID 保存的有效 v5 图片会尝试无损迁移。不会自动删除旧缓存文件，若希望彻底清除旧重复文件，可退出游戏后手动删除 `MonsterPortraitCache/v5`，下次重新生成。不删除 `companions.xml`。冻结动画模式不使用磁盘截图，同一模型实例不能同时挂在多个卡片上，因此多个可见卡片仍可能各持一个动画对象。
