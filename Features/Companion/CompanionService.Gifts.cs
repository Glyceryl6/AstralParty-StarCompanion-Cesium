#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using Core.Net;
using Cysharp.Threading.Tasks;
using GameLogic;
using Tools;
using UI;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _sendingGift;

        private static bool CanGiveGift(HeroCardData? hero) {
            if (hero == null || !hero.IsHas || StaticConfigure.Favor?.Levels == null) return false;
            var levels = StaticConfigure.Favor.Levels;
            return levels.Count > 0 && hero.LV < levels[levels.Count - 1].Id;
        }

        private void ShowGiftMenu(GObject anchor) {
            if (_submenuKind == "gift" && _submenu?.parent != null) return;
            if (!CanGiveGift(_hero)) { Tip("角色好感度已满，或角色尚未解锁。"); return; }
            GameLogicManager game = GameLogicManager.inst;
            List<int>? ids = game.bag.GetItemsByType(ItemType.Gift);
            var list = new List<MenuChoice>();
            if (ids != null) {
                foreach (int id in ids) {
                    int owned = game.bag.GetItemCount(id);
                    if (owned <= 0) continue;
                    ItemInfoConfigure? item = id.GetItemInfoConfigure();
                    if (item == null) continue;
                    if (id == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT && _hero!.LV >= 5) continue;
                    int giftId = id;
                    list.Add(Choice(item.NameID.GetLocal(UIStringType.Item) + "  ×" + owned,
                        item.ShowIcon, () => GiveGift(giftId), id: giftId));
                }
            }
            ShowCardMenu(anchor, "投喂礼物（每次 1 个）", "gift", list);
        }

        private void GiveGift(int itemId) {
            if (_sendingGift || !CanGiveGift(_hero)) { Tip("当前无法投喂。"); return; }
            if (itemId == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT) {
                // 与原生角色面板一致，稀有礼物需要二次确认。
                try {
                    ItemInfoConfigure? info = itemId.GetItemInfoConfigure();
                    string name = info == null ? "特殊礼物" : info.NameID.GetLocal(UIStringType.Item);
                    UIManager.inst.messageBox.ShowOKCancel(
                        string.Format(1055.GetLocal(UIStringType.Message), name),
                        () => SendGift(itemId)).Forget();
                } catch (Exception ex) { Tip("无法打开确认窗口：" + ex.Message); }
                return;
            }
            SendGift(itemId);
        }

        private void SendGift(int itemId) {
            if (_sendingGift || !CanGiveGift(_hero)) return;
            int heroId = _hero!.HeroId;
            try {
                GameLogicManager game = GameLogicManager.inst;
                if (game.heroCard.GetCardData(heroId) == null || game.bag.GetItemCount(itemId) < 1) {
                    Tip("礼物不足或角色数据已变化。"); return;
                }
                if (itemId == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT && _hero.LV >= 5) {
                    Tip("当前角色不能使用这件礼物。"); return;
                }
                _sendingGift = true;
                RPCAsyncResult result = game.heroCard.RequestRoleCardUpLvC2S(heroId, itemId, 1);
                result.OnFinished.AddOnce(response => {
                    _sendingGift = false;
                    if (response.errId != 0) {
                        Tip("赠礼失败，错误码：" + response.errId);
                        return;
                    }
                    // 只有服务器确认消耗礼物后才播放进食动作。
                    RequestAnimation("Eat", 1.8f);
                    Tip("已投喂 1 个礼物。");
                });
            } catch (Exception ex) {
                _sendingGift = false;
                SdkLog.Warn("StarCompanion", "投喂失败：" + ex.Message);
                Tip("投喂暂不可用，请查看日志。");
            }
        }
    }
}
