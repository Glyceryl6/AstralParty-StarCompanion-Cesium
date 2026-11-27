#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 常规桌面尺寸显示四列；窄屏下减少列数，避免裁切并保持卡片可读。
        private const float HeroGridRowHeight = 252f;
        private const float HeroGridGap = 5f;
        private int _heroGridColumns = 4;
        // 默认降序，优先使用原版 GList 和滚动条。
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

        private void ShowHeroGridMenu(GObject anchor, List<MenuChoice> choices, bool monsters = false,
            bool preservePreview = false) {
            CloseSubMenuCore(preservePreview);
            if (_home?.UIObject == null || _home.UIObject.isDisposed) {
                CancelSubjectPreview(false);
                return;
            }
            if (monsters) BeginMonsterPortraitMode();
            GComponent page = _home.UIObject;
            Rect usable = GetMenuViewport(page);
            float width = Math.Min(958f, Math.Max(390f, usable.width - 18f));
            float height = Math.Min(686f, Math.Max(390f, usable.height - 12f));
            var panel = MakePopup(monsters ? "选择怪物" : "选择角色", width, height);
            GComponent body = PopupBody(panel);
            if (!monsters) {
                var sortBar = new GComponent {
                    name = "StarCompanion_HeroSortBar", touchable = true
                };
                sortBar.SetXY(12f, 16f);
                sortBar.SetSize(Math.Max(1f, body.width - 24f), 72f);
                body.AddChild(sortBar);
                AddOriginalHeroSortControls(sortBar, sortBar.width);
            }
            // 排序区在正文独占一行，避免标题、卡片与原生下拉按钮交叠。
            float top = monsters ? 12f : 104f;
            float listWidth = body.width - 8f;
            // 底部独立确认区不参与列表滚动。
            float listHeight = Math.Max(80f, body.height - top - 62f);
            _heroGridColumns = width >= 860f ? 4 : width >= 650f ? 3 : 2;
            float cardWidth = (listWidth - 20f - (_heroGridColumns - 1) * HeroGridGap)
                / _heroGridColumns;
            int rows = (choices.Count + _heroGridColumns - 1) / _heroGridColumns;
            _heroGridMaxScroll = Math.Max(0f, rows * HeroGridRowHeight - listHeight);
            _heroGridPortraits.Clear();
            _monsterPortraitRequests.Clear();
            _cardCheckmarks.Clear();

            GList? list = CreateNativeChoiceList(false);
            _heroGridList = list;
            GComponent? manualContent = null;
            if (list != null) {
                list.name = "StarCompanion_HeroNativeList";
                list.columnCount = _heroGridColumns;
                list.columnGap = (int)HeroGridGap;
                list.lineGap = (int)HeroGridGap;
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
                manualContent.SetSize(listWidth, Math.Max(listHeight, rows * HeroGridRowHeight));
                viewport.AddChild(manualContent);
                viewport.displayObject.onMouseWheel.Add(context => {
                    if (context.inputEvent == null) return;
                    UpdateHeroGridScroll(_heroGridScroll +
                        Math.Sign(context.inputEvent.mouseWheelDelta) * HeroGridRowHeight);
                    context.StopPropagation();
                });
            }
            _heroGridFallbackContent = manualContent;
            for (int i = 0; i < choices.Count; i++) {
                MenuChoice choice = choices[i];
                TextureLoader? portrait;
                GComponent card = BuildChoiceCard(choice,
                    monsters ? "monster" : "hero", cardWidth, HeroGridRowHeight - HeroGridGap, out portrait);
                if (list != null) list.AddChild(card);
                else {
                    card.SetXY((i % _heroGridColumns) * (cardWidth + HeroGridGap),
                        (i / _heroGridColumns) * HeroGridRowHeight);
                    manualContent!.AddChild(card);
                }
                if (portrait != null && !string.IsNullOrEmpty(choice.Portrait)) {
                    _heroGridPortraits.Add(new HeroPortraitSlot {
                        Loader = portrait, Resource = choice.Portrait!, Row = i / _heroGridColumns
                    });
                } else if (portrait != null && monsters && choice.MonsterSkin != null) {
                    _monsterPortraitRequests.Add(new MonsterPortraitRequest {
                        Loader = portrait, Skin = choice.MonsterSkin,
                        MonsterId = choice.Id, Row = i / _heroGridColumns
                    });
                }
            }
            if (list?.scrollPane != null) {
                list.EnsureBoundsCorrect();
                list.scrollPane.scrollStep = HeroGridRowHeight;
                list.scrollPane.onScroll.Add(() => {
                    _heroGridScroll = list.scrollPane.posY;
                    UpdateHeroGridPortraits();
                });
            }
            AddSubjectPreviewFooter(body);
            UpdateHeroGridScroll(_heroGridScroll);
            OpenSubMenu(anchor, panel, monsters ? "monster" : "hero");
            if (monsters) {
                PrimeMonsterPortraitCache();
                PumpMonsterPortraitQueue();
            }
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
            int visibleFirst = Math.Max(0, (int)Math.Floor(_heroGridScroll / HeroGridRowHeight));
            int visibleLast = Math.Max(visibleFirst,
                (int)Math.Ceiling((_heroGridScroll + height) / HeroGridRowHeight) - 1);
            // 普通角色仍使用原来的可见范围懒加载；怪物也仅在可视行附近创建冻结动画实例。
            int first = Math.Max(0, visibleFirst - 1);
            int last = visibleLast + 2;
            foreach (HeroPortraitSlot slot in _heroGridPortraits) {
                if (slot.Loader.isDisposed) continue;
                string desired = slot.Row >= first && slot.Row <= last ? slot.Resource : "";
                if (slot.Loader.url != desired) slot.Loader.url = desired;
            }
            SetMonsterPortraitViewport(visibleFirst, visibleLast);
        }

        private float GetHeroGridFallbackHeight() =>
            _heroGridFallbackContent?.parent?.height ?? 250f;

        private void ResetHeroGridReferences() {
            _heroGridList = null;
            _heroGridFallbackContent = null;
            _heroGridPortraits.Clear();
            _monsterPortraitRequests.Clear();
        }
    }
}
