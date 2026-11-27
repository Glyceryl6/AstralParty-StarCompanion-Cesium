#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Logging;
using Core;
using FairyGUI;
using GameLogic;
using Tools;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private UIHero_Com_Gift? _nativeGiftPanel;
        private GTextField? _nativeGiftHint;
        private readonly List<int> _nativeGiftItems = new List<int>();
        private bool _nativeGiftWarning;

        // 复用原版礼物组件及其控件布局，不创建 HeroPanel 或绑定其引导、切页与突破事件。
        private bool TryShowNativeGiftMenu(GObject anchor, List<ItemInfoConfigure> owned, bool refresh) {
            if (!_nativeUiReady || UIPackage.GetByName("Hero") == null || _home?.UIObject == null || _hero == null)
                return false;
            float scrollX = 0f, scrollY = 0f;
            if (refresh && _nativeGiftPanel != null && !_nativeGiftPanel.isDisposed &&
                _nativeGiftPanel.list_Gifts.scrollPane != null) {
                scrollX = _nativeGiftPanel.list_Gifts.scrollPane.posX;
                scrollY = _nativeGiftPanel.list_Gifts.scrollPane.posY;
            }
            CloseSubMenu();
            UIHero_Com_Gift? gift = null;
            GComponent? popup = null;
            try {
                gift = UIHero_Com_Gift.CreateInstance();
                if (gift == null || gift.width <= 0f || gift.height <= 0f)
                    throw new InvalidOperationException("原版礼物组件尺寸无效");
                // 原版 HeroPanel.OperateChange：1 为礼物页，0 为关系页，2 为突破页。
                gift.operateSelect.selectedIndex = 1;
                gift.selectGift.selectedIndex = 0;
                gift.LV5.selectedIndex = (LatestHero(_hero)?.LV ?? 0) >= FriendshipDeepeningLevel ? 1 : 0;
                gift.breakThroughStatus.selectedIndex = 0;
                gift.btn_GiftTab.visible = false;
                gift.btn_GiftTab.touchable = false;
                gift.btn_OperateBreak.visible = false;
                gift.btn_OperateBreak.touchable = false;
                gift.btn_showBreakThrough.visible = false;
                gift.btn_showBreakThrough.touchable = false;
                gift.btn_breakThrough.visible = false;
                gift.btn_breakThrough.touchable = false;
                gift.btn_Switch.visible = false;
                gift.btn_Switch.touchable = false;
                gift.list_Relation.visible = false;
                gift.list_BreakThrough.visible = false;
                gift.list_BreakThroughReward.visible = false;
                gift.com_MaskGift.touchable = false;
                gift.com_MaskGift.visible = false;
                // 页签隐藏后裁掉顶部空白。以实际组件坐标为准，不猜测资源设计高度。
                float tabBottom = Math.Max(gift.btn_GiftTab.yMin + gift.btn_GiftTab.height,
                    gift.btn_OperateBreak.yMin + gift.btn_OperateBreak.height);
                // 友情等级页签在生成的 UIHero_Com_Gift 中没有单独字段，按绑定的控制器识别。
                for (int i = 0; i < gift.numChildren; i++) {
                    if (gift.GetChildAt(i) is GButton tab && !ReferenceEquals(tab, gift.btn_giveGift) &&
                        (ReferenceEquals(tab.relatedController, gift.operateSelect) ||
                         (tab.yMin < gift.list_Gifts.yMin &&
                          (tab.title == "友情等级" || tab.title == "赠送礼物")))) {
                        tabBottom = Math.Max(tabBottom, tab.yMin + tab.height);
                        tab.visible = false;
                        tab.touchable = false;
                    }
                }
                float firstContent = Math.Min(gift.list_Gifts.yMin, Math.Min(gift.group_Progress.yMin,
                    Math.Min(gift.txt_CurFavorValue.yMin, Math.Min(gift.btn_giveGift.yMin,
                        Math.Min(gift.com_SelectedGift.yMin, Math.Min(gift.btn_Min.yMin, gift.btn_Max.yMin))))));
                float trimTop = Math.Max(0f, Math.Min(tabBottom, firstContent) - 4f);
                float contentHeight = Math.Max(1f, gift.height - trimTop);
                // 保留原版列表布局、滚动条、礼物格子及数量按钮，整体等比缩小。
                var usable = GetMenuViewport(_home.UIObject);
                float scale = Math.Min(.72f, Math.Min(
                    Math.Min(750f, Math.Max(180f, usable.width - 64f)) / gift.width,
                    Math.Min(500f, Math.Max(100f, usable.height - 132f)) / contentHeight));
                scale = Math.Max(.10f, scale);
                float width = Math.Max(300f, gift.width * scale + PopupSideInset * 2f + 12f);
                float height = contentHeight * scale + PopupHeaderHeight + PopupBottomInset + 42f;
                popup = MakePopup("礼物投喂 · " + CurrentSubjectName(), width, height);
                GComponent body = PopupBody(popup);
                gift.SetPivot(0f, 0f, false);
                gift.SetScale(scale, scale);
                gift.SetXY((body.width - gift.width * scale) * .5f, 2f - trimTop * scale);
                body.AddChild(gift);
                _nativeGiftPanel = gift;
                _nativeGiftHint = MakeLabel("请选择礼物", 6f, contentHeight * scale + 7f,
                    body.width - 12f, 29f, 17);
                _nativeGiftHint.touchable = false;
                _nativeGiftHint.align = AlignType.Center;
                body.AddChild(_nativeGiftHint);
                gift.list_Gifts.selectionMode = ListSelectionMode.Single;
                RebuildNativeGiftItems(gift, owned);
                gift.list_Gifts.onClickItem.Add(context => {
                    int index = gift.list_Gifts.selectedIndex;
                    if (index >= 0 && index < _nativeGiftItems.Count)
                        SelectGiftForConfirmation(_nativeGiftItems[index]);
                    // 无效礼物/请求进行中时，恢复实际选择而非列表自动选中的项目。
                    UpdateNativeGiftConfirmation();
                });
                gift.btn_addNum.onClick.Add(() => ChangeGiftCount(1));
                gift.btn_delNum.onClick.Add(() => ChangeGiftCount(-1));
                gift.btn_Min.onClick.Add(() => ChangeGiftCount(1, true));
                gift.btn_Max.onClick.Add(() => ChangeGiftCount(GetGiftMaxCount(), true));
                gift.btn_giveGift.onClick.Add(ConfirmGiftSelection);
                UpdateNativeGiftConfirmation();
                OpenSubMenu(anchor, popup, "gift");
                if (_submenu == popup && gift.list_Gifts.scrollPane != null) {
                    gift.list_Gifts.EnsureBoundsCorrect();
                    gift.list_Gifts.scrollPane.SetPosX(scrollX, false);
                    gift.list_Gifts.scrollPane.SetPosY(scrollY, false);
                }
                return true;
            } catch (Exception ex) {
                if (ReferenceEquals(_submenu, popup) && popup != null) CloseSubMenu();
                else {
                    if (popup != null && !popup.isDisposed) popup.Dispose();
                    if (gift != null && !gift.isDisposed) gift.Dispose();
                }
                _nativeGiftPanel = null;
                _nativeGiftHint = null;
                _nativeGiftItems.Clear();
                if (!_nativeGiftWarning) {
                    _nativeGiftWarning = true;
                    SdkLog.Warn("StarCompanion", "原版礼物投喂组件暂不可用，使用简化界面：" + ex.Message);
                }
                return false;
            }
        }

        private void RebuildNativeGiftItems(UIHero_Com_Gift gift, List<ItemInfoConfigure> owned) {
            var scroll = gift.list_Gifts.scrollPane;
            float x = scroll?.posX ?? 0f, y = scroll?.posY ?? 0f;
            gift.list_Gifts.selectedIndex = -1;
            gift.list_Gifts.RemoveChildren(0, -1, true);
            _nativeGiftItems.Clear();
            int selectedIndex = -1;
            foreach (ItemInfoConfigure info in owned) {
                if (GiftStock(info.Id) <= 0) continue;
                UIHero_Button_GiftItem item = UIHero_Button_GiftItem.CreateInstance();
                try { RenderNativeGiftItem(item, info.Id, true); }
                catch { item.Dispose(); throw; }
                gift.list_Gifts.AddChild(item);
                _nativeGiftItems.Add(info.Id);
                if (_giftSelectedHeroId == _hero?.HeroId && _giftSelectedItemId == info.Id)
                    selectedIndex = _nativeGiftItems.Count - 1;
            }
            if (selectedIndex < 0) {
                _giftSelectedItemId = 0;
                _giftSelectedCount = 1;
            }
            gift.list_Gifts.selectedIndex = selectedIndex;
            gift.list_Gifts.EnsureBoundsCorrect();
            if (scroll != null) {
                scroll.SetPosX(x, false);
                scroll.SetPosY(y, false);
            }
        }

        private void RenderNativeGiftItem(UIHero_Button_GiftItem item, int itemId, bool showCount) {
            if (!(item.com_Item is UICom_LitItem lit))
                throw new InvalidOperationException("礼物格子缺少原版 UICom_LitItem");
            int owned = GiftStock(itemId);
            CommonUIManager.RendererLitItem(lit, itemId, owned, showCount, usable: false, enableClick: false);
            // 让外部 GiftItem 接管点击，不触发原版物品详情或重复事件。
            lit.touchable = false;
            lit.grayed = itemId == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT && (LatestHero(_hero)?.LV ?? 0) >= FriendshipDeepeningLevel;
            item.like.selectedIndex = _favoriteGifts.Contains(itemId) ? 1 : 0;
            item.tooltips = itemId.GetItemInfoConfigure().NameID.GetLocal(UIStringType.Item);
            item.visible = true;
        }

        private static void EnableGiftButton(GButton button, bool enabled) {
            button.touchable = enabled;
            button.grayed = !enabled;
        }

        private void UpdateNativeGiftConfirmation() {
            UIHero_Com_Gift? gift = _nativeGiftPanel;
            if (gift == null || gift.isDisposed || _hero == null) return;
            HeroCardData hero = GameLogicManager.inst.heroCard.GetCardData(_hero.HeroId) ?? _hero;
            int max = _giftSelectedHeroId == hero.HeroId ? GetGiftMaxCount() : 0;
            int index = _nativeGiftItems.IndexOf(_giftSelectedItemId);
            bool selected = index >= 0 && max > 0 && CanGiveGift(hero);
            if (gift.list_Gifts.selectedIndex != (selected ? index : -1))
                gift.list_Gifts.selectedIndex = selected ? index : -1;
            gift.selectGift.selectedIndex = selected ? 1 : 0;
            gift.LV5.selectedIndex = hero.LV >= FriendshipDeepeningLevel ? 1 : 0;
            gift.breakThroughStatus.selectedIndex = hero.LV >= FriendshipDeepeningLevel && hero.isBreakThrough ? 1 : 0;
            // 控制器可能重新显示契约按钮；桌宠仍只提供投喂，不接管缔约功能。
            gift.btn_OperateBreak.visible = gift.btn_showBreakThrough.visible = gift.btn_breakThrough.visible = false;
            gift.btn_Switch.visible = gift.btn_GiftTab.visible = false;
            gift.list_Relation.visible = gift.list_BreakThrough.visible = gift.list_BreakThroughReward.visible = false;
            gift.com_SelectedGift.visible = selected;
            gift.com_SelectedGift.touchable = false;
            int count = selected ? Math.Max(1, Math.Min(max, _giftSelectedCount)) : 0;
            if (selected) _giftSelectedCount = count;
            gift.txt_itemSelectNum.text = selected ? count.ToString() : "0";
            EnableGiftButton(gift.btn_giveGift, selected && !GiftRequestBusy);
            EnableGiftButton(gift.btn_addNum, selected && !GiftRequestBusy && count < max);
            EnableGiftButton(gift.btn_Max, selected && !GiftRequestBusy && count < max);
            EnableGiftButton(gift.btn_delNum, selected && !GiftRequestBusy && count > 1);
            EnableGiftButton(gift.btn_Min, selected && !GiftRequestBusy && count > 1);
            gift.list_Gifts.touchable = !GiftRequestBusy;
            long gain = 0L;
            if (selected) {
                RenderNativeGiftItem(gift.com_SelectedGift, _giftSelectedItemId, false);
                var info = _giftSelectedItemId.GetFavorGiftConfigure();
                if (info != null) gain = (long)(_favoriteGifts.Contains(_giftSelectedItemId) ? info.LikeFavor : info.NormalFavor) * count;
                if (_giftSelectedItemId == StaticGlobalData.SPECIAL_ITEM_SUPER_GIFT &&
                    StaticConfigure.Favor.LevelDict.TryGetValue(4, out var last)) {
                    var current = FriendshipLevel(hero);
                    if (current != null) gain = Math.Min(gain, Math.Max(0L,
                        (long)last.TotalExp - current.TotalExp + current.NeedExp - hero.Exp));
                }
            }
            RefreshNativeGiftProgress(gift, hero, gain);
            if (_nativeGiftHint != null && !_nativeGiftHint.isDisposed) {
                _nativeGiftHint.text = !CanGiveGift(hero) ? "当前角色友情已达最终上限或暂不可投喂" :
                    _nativeGiftItems.Count == 0 ? "暂无可用礼物" : !selected ? "选择礼物，确认数量后赠送" :
                    (hero.LV >= FriendshipDeepeningLevel ? "友情加深" : "好感 Lv." + hero.LV) + " · 当前经验 " + hero.Exp + " · 预计 +" + gain;
            }
        }

        private static void SetGiftProgress(GProgressBar bar, long max, long value, bool fullIfZero = false) {
            bar.max = Math.Max(1L, max);
            bar.value = max <= 0 ? (fullIfZero ? 1 : 0) : Math.Min(Math.Max(0L, value), max);
        }

        // 沿用原版 HeroPanel.PreRefreshRelationLv 的经验预览：当前等级与溢出到后续等级分开显示。
        private static void RefreshNativeGiftProgress(UIHero_Com_Gift gift, HeroCardData hero, long gain) {
            var current = FriendshipLevel(hero);
            if (current == null) return;
            long projected = Math.Max(0L, hero.Exp + gain);
            gift.txt_CurFavorValue.SetVar("color", gain > 0 ? "[color=#00ff00]" : "[color=#ffffff]")
                .SetVar("cur", projected.ToString()).SetVar("max", current.NeedExp.ToString()).FlushVars();
            long remaining = projected;
            GProgressBar[] bars = { gift.group_Progress.progress_Heart_0, gift.group_Progress.progress_Heart_1,
                gift.group_Progress.progress_Heart_2, gift.group_Progress.progress_Heart_3, gift.group_Progress.progress_Heart_4 };
            // 原版普通友情条对应 0～4，Lv.5 之后的经验独立显示。
            var dict = StaticConfigure.Favor.LevelDict;
            var levels = StaticConfigure.Favor.Levels;
            for (int i = 0; i < bars.Length; i++) {
                if (i >= levels.Count) { SetGiftProgress(bars[i], 1, 0); continue; }
                var level = levels[i];
                long need = Math.Max(0, level.NeedExp);
                long value = level.Id < hero.LV ? need : Math.Min(remaining, need);
                if (level.Id >= hero.LV) remaining = Math.Max(0L, remaining - value);
                SetGiftProgress(bars[i], need, value, level.Id <= hero.LV);
            }
            bool release = hero.LV >= FriendshipDeepeningLevel || remaining > 0;
            if (hero.LV >= FriendshipDeepeningLevel)
                SetGiftProgress(gift.progress_ReleasePowerUp, current.NeedExp, projected, true);
            else if (dict.TryGetValue(FriendshipDeepeningLevel, out var deepening))
                SetGiftProgress(gift.progress_ReleasePowerUp, deepening.NeedExp, remaining);
            else SetGiftProgress(gift.progress_ReleasePowerUp, 1, 0);
            gift.releationPowerUp.selectedIndex = release ? 1 : 0;
            if (release) {
                gift.image_CN.visible = GameSettings.languageType == LanguageType.SimplifiedChinese;
                gift.image_EN.visible = !gift.image_CN.visible;
            }
        }
    }
}
