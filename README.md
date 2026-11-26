# 星伴桌宠（StarCompanion）

**星伴桌宠** 是面向《吉星派对》的 CesiumLoader Mod，在游戏首页展示可交互的动态角色与怪物桌宠。项目面向 Unity IL2CPP / HybridCLR，使用 CesiumLoader SDK **4.1.4**。

## 功能

- 支持多个桌宠同时显示，每个桌宠独立保存角色、皮肤、位置、大小、朝向和语音设置。可自由拖动、缩放及切换朝向。
- 右键桌宠打开交互菜单，点击分类展开或收起。子窗口可通过右上角关闭按钮或点击空白处关闭。
- 角色列表支持默认、友情等级和 PVE 等级排序；角色和怪物可连续点击预览，确认后保存，取消时恢复原选择。皮肤列表支持横向滚动和查看图片。
- 怪物列表显示完整待机姿态，不使用未经处理的精灵碎片。提供高清静态图片缓存、按需冻结动画两种模式；使用相同动画资源的怪物在名称后标注 ID（括号），相同资源及截图参数共用静态缩略图，仍可分别选择和配置动作音效。
- 动作列表根据实际动画资源生成。单次动画播放完后保持末帧，等待相关语音/映射音效结束；循环动画在声音结束后完成当前一轮再回到待机。切换动作或角色时停止旧的主动播放声音。
- 仅登录后首次进入首页自动播放入场动画。正常返回首页、切换角色或皮肤、新增桌宠时使用待机状态。多桌宠普通自动入场语音避免重叠，原版配置的联动语音可选开启。手动选取入场动作不受这一限制。
- 投喂窗口复用原版礼物组件，展示库存、偏好、数量调整和好感经验预览；赠礼成功时刷新库存与经验并播放欢呼及对应语音。怪物不提供换肤或投喂。
- 支持按怪物、角色和皮肤 ID 设置动作音效。音效可来自游戏的 Wwise 事件配表，不限于角色语音；未配置时保留原来的动作声音逻辑。
- 动作名称跟随游戏语言；内嵌简体中文、繁体中文、日文、韩文 JSON 词条，英文和缺失词条直接显示原动画名称。

## 安装与编译

将编译后的 `StarCompanion.dll` 和 `StarCompanion.json` 安装到 CesiumLoader 的 `mods/StarCompanion` 目录，使用兼容 SDK 4.1.4 的 Loader。语言文件已内嵌 DLL，无需单独分发。自行编译时，请将 `StarCompanion.csproj` 中列出的引用放入 `refs/`，包括与游戏版本一致的运行时、Unity、Wwise、URP 和 SDK 程序集；然后使用 .NET SDK 执行 `dotnet build -c Release`。源码包不包含这些第三方 DLL。

## 配置

CesiumLoader 的 `config.json` 位于 Mod 安装目录。以下为相关配置项，编辑时保留原文件的其他设置。

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `companion.visible` | `true` | 是否显示桌宠 |
| `companion.voiceEnabled` | `true` | 全局动作语音及主动映射音效开关 |
| `companion.linkageVoiceEnabled` | `true` | 是否允许角色联动语音 |
| `companion.playLinkageOnHomeEnter` | `false` | 登录后首次首页是否播放联动语音 |
| `companion.heroSort` | `0` | 0 默认；1 友情等级；2 PVE 等级 |
| `companion.heroSortAscending` | `false` | 升序排列 |
| `companion.monsterPortraitMode` | `0` | 0 高清截图及磁盘缓存；1 按需冻结待机首帧 |
| `companion.exportMissingActionTranslations` | `false` | 开发用：打开动作列表时导出缺失的本地化键 |
| `companion.exportActionSoundCatalog` | `false` | 开发用：打开动作列表时导出游戏声音事件和 Bank 配表 |

怪物图片模式在关闭并重新打开怪物列表时切换：

- **模式 0（v0.1.31 方案）**：高清完整截图、透明留白裁剪、512 像素最长边、内存及磁盘缓存。首次生成较耗时，后续优先复用缓存，跨首页保留可复用资源。
- **模式 1（v0.1.32 方案）**：复用原版动画预览并冻结待机首帧，仅在可视范围及相邻区域加载，远离时释放。不进行截图、像素裁剪或磁盘写入。

### 动作音效映射

Mod 会在 `config.json` 同目录自动创建 `action_sounds.json`（默认 `{}`）。键使用怪物 ID 或角色/皮肤 ID，加上动作原名转换后的 snake_case。修改保存后，下次请求动作时重新读取，无需重新编译 DLL。

```json
{
  "Monster1050.attack": 12345,
  "Monster1050.cheer": { "eventId": 12346, "bankId": 678 },
  "Character1001.Skin2001.special_attack_02": { "eventName": "REPLACE_WITH_REAL_EVENT_NAME", "bankId": 678 }
}
```

**上面的 ID 和事件名仅为格式示例，不代表这些怪物/角色的真实声音。** `eventId` 填游戏 `Audio.Event` 配表的 ID，不是 Wwise 内部哈希；也可填写在配表中唯一匹配的事件名（字符串或 `eventName`）。可省略 `bankId`，但对应 SoundBank 必须已加载；指定 Bank 时使用 `Audio.Bank` 配表 ID。角色优先查皮肤专属，再查角色通用；怪物使用自己的 ID，即使与其他怪物共用同一张缩略图。未配置、无效或受游戏和谐模式限制的映射保留合法的原有声音逻辑。映射替代桌宠主动挑选的默认语音，尝试过滤可识别的同一 Wwise 事件，其他原版动画音效仍保留；不能保证拦截所有游戏内部或 SoundBank 内部的重复声音。

要查询真实 ID，打开 `companion.exportActionSoundCatalog`，再打开任意桌宠动作列表；Mod 会在配置文件旁生成 `action_sound_catalog.json`，包含 `events`（事件 ID → 名称）与 `banks`（Bank ID → 名称）。此目录只来自配表，不扫描声音文件，也不自动推断事件与 Bank 的对应关系。关闭导出选项即可停止生成。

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
