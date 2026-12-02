#nullable enable
using System;
using System.Collections.Generic;
using GameLogic;
using Tools;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private void PopulateInitialHero() {
            try {
                if (PopulateInitialMonster()) return;
                List<HeroCardData> heroes = AvailableHeroes();
                if (heroes.Count == 0) return;
                HeroCardData? chosen = heroes.Find(h => h.HeroId == _savedHeroId && !SubjectInUse("hero", h.HeroId))
                    ?? heroes.Find(h => h.IsHas && !SubjectInUse("hero", h.HeroId))
                    ?? heroes.Find(h => !SubjectInUse("hero", h.HeroId));
                if (chosen != null) SelectHero(chosen, fromUser: false);
                else {
                    var monster = AvailableMonsters().Find(m => !SubjectInUse("monster", m.Id));
                    if (monster != null) SelectMonster(monster, fromUser: false);
                }
            } catch (Exception ex) { Tip("暂时无法加载角色：" + ex.Message); }
        }

        private List<HeroCardData> AvailableHeroes() {
            var results = new List<HeroCardData>();
            GameLogicManager game = GameLogicManager.inst;
            if (game == null || !game.initialize || game.heroCard == null) return results;
            // false：读取完整角色卡数据，不按当前活动的 IsVailItem 状态隐藏。
            // 只用于桌宠的本地预览，不改变账号拥有状态或对局选人规则。
            List<HeroCardData>? all = game.heroCard.GetHeroCards(false);
            if (all == null) return results;
            foreach (HeroCardData hero in all) {
                if (hero != null && hero.InfoConfig != null && hero.standingPainting != null)
                    results.Add(hero);
            }
            results.Sort((a, b) => a.HeroId.CompareTo(b.HeroId));
            return results;
        }

        private List<SkinStandingPaintingConfigureItem> AvailableSkins(HeroCardData hero) {
            // 原 GetStandingPaintingsById() 过滤掉部分活动/未拥有皮肤；这里只列配置，
            // 选中皮肤不修改账号装备。完整列表包含未获得皮肤，方便预览。
            var results = new List<SkinStandingPaintingConfigureItem>();
            int standingId = CharacterHandle.GetCharacterStandingPainting(hero.HeroId);
            if (StaticConfigure.Skin?.StandingPaintingDict != null &&
                StaticConfigure.Skin.StandingPaintingDict.TryGetValue(standingId, out var group)) {
                foreach (SkinStandingPaintingConfigureItem skin in group.SkinStandingPaintingConfigureItems) {
                    if (skin != null) results.Add(skin);
                }
            }
            if (results.Count == 0 && hero.standingPainting != null)
                results.Add(hero.standingPainting);
            results.Sort((a, b) => {
                bool aOwned = SkinOwned(a), bOwned = SkinOwned(b);
                if (aOwned != bOwned) return aOwned ? -1 : 1;
                if (a.IsDefault != b.IsDefault) return a.IsDefault ? -1 : 1;
                return a.ItemID.CompareTo(b.ItemID);
            });
            return results;
        }

        private static bool SkinOwned(SkinStandingPaintingConfigureItem skin) {
            try {
                return skin.IsDefault || GameLogicManager.inst.bag.ExistItem(skin.ItemID);
            } catch (Exception) { return skin.IsDefault; }
        }

        private void SelectHero(HeroCardData hero, bool fromUser, bool preview = false) {
            if (SubjectInUse("hero", hero.HeroId)) { if (fromUser) Tip("该角色已在场。"); return; }
            if (fromUser && !preview) OnHomeRosterChanged();
            ResetVoiceForSelection();
            _hero = hero;
            _monster = null;
            _savedKind = "hero";
            _savedHeroId = hero.HeroId;
            List<SkinStandingPaintingConfigureItem> skins = AvailableSkins(hero);
            SkinStandingPaintingConfigureItem? selected = skins.Find(s => s.ItemID == _savedSkinId)
                ?? skins.Find(s => s.ItemID == hero.UseDressId)
                ?? (skins.Count > 0 ? skins[0] : hero.standingPainting);
            _skin = selected;
            _savedSkinId = selected?.ItemID ?? 0;
            if (!preview) SaveSelection();
            RefreshRootMenuTitle();
            RenderSelectedHero();
            if (fromUser && !preview) RequestSubjectMenuRefresh();
            // 登录首次恢复或新桌宠才入场；换角和预览保持待机。
            if (!preview && !fromUser) TryPlayLoginEntrance();
        }

        private void SelectSkin(SkinStandingPaintingConfigureItem skin) {
            if (_hero == null) return;
            // 未拥有的皮肤允许本地预览；不会触发任何购买、装备或服务端请求。
            if (!AvailableSkins(_hero).Exists(s => s.ItemID == skin.ItemID)) return;
            OnHomeRosterChanged();
            ResetVoiceForSelection();
            _skin = skin;
            _savedSkinId = skin.ItemID;
            SaveSelection();
            RenderSelectedHero();
        }

        private void RenderSelectedHero() {
            if ((_hero == null && _monster == null) || _skin == null) return;
            if (_fallbackImage != null && !_fallbackImage.isDisposed) {
                string portrait;
                if (_monster != null) {
                    portrait = MonsterBustPortrait(_monster, _skin);
                } else {
                    string still = _skin.GetCharacterLevelUp();
                    portrait = !string.IsNullOrEmpty(still) ? still : _skin.GetCharacterReady();
                }
                _fallbackImage.url = portrait;
                // 角色/皮肤切换期间不显示升级静态立绘；只在动画加载失败后兜底。
                _fallbackImage.visible = false;
            }
            // 切换体型不同的角色后，恢复的应是可见边界对应的相同位置。
            if (_savedVisualX >= 0 && _savedVisualY >= 0)
                _visualPositionRestored = false;
            InvalidateAnimation();
        }

        private static string PortraitForHero(SkinStandingPaintingConfigureItem skin) {
            string levelUp = skin.GetCharacterLevelUp();
            if (!string.IsNullOrEmpty(levelUp)) return levelUp;
            string photo = skin.GetCharacterPhoto();
            return !string.IsNullOrEmpty(photo) ? photo : skin.GetCharacterThin();
        }

        private static string PortraitForSkin(SkinStandingPaintingConfigureItem skin) {
            string levelUp = skin.GetCharacterLevelUp();
            if (!string.IsNullOrEmpty(levelUp)) return levelUp;
            string ready = skin.GetCharacterReady();
            return !string.IsNullOrEmpty(ready) ? ready : skin.GetCharacterPhoto();
        }

        private static string HeroDisplayName(HeroCardData hero) =>
            hero.InfoConfig.NameID.GetLocal(UIStringType.Character);

        private static string HeroName(HeroCardData hero) =>
            hero.InfoConfig.NickID.GetLocal(UIStringType.Character) + "（" +
            HeroDisplayName(hero) + "）";

        private static string SkinName(SkinStandingPaintingConfigureItem skin) {
            try {
                ItemInfoConfigure? info = skin.ItemID.GetItemInfoConfigure();
                return info != null ? info.NameID.GetLocal(UIStringType.Item) : "默认外观";
            } catch (Exception) { return "外观 " + skin.ItemID; }
        }
    }
}
