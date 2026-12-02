#nullable enable
using System;
using System.Collections.Generic;
using GameLogic;
using Tools;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private MonsterInfoConfigure? _monster;
        private string _savedKind = "hero";
        private int _savedMonsterId;
        private bool IsMonster => _monster != null;

        private string CurrentSubjectName() => _monster != null ? MonsterName(_monster) :
            (_hero != null ? HeroDisplayName(_hero) : "桌宠");

        private static string MonsterResourceLabel(MonsterInfoConfigure monster) {
            try {
                SkinStandingPaintingConfigureItem? skin = MonsterSkin(monster);
                return skin == null ? "" : MonsterPortraitCache.ResourceLabel(skin);
            } catch (Exception) { return ""; }
        }

        private static string MonsterName(MonsterInfoConfigure monster, bool shared) {
            string name = CompanionMonsterNames.Resolve(monster);
            return shared ? name + " (" + monster.Id + ")" : name;
        }

        private string MonsterName(MonsterInfoConfigure monster) {
            string label = MonsterResourceLabel(monster);
            bool shared = label.Length > 0 && AvailableMonsters().Exists(other => other.Id != monster.Id &&
                string.Equals(MonsterResourceLabel(other), label, StringComparison.Ordinal));
            return MonsterName(monster, shared);
        }

        private List<MonsterInfoConfigure> AvailableMonsters() {
            var monsters = new List<MonsterInfoConfigure>();
            if (StaticConfigure.Monster?.InfoDict == null) return monsters;
            foreach (KeyValuePair<int, MonsterInfoConfigure> entry in StaticConfigure.Monster.InfoDict) {
                MonsterInfoConfigure monster = entry.Value;
                if (monster != null && monster.StandingPainting != 0 &&
                    MonsterSkin(monster) != null) monsters.Add(monster);
            }
            monsters.Sort((a, b) => {
                int result = a.OrderWeight.CompareTo(b.OrderWeight);
                return result != 0 ? result : a.Id.CompareTo(b.Id);
            });
            return monsters;
        }

        private static SkinStandingPaintingConfigureItem? MonsterSkin(MonsterInfoConfigure monster) {
            try {
                // 与 InternalAssetManager.PreLoadMonsterAsset 相同的怪物立绘选择方式。
                var cards = GameLogicManager.hasInstance ? GameLogicManager.inst.heroCard : null;
                if (cards != null) {
                    SkinStandingPaintingConfigureItem? configured =
                        cards.GetConfigStandingPainting(0, 0, monster.StandingPainting);
                    if (configured != null) return configured;
                }
                if (StaticConfigure.Skin?.StandingPaintingDict != null &&
                    StaticConfigure.Skin.StandingPaintingDict.TryGetValue(monster.StandingPainting,
                        out var group) && group.SkinStandingPaintingConfigureItems.Count > 0)
                {
                    foreach (var item in group.SkinStandingPaintingConfigureItems)
                        if (item.IsDefault) return item;
                    return group.SkinStandingPaintingConfigureItems[0];
                }
            } catch (Exception) { /* 未装载的怪物留给下一次 UI 初始化。 */ }
            return null;
        }

        /// <summary>
        /// 地图像素头像 CharacterMap 和一般高清整身图都不是战斗 Bust。
        /// 只选资源配置中明确的 UT_Monster_Bust_（或相同 Bust 命名）素材，
        /// 不再把 GetBust()[0] 的任意全身大图当成战斗半身像。
        /// 资源未配置时留空，由选择列表显示名称，不凭怪物 ID 拼接猜测路径。
        /// </summary>
        private static string MonsterBustPortrait(MonsterInfoConfigure monster,
            SkinStandingPaintingConfigureItem skin) {
            try {
                var busts = skin.GetBust();
                if (busts != null) {
                    foreach (string resource in busts) {
                        if (IsMonsterBustName(resource)) return resource;
                    }
                }
                // 角色升级立绘属于另一种资源，不作为怪物战斗 Bust 回退。
            } catch (Exception) { /* 单个怪物缺少战斗资源不影响其它怪物。 */ }
            return "";
        }

        private static bool IsMonsterBustName(string? resource) {
            if (string.IsNullOrEmpty(resource)) return false;
            int start = resource.LastIndexOf('/') + 1;
            string file = resource.Substring(start);
            return file.StartsWith("UT_Monster_Bust_", StringComparison.OrdinalIgnoreCase) ||
                file.StartsWith("Monster_Bust_", StringComparison.OrdinalIgnoreCase);
        }

        private bool PopulateInitialMonster() {
            if (_savedKind != "monster") return false;
            List<MonsterInfoConfigure> monsters = AvailableMonsters();
            if (monsters.Count == 0) return false;
            MonsterInfoConfigure? chosen = monsters.Find(m => m.Id == _savedMonsterId && !SubjectInUse("monster", m.Id))
                ?? monsters.Find(m => !SubjectInUse("monster", m.Id));
            if (chosen == null) return false;
            SelectMonster(chosen, false);
            return true;
        }

        private void SelectMonster(MonsterInfoConfigure monster, bool fromUser, bool preview = false) {
            if (SubjectInUse("monster", monster.Id)) { if (fromUser) Tip("该怪物已在场。"); return; }
            SkinStandingPaintingConfigureItem? skin = MonsterSkin(monster);
            if (skin == null) return;
            if (fromUser && !preview) OnHomeRosterChanged();
            ResetVoiceForSelection();
            _hero = null;
            _monster = monster;
            _skin = skin;
            _savedKind = "monster";
            _savedMonsterId = monster.Id;
            _savedSkinId = 0;
            if (!preview) SaveSelection();
            RefreshRootMenuTitle();
            RenderSelectedHero();
            if (fromUser && !preview) RequestSubjectMenuRefresh();
            // 登录首次恢复或新桌宠才入场；换角和预览保持待机。
            if (!preview && !fromUser) TryPlayLoginEntrance();
        }

        private void ShowMonsterMenu(FairyGUI.GObject anchor) {
            if (_submenuKind == "monster" && _submenu?.parent != null) return;
            var choices = new List<MenuChoice>();
            List<MonsterInfoConfigure> monsters = AvailableMonsters();
            var labels = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (MonsterInfoConfigure monster in monsters) {
                string label = MonsterResourceLabel(monster);
                if (label.Length == 0) continue;
                labels.TryGetValue(label, out int count);
                labels[label] = count + 1;
            }
            foreach (MonsterInfoConfigure monster in monsters) {
                MonsterInfoConfigure selected = monster;
                SkinStandingPaintingConfigureItem? skin = MonsterSkin(monster);
                if (skin == null) continue;
                // Bust 是战斗受击界面裁剪图，不能冒充完整的怪物缩略图。
                // 图片区域将在角色资源就绪后从待机 AnimationClip 采样一帧。
                string label = MonsterResourceLabel(monster);
                bool shared = labels.TryGetValue(label, out int count) && count > 1;
                MenuChoice choice = Choice(MonsterName(monster, shared), null,
                    () => PreviewMonsterChoice(selected),
                    monster.Id, IsMonster && monster.Id == _savedMonsterId);
                choice.MonsterSkin = skin;
                choices.Add(choice);
            }
            ShowHeroGridMenu(anchor, choices, true);
        }
    }
}
