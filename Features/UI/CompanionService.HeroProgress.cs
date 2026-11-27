#nullable enable
using System;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 与 HeroPanel 的等级配表一致，不将 Lv.5 误认为最终等级。
        private const int FriendshipDeepeningLevel = 5;

        private static int MaxFriendshipLevel() {
            int max = -1;
            var levels = StaticConfigure.Favor?.Levels;
            if (levels != null) foreach (var level in levels) max = Math.Max(max, level.Id);
            return max;
        }

        private static FavorLevelConfigure? FriendshipLevel(HeroCardData hero) {
            var dict = StaticConfigure.Favor?.LevelDict;
            return dict != null && dict.TryGetValue(hero.LV, out var level) ? level : null;
        }

        private static HeroCardData? LatestHero(HeroCardData? hero) {
            if (hero == null) return null;
            try { return GameLogicManager.inst.heroCard.GetCardData(hero.HeroId) ?? hero; }
            catch (Exception) { return hero; }
        }

        private void AddHeroProgressDecoration(GComponent card, HeroCardData hero, float width,
            float height, float inset) {
            int maxFavor = MaxFriendshipLevel();
            int favor = hero.InfoConfig.HasKizuna ? hero.LV : Math.Max(0, maxFavor);
            bool deepened = !hero.InfoConfig.HasKizuna || hero.LV > FriendshipDeepeningLevel;
            int pveStatus = 2;
            var pve = hero.PveData;
            var talent = pve?.GetCurrentTalentConfigure();
            if (talent != null && pve!.IsTalentUnlock(talent.Id)) pveStatus = 3;
            string favorTip = deepened ? "友情加深" : hero.LV == FriendshipDeepeningLevel ? "友情加深经验" : "友情等级";
            string pveTip = pveStatus == 3 ? "潜能激发" : "PVE 等级";
            // 与 UIHero_Button_Hero.RefreshSortShow 一致：默认不显示等级图标。
            // 单个图标统一在右上角，选中勾移到左上角，不再平分宽度。
            float badgeWidth = Math.Max(1f, Math.Min(96f, width - 2f * inset - 30f));
            if (_heroSortMode == 1)
                AddHeroProgressBadge(card, 1, deepened, favor, favorTip, width - inset, inset, badgeWidth);
            else if (_heroSortMode == 2)
                AddHeroProgressBadge(card, pveStatus, deepened, pve?.Level ?? 0, pveTip, width - inset, inset, badgeWidth);

            // 默认与友情排序显示友情经验；PVE 排序显示对应的 PVE 经验。
            bool pveExp = _heroSortMode == 2;
            string exp = "—/—";
            string tip = pveExp ? pveTip : favorTip;
            if (hero.IsHas) {
                if (pveExp && pve != null && StaticConfigure.PVENurturance?.Levelups != null) {
                    var levels = StaticConfigure.PVENurturance.Levelups;
                    int max = -1;
                    foreach (var level in levels) max = Math.Max(max, level.Id);
                    foreach (var level in levels) if (level.Id == pve.Level) {
                        exp = Math.Max(0, pve.Exp) + "/" + Math.Max(0, level.Exp) + (pve.Level >= max ? "（已满）" : "");
                        break;
                    }
                } else if (!pveExp && hero.InfoConfig.HasKizuna) {
                    var level = FriendshipLevel(hero);
                    if (level != null) exp = Math.Max(0, hero.Exp) + "/" + Math.Max(0, level.NeedExp) +
                        (maxFavor >= 0 && hero.LV >= maxFavor ? "（已满）" : "");
                }
            }
            var label = MakeLabel(exp, inset + 2f, height - inset - 25f,
                width - 2f * inset - 4f, 23f, exp.Length > 17 ? 13 : 16);
            label.name = "StarCompanion_Experience";
            label.align = AlignType.Center;
            label.verticalAlign = VertAlignType.Middle;
            label.color = new Color(.68f, .90f, 1f, 1f);
            label.stroke = 1f;
            label.strokeColor = new Color(.1f,.14f,.23f,1f);
            label.touchable = false;
            card.AddChild(label);
            card.tooltips = (card.GetChild("StarCompanion_ChoiceName")?.text ?? "") + "\n" + tip + " " + exp + "\n" + favorTip + " " + favor + " · " + pveTip + " " + (pve?.Level ?? 0);
        }

        private static void AddHeroProgressBadge(GComponent card, int status, bool deepened,
            int level, string tip, float right, float y, float maxWidth) {
            UIHero_com_show? badge = null;
            if (_nativeUiReady) {
                try {
                    badge = UIHero_com_show.CreateInstance();
                    if (badge != null && badge.width > 0f && badge.height > 0f) {
                        badge.Status.selectedIndex = status;
                        badge.releationPowerUp.selectedIndex = deepened ? 1 : 0;
                        badge.LV_txt.text = level.ToString();
                        float scale = Math.Min(maxWidth / badge.width, 35f / badge.height);
                        badge.SetPivot(0f, 0f, false);
                        badge.SetScale(scale, scale);
                        badge.SetXY(right - badge.width * scale, y);
                        badge.visible = true;
                        badge.touchable = false;
                        badge.name = "StarCompanion_HeroProgressBadge";
                        badge.tooltips = tip;
                        card.AddChild(badge);
                        return;
                    }
                } catch (Exception) { }
                finally { try { if (badge != null && badge.parent == null && !badge.isDisposed) badge.Dispose(); } catch (Exception) { } }
            }
            var text = MakeLabel((status == 1 ? (deepened ? "♥+" : "♥") : (status == 3 ? "PVE+" : "PVE")) + " " + level,
                right - maxWidth, y, maxWidth, 26f, 15);
            text.align = AlignType.Right;
            text.verticalAlign = VertAlignType.Middle;
            text.color = new Color(.97f,.85f,.59f,1f);
            text.stroke = 1.5f; text.strokeColor = Color.black;
            text.touchable = false;
            card.AddChild(text);
        }
    }
}
