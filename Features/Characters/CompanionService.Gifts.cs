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

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private bool _sendingGift;
        private BagSignal? _giftBagSignal;
        private bool _giftInventoryDirty;
        private int _giftObservedLevel = -1, _giftObservedExp = -1;
        private int _giftPendingStockId, _giftPendingStockCount;
        private float _giftPendingStockUntil;
        private bool GiftRequestBusy => _sendingGift || _giftPendingStockId != 0;

        // RPC 完成与背包推送是独立消息。只在本地 UI 暂时显示预计剩余量，绝不修改原版背包。
        private int GiftStock(int id) {
            int actual = GameLogicManager.inst.bag.GetItemCount(id);
            return id == _giftPendingStockId ? Math.Min(actual, _giftPendingStockCount) : actual;
        }

        private void ObserveGiftInventory() {
            BagSignal? signal = GameLogicManager.inst.bag.signal;
            if (ReferenceEquals(signal, _giftBagSignal)) return;
            StopObservingGiftInventory();
            _giftBagSignal = signal;
            if (signal == null) return;
            signal.bagMapChanged.AddListener(OnGiftBagChanged);
            signal.onItemCountChanged.AddListener(OnGiftItemCountChanged);
        }

        private void StopObservingGiftInventory() {
            if (_giftBagSignal == null) return;
            _giftBagSignal.bagMapChanged.RemoveListener(OnGiftBagChanged);
            _giftBagSignal.onItemCountChanged.RemoveListener(OnGiftItemCountChanged);
            _giftBagSignal = null;
        }

        private void OnGiftBagChanged() => _giftInventoryDirty = true;

        private void OnGiftItemCountChanged(int id, int count) {
            // BagLogic 已更新对应库存，延迟到 Tick 统一刷新，避免销毁正在派发事件的控件。
            if (id == _giftPendingStockId) _giftPendingStockId = 0;
            _giftInventoryDirty = true;
        }

        private void ReconcileGiftStock() {
            if (_giftPendingStockId == 0) return;
            if (GameLogicManager.inst.bag.GetItemCount(_giftPendingStockId) <= _giftPendingStockCount ||
                Realtime() >= _giftPendingStockUntil) {
                _giftPendingStockId = 0;
                _giftInventoryDirty = true;
            }
        }

        private void RefreshGiftInventoryIfNeeded() {
            if (_submenuKind != "gift" || _submenu == null || _submenu.isDisposed || _hero == null) return;
            ObserveGiftInventory();
            ReconcileGiftStock();
            // 好感数据也可能晚于库存推送；即使背包不再变化，也刷新原版经验条。
            var hero = GameLogicManager.inst.heroCard.GetCardData(_hero.HeroId) ?? _hero;
            bool levelChanged = hero.LV != _giftObservedLevel;
            bool experienceChanged = levelChanged || hero.Exp != _giftObservedExp;
            _giftObservedLevel = hero.LV;
            _giftObservedExp = hero.Exp;
            if (levelChanged) _giftInventoryDirty = true; // 等级跨入友情加深后同步特殊礼物灰态。
            if (!_giftInventoryDirty) {
                if (experienceChanged) UpdateGiftConfirmation();
                return;
            }
            _giftInventoryDirty = false;
            if (_nativeGiftPanel != null && !_nativeGiftPanel.isDisposed) {
                RebuildNativeGiftItems(_nativeGiftPanel, CollectOwnedGifts());
                UpdateNativeGiftConfirmation();
            } else if (_giftMenuAnchor != null && !_giftMenuAnchor.isDisposed) {
                ShowGiftMenu(_giftMenuAnchor, true);
            }
        }
        private int _giftSelectedItemId;
        private int _giftSelectedCount = 1;
        private int _giftSelectedHeroId;
        private GTextField? _giftNameText;
        private GTextField? _giftCountText;
        private GTextField? _giftExpText;
        private GTextField? _giftOwnText;
        private GComponent? _giftCommitButton;
        private readonly HashSet<int> _favoriteGifts = new HashSet<int>();

        private static bool CanGiveGift(HeroCardData? hero) {
            hero = LatestHero(hero);
            if (hero == null || !hero.IsHas || !hero.InfoConfig.HasKizuna) return false;
            // Lv.5 是友情加深阶段的起点，只有配表最终等级才是上限。
            var level = FriendshipLevel(hero);
            return level != null && hero.LV < MaxFriendshipLevel() &&
                level.NeedExp > Math.Max(0, hero.Exp);
        }

        private void ShowGiftMenu(GObject anchor, bool refresh = false) {
            if (!refresh && _submenuKind == "gift" && _submenu?.parent != null) return;
            // 满级或未解锁时入口已经灰化，不再触发每次鼠标经过的系统提示。
            if (_hero == null || (!refresh && !CanGiveGift(_hero))) return;
            if (_giftSelectedHeroId != _hero.HeroId) {
                _giftSelectedItemId = 0;
                _giftSelectedCount = 1;
            }
            ReconcileGiftStock();
            var owned = CollectOwnedGifts();
            if (TryShowNativeGiftMenu(anchor, owned, refresh)) {
                if (_submenuKind == "gift") ObserveGiftInventory();
                return;
            }
            var choices = new List<MenuChoice>();
            foreach (ItemInfoConfigure item in owned) {
                int id = item.Id;
                int count = GiftStock(id);
                bool favorite = _favoriteGifts.Contains(id);
                choices.Add(Choice((favorite ? "♥ " : "") +
                    item.NameID.GetLocal(UIStringType.Item) + " ×" + count,
                    item.ShowIcon, () => SelectGiftForConfirmation(id), id: id,
                    selected: _giftSelectedItemId == id));
            }
            ShowCardMenu(anchor, "选择礼物，确认数量后投喂", "gift", choices);
            if (_submenuKind == "gift") ObserveGiftInventory();
        }

        private List<ItemInfoConfigure> CollectOwnedGifts() {
            var game = GameLogicManager.inst;
            var preferred = CharacterHandle.GetCharacterHeroFavorGiftConfigure(_hero!.HeroId);
            _favoriteGifts.Clear();
            if (preferred != null) {
                foreach (CharacterHeroFavorGiftConfigureItem entry in preferred.CharacterHeroFavorGiftConfigureItems)
                    _favoriteGifts.Add(entry.ItemID);
            }
            List<int>? ids = game.bag.GetItemsByType(ItemType.Gift);
            var owned = new List<ItemInfoConfigure>();
            if (ids != null) {
                foreach (int id in ids) {
                    if (GiftStock(id) < 1) continue;
                    ItemInfoConfigure? info = id.GetItemInfoConfigure();
                    if (info != null) owned.Add(info);
                }
            }
            owned.Sort((a, b) => {
                bool ap = _favoriteGifts.Contains(a.Id), bp = _favoriteGifts.Contains(b.Id);
                if (ap != bp) return ap ? -1 : 1;
                int quality = a.QualityType.CompareTo(b.QualityType);
                return quality == 0 ? a.Id.CompareTo(b.Id) : quality;
            });
            return owned;
        }

        // 礼物列表的点击只选择，不会发起网络请求。
        private void BuildGiftConfirmation(GComponent panel, float width) {
            var separator = new GGraph { touchable = false };
            separator.DrawRect(width - 18f, 1f, 0, UnityEngine.Color.clear,
                new UnityEngine.Color(0.39f, 0.53f, 0.66f));
            separator.SetXY(9f, 269f);
            panel.AddChild(separator);
            _giftNameText = MakeLabel("请选择礼物", 15f, 279f, width - 30f, 26f, 16);
            _giftNameText.touchable = false;
            panel.AddChild(_giftNameText);
            _giftOwnText = MakeLabel("", 15f, 304f, width - 30f, 26f, 14);
            _giftOwnText.touchable = false;
            panel.AddChild(_giftOwnText);
            _giftExpText = MakeLabel("当前好感经验：--", 15f, 330f, width - 30f, 27f, 15);
            _giftExpText.touchable = false;
            panel.AddChild(_giftExpText);
            AddButton(panel, "最少", 9f, 369f, 65f, 35f, 14)
                .onClick.Add(() => ChangeGiftCount(1, absolute: true));
            AddButton(panel, "−", 78f, 369f, 43f, 35f, 19)
                .onClick.Add(() => ChangeGiftCount(-1));
            _giftCountText = MakeLabel("1", 123f, 373f, 73f, 30f, 18);
            _giftCountText.touchable = false;
            panel.AddChild(_giftCountText);
            AddButton(panel, "+", 193f, 369f, 43f, 35f, 19)
                .onClick.Add(() => ChangeGiftCount(1));
            AddButton(panel, "最多", 240f, 369f, 65f, 35f, 14)
                .onClick.Add(() => ChangeGiftCount(GetGiftMaxCount(), absolute: true));
            // 确认与取消使用和菜单相同的原生 GButton。
            // 不能再把另一个完整 Com_PopUpWindow_Bottom 画进礼物弹窗。
            float half = (width - 27f) * 0.5f;
            _giftCommitButton = AddButton(panel, "确认赠送", 9f, 411f, half, 40f, 16);
            _giftCommitButton.onClick.Add(ConfirmGiftSelection);
            AddButton(panel, "取消选择", 18f + half, 411f, half, 40f, 16)
                .onClick.Add(() => { _giftSelectedItemId = 0; UpdateGiftConfirmation(); });
            UpdateGiftConfirmation();
        }

        private void SelectGiftForConfirmation(int itemId) {
            var hero = LatestHero(_hero);
            if (GiftRequestBusy || !CanGiveGift(hero) || GiftStock(itemId) <= 0 ||
                (itemId == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT && hero!.LV >= FriendshipDeepeningLevel)) return;
            _giftSelectedItemId = itemId;
            _giftSelectedCount = 1;
            _giftSelectedHeroId = _hero!.HeroId;
            UpdateCardSelection(itemId);
            UpdateGiftConfirmation();
        }

        private int GetGiftMaxCount() {
            if (_hero == null || _giftSelectedItemId == 0 || _giftSelectedHeroId != _hero.HeroId) return 0;
            try {
                var game = GameLogicManager.inst;
                HeroCardData? hero = game.heroCard.GetCardData(_hero.HeroId);
                if (!CanGiveGift(hero)) return 0;
                int owned = GiftStock(_giftSelectedItemId);
                if (_giftSelectedItemId == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT && hero!.LV >= FriendshipDeepeningLevel)
                    return 0;
                FavorGiftConfigure? info = _giftSelectedItemId.GetFavorGiftConfigure();
                if (info == null) return 0;
                long perGift = _favoriteGifts.Contains(_giftSelectedItemId) ?
                    info.LikeFavor : info.NormalFavor;
                if (perGift <= 0L) return 0;
                FavorLevelConfigure? level = FriendshipLevel(hero!);
                if (level == null) return 0;
                long needed = Math.Max(0L, (long)level.NeedExp - hero.Exp);
                if (needed == 0L) return 0;
                long maxByExp = (needed + perGift - 1L) / perGift;
                return (int)Math.Min(owned, Math.Max(1L, maxByExp));
            } catch (Exception) { return 0; }
        }

        private void ChangeGiftCount(int amount, bool absolute = false) {
            if (GiftRequestBusy || _giftSelectedItemId == 0) return;
            int max = GetGiftMaxCount();
            if (max <= 0) return;
            _giftSelectedCount = Math.Max(1, Math.Min(max,
                absolute ? amount : _giftSelectedCount + amount));
            UpdateGiftConfirmation();
        }

        private void UpdateGiftConfirmation() {
            if (_nativeGiftPanel != null && !_nativeGiftPanel.isDisposed) {
                UpdateNativeGiftConfirmation();
                return;
            }
            if (_giftCountText == null || _giftCountText.isDisposed ||
                _giftNameText == null || _giftNameText.isDisposed ||
                _giftExpText == null || _giftExpText.isDisposed ||
                _giftOwnText == null || _giftOwnText.isDisposed) return;
            bool valid = _hero != null && _giftSelectedItemId != 0 &&
                _giftSelectedHeroId == _hero.HeroId && CanGiveGift(_hero);
            int max = valid ? GetGiftMaxCount() : 0;
            if (max <= 0) valid = false;
            _giftCountText.text = valid ? Math.Min(max, _giftSelectedCount).ToString() : "—";
            if (_giftCommitButton != null && !_giftCommitButton.isDisposed) {
                _giftCommitButton.touchable = valid && !GiftRequestBusy;
                _giftCommitButton.grayed = !valid || GiftRequestBusy;
            }
            if (!valid) {
                _giftNameText.text = "请选择礼物（不会立即消耗）";
                _giftOwnText.text = "库存：-- · 偏好：--";
                _giftExpText.text = _hero == null ? "好感经验：--" :
                    "好感等级 " + _hero.LV + " · 当前经验 " + _hero.Exp;
                return;
            }
            int id = _giftSelectedItemId;
            var item = id.GetItemInfoConfigure();
            bool favorite = _favoriteGifts.Contains(id);
            var favor = id.GetFavorGiftConfigure();
            var actualHero = LatestHero(_hero)!;
            var level = FriendshipLevel(actualHero);
            if (level == null) return;
            long per = favorite ? favor.LikeFavor : favor.NormalFavor;
            int count = Math.Max(1, Math.Min(max, _giftSelectedCount));
            _giftSelectedCount = count;
            long gain = per * count;
            _giftNameText.text = (item == null ? "礼物 " + id :
                item.NameID.GetLocal(UIStringType.Item)) + " · " +
                (favorite ? "♥ 角色偏好" : "普通礼物");
            _giftOwnText.text = "库存 " + GiftStock(id) +
                " · 单个好感 +" + per + " · 上限 " + max;
            _giftExpText.text = (actualHero.LV >= FriendshipDeepeningLevel ? "友情加深 " : "好感 Lv." + actualHero.LV + "  ") + actualHero.Exp +
                "/" + level.NeedExp + "    预计 +" +
                Math.Min(gain, Math.Max(0L, (long)level.NeedExp - actualHero.Exp));
        }

        private void ConfirmGiftSelection() {
            if (GiftRequestBusy || _hero == null || !_hero.IsHas ||
                _giftSelectedHeroId != _hero.HeroId || !CanGiveGift(_hero)) return;
            int max = GetGiftMaxCount();
            if (max <= 0 || _giftSelectedItemId == 0) return;
            int count = Math.Max(1, Math.Min(_giftSelectedCount, max));
            int id = _giftSelectedItemId;
            if (id == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT) {
                // 特殊礼物保留原版的额外弹窗确认。
                ItemInfoConfigure? info = id.GetItemInfoConfigure();
                string name = info == null ? "特殊礼物" : info.NameID.GetLocal(UIStringType.Item);
                int heroId = _hero.HeroId;
                GComponent? selectionWindow = _submenu;
                UIManager.inst.messageBox.ShowOKCancel(
                    string.Format(1055.GetLocal(UIStringType.Message), name),
                    () => {
                        if (_hero?.HeroId == heroId && _giftSelectedHeroId == heroId &&
                            _giftSelectedItemId == id && _submenuKind == "gift" &&
                            ReferenceEquals(selectionWindow, _submenu) && selectionWindow != null && !selectionWindow.isDisposed)
                            SendGift(id, count);
                    }).Forget();
                return;
            }
            SendGift(id, count);
        }

        private void SendGift(int itemId, int count) {
            if (GiftRequestBusy || !CanGiveGift(_hero) || _hero == null ||
                _hero.HeroId != _giftSelectedHeroId || itemId != _giftSelectedItemId) return;
            int heroId = _hero.HeroId;
            try {
                var game = GameLogicManager.inst;
                if (game.heroCard.GetCardData(heroId) == null ||
                    game.bag.GetItemCount(itemId) < count || count <= 0 ||
                    count > GetGiftMaxCount()) {
                    Tip("礼物数量或角色状态已改变，请重新选择。");
                    UpdateGiftConfirmation();
                    return;
                }
                int stockBefore = game.bag.GetItemCount(itemId);
                _sendingGift = true;
                UpdateGiftConfirmation();
                RPCAsyncResult result = game.heroCard.RequestRoleCardUpLvC2S(heroId, itemId, count);
                result.OnFinished.AddOnce(response => {
                    _sendingGift = false;
                    if (response.errId != 0) {
                        Tip("赠礼失败，错误码：" + response.errId);
                        _giftInventoryDirty = true;
                        return;
                    }
                    int remaining = Math.Max(0, stockBefore - count);
                    if (game.bag.GetItemCount(itemId) > remaining) {
                        _giftPendingStockId = itemId;
                        _giftPendingStockCount = remaining;
                        _giftPendingStockUntil = Realtime() + 10f;
                    }
                    _giftInventoryDirty = true;
                    if (_hero != null && _hero.HeroId == heroId) {
                        RequestAnimation("Cheer", 1.8f);
                        _giftSelectedCount = 1;
                        if (GiftStock(itemId) <= 0 && _giftSelectedItemId == itemId)
                            _giftSelectedItemId = 0;
                    }
                    Tip("已向角色赠送 " + count + " 个礼物。");
                });
            } catch (Exception ex) {
                _sendingGift = false;
                SdkLog.Warn("StarCompanion", "投喂失败：" + ex.Message);
                Tip("投喂暂不可用，请查看日志。");
                UpdateGiftConfirmation();
            }
        }

        private void CloseGiftConfirmation() {
            StopObservingGiftInventory();
            _giftInventoryDirty = false;
            _giftObservedLevel = -1;
            _giftObservedExp = -1;
            _nativeGiftPanel = null;
            _nativeGiftItems.Clear();
            _nativeGiftHint = null;
            _giftNameText = null;
            _giftCountText = null;
            _giftExpText = null;
            _giftOwnText = null;
            _giftCommitButton = null;
            // 在同一桌宠的下次投喂时保留选中礼物，不保留购买确认状态。
        }
    }
}
