#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        // 和原版角色面板一致：四列，默认降序，原生 GList 自带 GScrollBar。
        private int _heroSortMode;
        private bool _heroGridRefreshPending;
        private bool _heroSortAscending;
        private GList? _heroGridList;
        private GComponent? _heroGridFallbackContent;
        private float _heroGridScroll;
        private float _heroGridMaxScroll;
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
            float width = Math.Min(746f, Math.Max(395f, page.width - 18f));
            float height = Math.Min(605f, Math.Max(390f, GetMenuViewport(page).height - 12f));
            var panel = MakePopup(monsters ? "选择怪物" : "选择角色", width, height);
            GComponent body = PopupBody(panel);
            if (!monsters) {
                var sortBar = new GComponent {
                    name = "StarCompanion_HeroSortBar", touchable = true
                };
                sortBar.SetXY(12f, 16f);
                sortBar.SetSize(Math.Max(1f, body.width - 24f), 58f);
                body.AddChild(sortBar);
                AddOriginalHeroSortControls(sortBar, sortBar.width);
            }
            // 排序区在正文独占一行，避免标题、卡片与原生下拉按钮交叠。
            float top = monsters ? 12f : 91f;
            float listWidth = body.width - 8f;
            float listHeight = Math.Max(80f, body.height - top - 12f);
            const float gap = 7f;
            const float rowHeight = 204f;
            // 留出原版 GScrollBar 的宽度：它归属于 GList，不另外占一个自绘格。
            float cardWidth = (listWidth - 25f - 3f * gap) / 4f;
            int rows = (choices.Count + 3) / 4;
            _heroGridMaxScroll = Math.Max(0f, rows * rowHeight - listHeight);
            _heroGridPortraits.Clear();
            _cardCheckmarks.Clear();

            GList? list = CreateNativeChoiceList(false);
            _heroGridList = list;
            GComponent? manualContent = null;
            if (list != null) {
                list.name = "StarCompanion_HeroNativeList";
                list.columnCount = 4;
                list.columnGap = (int)gap;
                list.lineGap = (int)gap;
                list.SetXY(4f, top);
                list.SetSize(listWidth, listHeight);
                body.AddChild(list);
            } else {
                // 没有原版资源时仍能选角色，但绝不伪装成 GScrollBar。
                var viewport = new GComponent { name = "StarCompanion_HeroFallbackView", opaque = true };
                viewport.SetXY(4f, top);
                viewport.SetSize(listWidth, listHeight);
                viewport.rootContainer.clipRect = new Rect(0f, 0f, listWidth, listHeight);
                body.AddChild(viewport);
                manualContent = new GComponent { name = "StarCompanion_HeroFallbackItems" };
                manualContent.SetSize(listWidth, Math.Max(listHeight, rows * rowHeight));
                viewport.AddChild(manualContent);
                viewport.displayObject.onMouseWheel.Add(context => {
                    if (context.inputEvent == null) return;
                    UpdateHeroGridScroll(_heroGridScroll +
                        Math.Sign(context.inputEvent.mouseWheelDelta) * rowHeight);
                    context.StopPropagation();
                });
            }
            _heroGridFallbackContent = manualContent;
            for (int i = 0; i < choices.Count; i++) {
                MenuChoice choice = choices[i];
                TextureLoader? portrait;
                GComponent card = BuildChoiceCard(choice,
                    monsters ? "monster" : "hero", cardWidth, rowHeight - gap, out portrait);
                if (list != null) list.AddChild(card);
                else {
                    card.SetXY((i % 4) * (cardWidth + gap), (i / 4) * rowHeight);
                    manualContent!.AddChild(card);
                }
                if (portrait != null && !string.IsNullOrEmpty(choice.Portrait)) {
                    _heroGridPortraits.Add(new HeroPortraitSlot {
                        Loader = portrait, Resource = choice.Portrait!, Row = i / 4
                    });
                }
            }
            if (list?.scrollPane != null) {
                list.EnsureBoundsCorrect();
                list.scrollPane.scrollStep = rowHeight;
                list.scrollPane.onScroll.Add(() => {
                    _heroGridScroll = list.scrollPane.posY;
                    UpdateHeroGridPortraits();
                });
            }
            UpdateHeroGridScroll(_heroGridScroll);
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
            if (_heroGridList != null && !_heroGridList.isDisposed &&
                _heroGridList.scrollPane != null) {
                if (Math.Abs(_heroGridList.scrollPane.posY - _heroGridScroll) > 0.5f)
                    _heroGridList.scrollPane.SetPosY(_heroGridScroll, false);
            } else if (_heroGridFallbackContent != null && !_heroGridFallbackContent.isDisposed)
                _heroGridFallbackContent.SetXY(0f, -_heroGridScroll);
            UpdateHeroGridPortraits();
        }

        private void UpdateHeroGridPortraits() {
            float height = _heroGridList != null && !_heroGridList.isDisposed ?
                _heroGridList.height : Math.Max(80f, GetHeroGridFallbackHeight());
            const float rowHeight = 204f;
            int first = Math.Max(0, (int)Math.Floor(_heroGridScroll / rowHeight) - 1);
            int last = (int)Math.Ceiling((_heroGridScroll + height) / rowHeight) + 1;
            foreach (HeroPortraitSlot slot in _heroGridPortraits) {
                if (slot.Loader.isDisposed) continue;
                string desired = slot.Row >= first && slot.Row <= last ? slot.Resource : "";
                if (slot.Loader.url != desired) slot.Loader.url = desired;
            }
        }

        private float GetHeroGridFallbackHeight() =>
            _heroGridFallbackContent?.parent?.height ?? 250f;

        private void ResetHeroGridReferences() {
            _heroGridList = null;
            _heroGridFallbackContent = null;
            _heroGridPortraits.Clear();
        }
    }
}
