#nullable enable
using System;
using System.Collections.Generic;
using GameLogic;
using Tools;
using UI;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private MonsterInfoConfigure? _monster;
        private string _savedKind = "hero";
        private int _savedMonsterId;
        private bool IsMonster => _monster != null;

        private string CurrentSubjectName() => _monster != null ? MonsterName(_monster) :
            (_hero != null ? HeroDisplayName(_hero) : "桌宠");

        private static string MonsterName(MonsterInfoConfigure monster) {
            try { return monster.NameID.GetLocal(UIStringType.Character); }
            catch (Exception) { return "怪物 " + monster.Id; }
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
                var cards = GameLogicManager.inst?.heroCard;
                if (cards != null) {
                    SkinStandingPaintingConfigureItem? configured =
                        cards.GetConfigStandingPainting(0, 0, monster.StandingPainting);
                    if (configured != null) return configured;
                }
                if (StaticConfigure.Skin?.StandingPaintingDict != null &&
                    StaticConfigure.Skin.StandingPaintingDict.TryGetValue(monster.StandingPainting,
                        out var group) && group.SkinStandingPaintingConfigureItems.Count > 0)
                    return group.SkinStandingPaintingConfigureItems[0];
            } catch (Exception) { /* 未装载的怪物留给下一次 UI 初始化。 */ }
            return null;
        }

        /// <summary>
        /// 怪物的 CharacterMap 是地图/图鉴使用的像素头像，不适合桌宠选择卡片。
        /// 优先查找配置里真实存在的 UT_Monster_Bust_ 资源，不盲猜文件后缀。
        /// </summary>
        private static string MonsterBustPortrait(MonsterInfoConfigure monster,
            SkinStandingPaintingConfigureItem skin) {
            try {
                var busts = skin.GetBust();
                string firstBust = "";
                if (busts != null) {
                    foreach (string resource in busts) {
                        if (string.IsNullOrEmpty(resource)) continue;
                        if (resource.IndexOf("UT_Monster_Bust_",
                            StringComparison.OrdinalIgnoreCase) >= 0) return resource;
                        if (firstBust.Length == 0) firstBust = resource;
                    }
                }
                string levelUp = skin.GetCharacterLevelUp();
                if (!string.IsNullOrEmpty(levelUp) && levelUp.IndexOf(
                    "UT_Monster_Bust_", StringComparison.OrdinalIgnoreCase) >= 0)
                    return levelUp;
                // GetBust() 的其它条目仍是配置中的大型立绘，而非像素 CharacterMap。
                return firstBust;
            } catch (Exception) { return ""; }
        }

        private bool PopulateInitialMonster() {
            if (_savedKind != "monster") return false;
            List<MonsterInfoConfigure> monsters = AvailableMonsters();
            if (monsters.Count == 0) return false;
            MonsterInfoConfigure chosen = monsters.Find(m => m.Id == _savedMonsterId) ?? monsters[0];
            SelectMonster(chosen, false);
            return true;
        }

        private void SelectMonster(MonsterInfoConfigure monster, bool fromUser) {
            SkinStandingPaintingConfigureItem? skin = MonsterSkin(monster);
            if (skin == null) return;
            if (fromUser) OnHomeRosterChanged();
            ResetVoiceForSelection();
            _hero = null;
            _monster = monster;
            _skin = skin;
            _savedKind = "monster";
            _savedMonsterId = monster.Id;
            _savedSkinId = 0;
            SaveSelection();
            RefreshRootMenuTitle();
            RenderSelectedHero();
            RequestAnimation("Show", 1.6f, automaticEntrance: !fromUser);
        }

        private void ShowMonsterMenu(FairyGUI.GObject anchor) {
            if (_submenuKind == "monster" && _submenu?.parent != null) return;
            var choices = new List<MenuChoice>();
            foreach (MonsterInfoConfigure monster in AvailableMonsters()) {
                MonsterInfoConfigure selected = monster;
                SkinStandingPaintingConfigureItem? skin = MonsterSkin(monster);
                if (skin == null) continue;
                string portrait = MonsterBustPortrait(monster, skin);
                choices.Add(Choice(MonsterName(monster), portrait,
                    () => { SelectMonster(selected, true); UpdateCardSelection(selected.Id); },
                    monster.Id, IsMonster && monster.Id == _savedMonsterId));
            }
            ShowHeroGridMenu(anchor, choices, true);
        }
    }
}
