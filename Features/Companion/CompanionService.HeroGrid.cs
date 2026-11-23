#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using GameLogic;
using UI;
using Tools;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        // 与原版角色面板一致：四列角色、纵向滚动、默认/友情/PVE 三种排序。
        private int _heroSortMode;
        private bool _heroGridRefreshPending;
        private bool _heroSortAscending;
        private GComponent? _heroGridContent;
        private GComponent? _heroGridViewport;
        private GComponent? _heroGridTrack;
        private GGraph? _heroGridThumb;
        private float _heroGridScroll;
        private float _heroGridMaxScroll;
        private float _heroGridTrackTravel;
        private bool _heroGridThumbDragging;
        private float _heroGridDragStartY;
        private float _heroGridDragStartScroll;
        private sealed class HeroPortraitSlot {
            internal TextureLoader Loader = null!;
            internal string Resource = "";
            internal int Row;
        }
        private readonly List<HeroPortraitSlot> _heroGridPortraits = new List<HeroPortraitSlot>();

        private List<HeroCardData> SortedHeroes() {
            List<HeroCardData> results = AvailableHeroes();
            if (results.Count < 2) return results;
            var logic = GameLogicManager.inst.heroCard;
            switch (_heroSortMode) {
                case 1:
                    results.Sort((a, b) => logic.CompareToLVAndExp(a, b, _heroSortAscending));
                    break;
                case 2:
                    results.Sort((a, b) => logic.CompareToPve(a, b, _heroSortAscending));
                    break;
                default:
                    results.Sort((a, b) => logic.CompareTo(a, b, _heroSortAscending));
                    break;
            }
            return results;
        }

        private void ShowHeroGridMenu(GObject anchor, List<MenuChoice> choices, bool monsters = false) {
            CloseSubMenu();
            if (_home?.UIObject == null || _home.UIObject.isDisposed) return;
            GComponent page = _home.UIObject;
            float width = Math.Min(700f, Math.Max(370f, page.width - 16f));
            float height = Math.Min(595f, Math.Max(355f, GetMenuViewport(page).height - 16f));
            var panel = MakePopup(monsters ? "选择怪物" : "选择角色", width, height);
            if (!monsters) AddOriginalHeroSortControls(panel, width);

            float viewportWidth = width - 50f;
            float viewportHeight = height - (monsters ? 88f : 118f);
            const float gap = 5f;
            float cardWidth = (viewportWidth - gap * 3f) / 4f;
            const float rowHeight = 160f;
            int rows = (choices.Count + 3) / 4;
            float contentHeight = Math.Max(viewportHeight, rows * rowHeight);
            var viewport = new GComponent { name = "StarCompanion_HeroGrid", opaque = true };
            viewport.SetXY(9f, monsters ? 54f : 87f);
            viewport.SetSize(viewportWidth, viewportHeight);
            viewport.rootContainer.clipRect = new Rect(0, 0, viewportWidth, viewportHeight);
            panel.AddChild(viewport);
            var content = new GComponent { name = "StarCompanion_HeroGridContent" };
            content.SetSize(viewportWidth, contentHeight);
            viewport.AddChild(content);
            _cardCheckmarks.Clear();
            _heroGridPortraits.Clear();
            for (int i = 0; i < choices.Count; i++) {
                MenuChoice choice = choices[i];
                float left = i % 4 * (cardWidth + gap);
                float top = i / 4 * rowHeight;
                var card = new GComponent { name = "StarCompanion_HeroCard", opaque = true, touchable = true };
                card.SetSize(cardWidth, rowHeight - 3f);
                card.SetXY(left, top);
                GButton? nativeSkin = AddNativeCardSkin(card, cardWidth,
                    rowHeight - 3f, monsters ? "monster" : "hero");
                GGraph? fallbackBackground = null;
                if (nativeSkin == null) {
                    fallbackBackground = new GGraph { touchable = false };
                    fallbackBackground.DrawRect(cardWidth, rowHeight - 3f, 1,
                        new Color(0.32f, 0.42f, 0.53f),
                        new Color(0.16f, 0.22f, 0.30f, 0.96f));
                    card.AddChild(fallbackBackground);
                }
                if (!string.IsNullOrEmpty(choice.Portrait)) {
                    var portrait = new TextureLoader {
                        touchable = false, fill = FillType.Scale,
                        align = AlignType.Center, verticalAlign = VertAlignType.Middle
                    };
                    portrait.SetXY(3f, 4f);
                    portrait.SetSize(cardWidth - 6f, 115f);
                    card.AddChild(portrait);
                    // 升级立绘通常很大：仅为滚动区域附近的卡片加载贴图。
                    _heroGridPortraits.Add(new HeroPortraitSlot {
                        Loader = portrait, Resource = choice.Portrait!, Row = i / 4
                    });
                }
                var tick = MakeLabel(choice.Selected ? "✓" : "", 5f, 5f, 25f, 28f, 23);
                tick.touchable = false;
                card.AddChild(tick);
                _cardCheckmarks[choice.Id] = tick;
                var text = MakeLabel(choice.Label, 4f, 120f, cardWidth - 8f, 37f, 13);
                text.singleLine = false;
                text.align = AlignType.Center;
                text.touchable = false;
                card.AddChild(text);
                card.tooltips = choice.Label;
                card.onRollOver.Add(() => {
                    if (nativeSkin != null && !nativeSkin.isDisposed) nativeSkin.alpha = 1f;
                    else fallbackBackground?.DrawRect(cardWidth, rowHeight - 3f, 1,
                        new Color(0.70f, 0.81f, 0.98f), new Color(0.26f, 0.39f, 0.55f));
                });
                card.onRollOut.Add(() => {
                    if (nativeSkin != null && !nativeSkin.isDisposed) nativeSkin.alpha = 0.88f;
                    else fallbackBackground?.DrawRect(cardWidth, rowHeight - 3f, 1,
                        new Color(0.32f, 0.42f, 0.53f),
                        new Color(0.16f, 0.22f, 0.30f, 0.96f));
                });
                card.onClick.Add(() => choice.Action());
                content.AddChild(card);
            }
            var scrollbar = new GComponent { name = "StarCompanion_VerticalScrollbar", opaque = true };
            scrollbar.SetXY(width - 30f, 87f);
            scrollbar.SetSize(19f, viewportHeight);
            var trackBg = new GGraph { touchable = false };
            trackBg.DrawRect(19f, viewportHeight, 0, Color.clear, new Color(0.10f, 0.16f, 0.22f));
            scrollbar.AddChild(trackBg);
            var thumb = new GGraph { touchable = false };
            float thumbHeight = Math.Max(35f, Math.Min(viewportHeight,
                viewportHeight * viewportHeight / Math.Max(viewportHeight, contentHeight)));
            thumb.DrawRect(15f, thumbHeight, 0, Color.clear,
                new Color(0.50f, 0.65f, 0.80f));
            thumb.SetXY(2f, 0f);
            scrollbar.AddChild(thumb);
            panel.AddChild(scrollbar);
            _heroGridContent = content;
            _heroGridViewport = viewport;
            _heroGridTrack = scrollbar;
            _heroGridThumb = thumb;
            _heroGridMaxScroll = Math.Max(0f, contentHeight - viewportHeight);
            _heroGridTrackTravel = Math.Max(0f, viewportHeight - thumbHeight);
            UpdateHeroGridScroll(_heroGridScroll);
            viewport.displayObject.onMouseWheel.Add(context => {
                if (context.inputEvent != null) {
                    // 与原生 ScrollPane.SetPosY 相同，正滚轮向列表下方滚动。
                    UpdateHeroGridScroll(_heroGridScroll +
                        Math.Sign(context.inputEvent.mouseWheelDelta) * rowHeight);
                    context.StopPropagation();
                }
            });
            scrollbar.onTouchBegin.Add(OnHeroScrollbarBegin);
            scrollbar.onTouchMove.Add(OnHeroScrollbarMove);
            scrollbar.onTouchEnd.Add(context => _heroGridThumbDragging = false);
            OpenSubMenu(anchor, panel, monsters ? "monster" : "hero");
        }

        private void ChangeHeroSort(int mode, bool toggleOrder = false) {
            if (toggleOrder) _heroSortAscending = !_heroSortAscending;
            else _heroSortMode = mode;
            _heroGridScroll = 0f;
            try {
                _config?.Set("companion.heroSort", _heroSortMode);
                _config?.Set("companion.heroSortAscending", _heroSortAscending);
                _config?.SaveIfDirty();
            } catch (Exception) { /* 当前排序在本次菜单中仍有效。 */ }
            // 原版下拉框的 onChanged 回调里不能立即销毁当前下拉框，
            // 留到下一次更新再刷新，避免弹窗仍在处理鼠标事件时被 Dispose。
            _heroGridRefreshPending = true;
        }

        private void RefreshHeroGridAfterSort() {
            if (!_heroGridRefreshPending) return;
            _heroGridRefreshPending = false;
            if (_submenuKind == "hero" && _menu != null && !_menu.isDisposed &&
                _heroMenuAnchor != null && !_heroMenuAnchor.isDisposed)
                ShowHeroMenu(_heroMenuAnchor, true);
        }

        private void UpdateHeroGridScroll(float offset) {
            _heroGridScroll = Math.Max(0f, Math.Min(_heroGridMaxScroll, offset));
            if (_heroGridContent != null && !_heroGridContent.isDisposed)
                _heroGridContent.SetXY(0f, -_heroGridScroll);
            if (_heroGridThumb != null && !_heroGridThumb.isDisposed)
                _heroGridThumb.SetXY(2f, _heroGridMaxScroll <= 0f ? 0f :
                    _heroGridScroll / _heroGridMaxScroll * _heroGridTrackTravel);
            if (_heroGridViewport == null) return;
            const float rowHeight = 160f;
            int first = Math.Max(0, (int)Math.Floor(_heroGridScroll / rowHeight) - 1);
            int last = (int)Math.Ceiling((_heroGridScroll + _heroGridViewport.height) /
                rowHeight) + 1;
            foreach (HeroPortraitSlot slot in _heroGridPortraits) {
                if (slot.Loader.isDisposed) continue;
                string desired = slot.Row >= first && slot.Row <= last ? slot.Resource : "";
                if (slot.Loader.url != desired) slot.Loader.url = desired;
            }
        }

        private void OnHeroScrollbarBegin(EventContext context) {
            if (_heroGridTrack == null || context.inputEvent == null ||
                context.inputEvent.button != 0) return;
            _heroGridThumbDragging = true;
            _heroGridDragStartY = _heroGridTrack.GlobalToLocal(context.inputEvent.position).y;
            _heroGridDragStartScroll = _heroGridScroll;
            context.CaptureTouch();
        }

        private void OnHeroScrollbarMove(EventContext context) {
            if (!_heroGridThumbDragging || _heroGridTrack == null ||
                context.inputEvent == null || _heroGridTrackTravel <= 0f) return;
            float delta = _heroGridTrack.GlobalToLocal(context.inputEvent.position).y -
                _heroGridDragStartY;
            UpdateHeroGridScroll(_heroGridDragStartScroll +
                delta / _heroGridTrackTravel * _heroGridMaxScroll);
        }

        private void ResetHeroGridReferences() {
            _heroGridViewport = null;
            _heroGridContent = null;
            _heroGridTrack = null;
            _heroGridThumb = null;
            _heroGridPortraits.Clear();
            _heroGridThumbDragging = false;
        }
    }
}
