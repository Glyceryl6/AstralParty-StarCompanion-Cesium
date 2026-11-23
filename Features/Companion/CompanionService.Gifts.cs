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
            if (hero == null || !hero.IsHas || !hero.InfoConfig.HasKizuna ||
                StaticConfigure.Favor?.Levels == null) return false;
            var levels = StaticConfigure.Favor.Levels;
            return levels.Count > 0 && hero.LV < levels[levels.Count - 1].Id;
        }

        private void ShowGiftMenu(GObject anchor, bool refresh = false) {
            if (!refresh && _submenuKind == "gift" && _submenu?.parent != null) return;
            // 满级或未解锁时入口已经灰化，不再触发每次鼠标经过的系统提示。
            if (!CanGiveGift(_hero)) return;
            GameLogicManager game = GameLogicManager.inst;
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
                    if (game.bag.GetItemCount(id) < 1) continue;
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
            var choices = new List<MenuChoice>();
            foreach (ItemInfoConfigure item in owned) {
                int id = item.Id;
                int count = game.bag.GetItemCount(id);
                bool favorite = _favoriteGifts.Contains(id);
                choices.Add(Choice((favorite ? "♥ " : "") +
                    item.NameID.GetLocal(UIStringType.Item) + " ×" + count,
                    item.ShowIcon, () => SelectGiftForConfirmation(id), id: id,
                    selected: _giftSelectedItemId == id));
            }
            ShowCardMenu(anchor, "选择礼物，确认数量后投喂", "gift", choices);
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
            // 优先使用游戏 Common 包原生的确认/取消底栏；该组件是
            // UICom_PopUpWindow 系列的实际底栏而非一个可独立创建的整窗模板。
            // 尺寸不适合当前浮动窗口时保留旧按钮，不强行拉伸原生资源。
            if (!TryAddNativeGiftFooter(panel, width)) {
                float half = (width - 27f) * 0.5f;
                _giftCommitButton = AddButton(panel, "确认赠送", 9f, 411f,
                    half, 40f, 16);
                _giftCommitButton.onClick.Add(ConfirmGiftSelection);
                AddButton(panel, "取消选择", 18f + half, 411f, half, 40f, 14)
                    .onClick.Add(() => { _giftSelectedItemId = 0; UpdateGiftConfirmation(); });
            }
            UpdateGiftConfirmation();
        }


        private bool TryAddNativeGiftFooter(GComponent panel, float width) {
            if (!_nativeUiReady) return false;
            UICom_PopUpWindow_Bottom? bottom = null;
            try {
                bottom = UIPackage.CreateObject("Common", "Com_PopUpWindow_Bottom")
                    as UICom_PopUpWindow_Bottom;
                if (bottom == null || bottom.width < 1f || bottom.height < 1f ||
                    bottom.btn_Sure == null || bottom.btn_Cancel == null) return false;
                float availableWidth = width - 18f;
                float factor = Math.Min(availableWidth / bottom.width, 54f / bottom.height);
                // 极端尺寸的缩小会让原版按钮字体无法阅读，仍由备用按钮承担。
                if (factor < 0.32f) return false;
                bottom.btnsState.selectedIndex = 0;
                bottom.closeButton.visible = false;
                bottom.btn_Sure_Only.visible = false;
                bottom.btn_Sure.title = "确认赠送";
                bottom.btn_Cancel.title = "取消选择";
                bottom.SetScale(factor, factor);
                bottom.SetXY((width - bottom.width * factor) * 0.5f,
                    409f + (46f - bottom.height * factor) * 0.5f);
                bottom.btn_Sure.onClick.Add(ConfirmGiftSelection);
                bottom.btn_Cancel.onClick.Add(() => {
                    _giftSelectedItemId = 0;
                    UpdateGiftConfirmation();
                });
                panel.AddChild(bottom);
                _giftCommitButton = bottom.btn_Sure;
                return true;
            } catch (Exception) { return false; }
            finally {
                if (bottom != null && bottom.parent == null && !bottom.isDisposed)
                    bottom.Dispose();
            }
        }

        private void SelectGiftForConfirmation(int itemId) {
            if (_sendingGift || !CanGiveGift(_hero)) return;
            _giftSelectedItemId = itemId;
            _giftSelectedCount = 1;
            _giftSelectedHeroId = _hero!.HeroId;
            UpdateCardSelection(itemId);
            UpdateGiftConfirmation();
        }

        private int GetGiftMaxCount() {
            if (_hero == null || _giftSelectedItemId == 0 || !CanGiveGift(_hero)) return 0;
            try {
                var game = GameLogicManager.inst;
                int owned = game.bag.GetItemCount(_giftSelectedItemId);
                if (_giftSelectedItemId == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT && _hero.LV >= 5)
                    return 0;
                FavorGiftConfigure? info = _giftSelectedItemId.GetFavorGiftConfigure();
                if (info == null) return 0;
                long perGift = _favoriteGifts.Contains(_giftSelectedItemId) ?
                    info.LikeFavor : info.NormalFavor;
                if (perGift <= 0L) return 0;
                FavorLevelConfigure? level = _hero.LV.GetFavorLevelConfigure();
                if (level == null) return 0;
                long needed = Math.Max(1L, (long)level.NeedExp - _hero.Exp);
                long maxByExp = (needed + perGift - 1L) / perGift;
                return (int)Math.Min(owned, Math.Max(1L, maxByExp));
            } catch (Exception) { return 0; }
        }

        private void ChangeGiftCount(int amount, bool absolute = false) {
            if (_sendingGift || _giftSelectedItemId == 0) return;
            int max = GetGiftMaxCount();
            if (max <= 0) return;
            _giftSelectedCount = Math.Max(1, Math.Min(max,
                absolute ? amount : _giftSelectedCount + amount));
            UpdateGiftConfirmation();
        }

        private void UpdateGiftConfirmation() {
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
                _giftCommitButton.touchable = valid && !_sendingGift;
                _giftCommitButton.grayed = !valid || _sendingGift;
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
            var level = _hero!.LV.GetFavorLevelConfigure();
            long per = favorite ? favor.LikeFavor : favor.NormalFavor;
            int count = Math.Max(1, Math.Min(max, _giftSelectedCount));
            _giftSelectedCount = count;
            long gain = per * count;
            _giftNameText.text = (item == null ? "礼物 " + id :
                item.NameID.GetLocal(UIStringType.Item)) + " · " +
                (favorite ? "♥ 角色偏好" : "普通礼物");
            _giftOwnText.text = "库存 " + GameLogicManager.inst.bag.GetItemCount(id) +
                " · 单个好感 +" + per + " · 上限 " + max;
            _giftExpText.text = "好感 Lv." + _hero.LV + "  " + _hero.Exp +
                "/" + level.NeedExp + "    预计 +" +
                Math.Min(gain, Math.Max(0L, (long)level.NeedExp - _hero.Exp));
        }

        private void ConfirmGiftSelection() {
            if (_sendingGift || _hero == null || !_hero.IsHas ||
                _giftSelectedHeroId != _hero.HeroId || !CanGiveGift(_hero)) return;
            int max = GetGiftMaxCount();
            if (max <= 0 || _giftSelectedItemId == 0) return;
            int count = Math.Max(1, Math.Min(_giftSelectedCount, max));
            int id = _giftSelectedItemId;
            if (id == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT) {
                // 特殊礼物保留原版的额外弹窗确认。
                ItemInfoConfigure? info = id.GetItemInfoConfigure();
                string name = info == null ? "特殊礼物" : info.NameID.GetLocal(UIStringType.Item);
                UIManager.inst.messageBox.ShowOKCancel(
                    string.Format(1055.GetLocal(UIStringType.Message), name),
                    () => SendGift(id, count)).Forget();
                return;
            }
            SendGift(id, count);
        }

        private void SendGift(int itemId, int count) {
            if (_sendingGift || !CanGiveGift(_hero) || _hero == null ||
                _hero.HeroId != _giftSelectedHeroId) return;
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
                _sendingGift = true;
                UpdateGiftConfirmation();
                RPCAsyncResult result = game.heroCard.RequestRoleCardUpLvC2S(heroId, itemId, count);
                result.OnFinished.AddOnce(response => {
                    _sendingGift = false;
                    if (response.errId != 0) {
                        Tip("赠礼失败，错误码：" + response.errId);
                        UpdateGiftConfirmation();
                        return;
                    }
                    if (_hero != null && _hero.HeroId == heroId) {
                        RequestAnimation("Eat", 1.8f);
                        _giftSelectedCount = 1;
                        if (_submenuKind == "gift" && _menu != null &&
                            !_menu.isDisposed && _menu.numChildren > 5)
                            ShowGiftMenu(_menu.GetChildAt(5), true);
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
            _giftNameText = null;
            _giftCountText = null;
            _giftExpText = null;
            _giftOwnText = null;
            _giftCommitButton = null;
            // 在同一桌宠的下次投喂时保留选中礼物，不保留购买确认状态。
        }
    }
}
