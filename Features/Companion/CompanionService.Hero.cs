#nullable enable
using System;
using System.Collections.Generic;
using GameLogic;
using Tools;
using UI;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private void PopulateInitialHero() {
            try {
                List<HeroCardData> heroes = AvailableHeroes();
                if (heroes.Count == 0) return;
                HeroCardData? chosen = heroes.Find(h => h.HeroId == _savedHeroId)
                    ?? heroes.Find(h => h.IsHas) ?? heroes[0];
                SelectHero(chosen, fromUser: false);
            } catch (Exception ex) { Tip("暂时无法加载角色：" + ex.Message); }
        }

        private List<HeroCardData> AvailableHeroes() {
            var results = new List<HeroCardData>();
            GameLogicManager game = GameLogicManager.inst;
            if (game == null || !game.initialize || game.heroCard == null) return results;
            List<HeroCardData>? all = game.heroCard.GetHeroCards(true);
            if (all == null) return results;
            foreach (HeroCardData hero in all) {
                if (hero != null && hero.InfoConfig != null && hero.standingPainting != null)
                    results.Add(hero);
            }
            results.Sort((a, b) => a.HeroId.CompareTo(b.HeroId));
            return results;
        }

        private List<SkinStandingPaintingConfigureItem> AvailableSkins(HeroCardData hero) {
            var results = new List<SkinStandingPaintingConfigureItem>();
            GameLogicManager game = GameLogicManager.inst;
            int standingPaintingId = CharacterHandle.GetCharacterStandingPainting(hero.HeroId);
            List<SkinStandingPaintingConfigureItem>? configs =
                game.heroCard.GetStandingPaintingsById(standingPaintingId);
            if (configs != null) {
                foreach (SkinStandingPaintingConfigureItem skin in configs) {
                    if (skin != null && (skin.IsDefault || game.bag.ExistItem(skin.ItemID))) results.Add(skin);
                }
            }
            if (results.Count == 0 && hero.standingPainting != null) results.Add(hero.standingPainting);
            return results;
        }

        private void SelectHero(HeroCardData hero, bool fromUser) {
            ResetVoiceForSelection();
            _hero = hero;
            _savedHeroId = hero.HeroId;
            List<SkinStandingPaintingConfigureItem> skins = AvailableSkins(hero);
            SkinStandingPaintingConfigureItem? selected = skins.Find(s => s.ItemID == _savedSkinId)
                ?? skins.Find(s => s.ItemID == hero.UseDressId)
                ?? (skins.Count > 0 ? skins[0] : hero.standingPainting);
            _skin = selected;
            _savedSkinId = selected?.ItemID ?? 0;
            SaveSelection();
            RenderSelectedHero();
            // 首次进入首页与手动换角均视为入场，播放一次对应动作及随机入场语音。
            RequestAnimation("Show", 1.6f);
        }

        private void SelectSkin(SkinStandingPaintingConfigureItem skin) {
            if (_hero == null) return;
            // 只改变桌宠预览，不暗中替玩家更换账号装备的皮肤。
            if (!AvailableSkins(_hero).Exists(s => s.ItemID == skin.ItemID)) {
                Tip("还没有获得这套皮肤。");
                return;
            }
            ResetVoiceForSelection();
            _skin = skin;
            _savedSkinId = skin.ItemID;
            SaveSelection();
            RenderSelectedHero();
            RequestAnimation("Show", 1.6f);
        }

        private void RenderSelectedHero() {
            if (_hero == null || _skin == null) return;
            if (_fallbackImage != null && !_fallbackImage.isDisposed) {
                string still = _skin.GetCharacterLevelUp();
                _fallbackImage.url = !string.IsNullOrEmpty(still) ? still : _skin.GetCharacterReady();
                _fallbackImage.visible = true;
            }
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

        private static string HeroName(HeroCardData hero) =>
            hero.InfoConfig.NameID.GetLocal(UIStringType.Character);

        private static string SkinName(SkinStandingPaintingConfigureItem skin) {
            try {
                ItemInfoConfigure? info = skin.ItemID.GetItemInfoConfigure();
                return info != null ? info.NameID.GetLocal(UIStringType.Item) : "默认外观";
            } catch (Exception) { return "外观 " + skin.ItemID; }
        }
    }
}
