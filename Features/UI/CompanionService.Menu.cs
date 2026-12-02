#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    /// <summary>使用 FairyGUI 的 Popup 栈实现可连续操作的右键菜单与横向图片选择。</summary>
    internal sealed partial class CompanionService {
        private const float RootWidth = 338f;
        private const float MenuRowHeight = 56f;
        private const float MenuRowTop = 26f;
        private const float CardWidth = 145f;
        private const float CardStep = 150f;
        // 菜单和透明关闭层挂回 HomePanel，与 v0.1.1 相同的可见层级。
        // GRoot.ShowPopup 在本游戏主界面可能被其他面板遮挡，不再作为桌宠菜单的承载层。
        private GComponent? _menuDismissLayer;
        private bool _subjectMenuRefreshPending;
        private GComponent? _submenu;
        private GObject? _submenuAnchor;
        private GObject? _heroMenuAnchor;
        private GObject? _giftMenuAnchor;
        private string _submenuKind = "";
        private GComponent? _cardContent;
        private GComponent? _cardViewport;
        private float _cardScroll;
        private float _cardMaxScroll;
        private string _cardScrollKind = "";
        private float _heroScroll;
        private float _skinScroll;
        private float _giftScroll;
        private readonly Dictionary<int, GTextField> _cardCheckmarks = new Dictionary<int, GTextField>();

        private sealed class MenuChoice {
            internal int Id;
            internal string Label = "";
            internal string? Portrait;
            internal SkinStandingPaintingConfigureItem? MonsterSkin;
            internal HeroCardData? Hero;
            internal bool Selected;
            internal Action Action = () => { };
        }

        private static MenuChoice Choice(string text, string? image, Action onClick,
            int id = 0, bool selected = false) => new MenuChoice {
                Id = id, Label = text, Portrait = image, Action = onClick, Selected = selected
            };

        private void OnPetRightClick() {
            if (_menu != null && !_menu.isDisposed && _menu.parent != null) return;
            if (!_nativeUiReady && !_nativeUiFailed) {
                _pendingNativeMenuOpen = true;
                EnsureNativeUi();
                return;
            }
            ShowRootMenu();
        }

        private void ShowRootMenu(Vector2? restoredPosition = null) {
            if (_hero == null && _monster == null) { Tip("桌宠数据尚未就绪。"); return; }
            if (!_nativeUiReady && !_nativeUiFailed) { _pendingNativeMenuOpen = true; EnsureNativeUi(); return; }
            if (_home?.UIObject == null || _home.UIObject.isDisposed) return;
            CloseOtherCompanionMenus();
            CloseMenu();
            // 为最后一项与原版背景底边留出额外空间；向上挪动窗口而非压扁按钮。
            int menuRows = IsMonster ? (IsReferee ? 10 : 9) : 11;
            float menuHeight = PopupHeaderHeight + PopupBottomInset +
                MenuRowTop + menuRows * MenuRowHeight + 24f;
            var menu = MakePopup(CurrentSubjectName(), RootWidth, menuHeight);
            int row = 0;
            _heroMenuAnchor = AddRootCategory(menu, "切换角色", row++, anchor => ShowHeroMenu(anchor));
            AddRootCategory(menu, "切换怪物", row++, anchor => ShowMonsterMenu(anchor));
            if (!IsMonster) AddRootCategory(menu, "切换皮肤", row++, anchor => ShowSkinMenu(anchor));
            AddRootCategory(menu, "播放动作", row++, anchor => OpenActionMenuSafely(anchor, false), diagnose: true);
            if (IsReferee) AddRootCategory(menu, "播放语音", row++, ShowRefereeVoiceMenu);
            AddRootCategory(menu, "导出动作 GIF", row++, anchor => OpenActionMenuSafely(anchor, true), diagnose: true);
            _giftMenuAnchor = null;
            if (!IsMonster) _giftMenuAnchor = AddRootCategory(menu,
                CanGiveGift(_hero) ? "投喂礼物" : "投喂礼物（友情已满或未解锁）",
                row++, anchor => ShowGiftMenu(anchor), CanGiveGift(_hero));
            AddVoiceSwitch(menu, row++);
            AddGlobalVoiceSwitch(menu, row++);
            AddRootCommand(menu, "增加一位桌宠", row++, () => ChangeCompanionCount(1));
            if (_slotIndex > 0) {
                AddRootCommand(menu, "移除当前桌宠", row++, RemoveThisCompanion);
            } else {
                AddRootCommand(menu, "移除最后一位桌宠", row++,
                    () => ChangeCompanionCount(-1), _companionCount > 1);
            }
            AddRootCommand(menu, "重置桌宠位置", row++, ResetPosition);
            // 空白处点击即可关闭，不再占用一行专门的关闭按钮。
            GComponent page = _home.UIObject;
            // 完全透明，但可接收点击：单击首页空白处关闭菜单。放在菜单后面。
            var dismiss = new GComponent {
                name = "StarCompanion_MenuDismiss", opaque = true, touchable = true
            };
            Rect usable = GetMenuViewport(page);
            dismiss.SetSize(usable.width, usable.height);
            dismiss.SetXY(usable.xMin, usable.yMin);
            // 在释放后关闭，避免 Stage 仍持有已经 Dispose 的 TouchBegin 目标。
            dismiss.onClick.Add(CloseMenu);
            dismiss.onRightClick.Add(CloseMenu);
            page.AddChild(dismiss);
            _menuDismissLayer = dismiss;
            ScalePopupToPage(page, menu);
            page.AddChild(menu);
            Vector2 at = restoredPosition ?? page.GlobalToLocal(Stage.inst.touchPosition);
            float visualWidth = menu.width * menu.scaleX;
            float visualHeight = menu.height * menu.scaleY;
            float x = at.x + 12f + visualWidth <= usable.xMax - 6f ? at.x + 12f :
                at.x - visualWidth - 12f;
            menu.SetXY(ClampMenuCoordinate(restoredPosition.HasValue ? at.x : x,
                    usable.xMin, usable.xMax, visualWidth),
                ClampMenuCoordinate(restoredPosition.HasValue ? at.y : at.y - 28f,
                    usable.yMin, usable.yMax, visualHeight));
            _menu = menu;
            AttachMenuDrag(menu);
        }

        private void RefreshRootMenuTitle() {
            if (_menu == null || _menu.isDisposed) return;
            RefreshNativePopupTitle(_menu, CurrentSubjectName());
        }

        private GComponent MakePopup(string title, float width, float height) {
            var popup = CreateOriginalPopupShell(title, width, height);
            // 标题与拖动热区在同一窗口，正文严格位于 PopupBody 之内。
            var header = new GComponent {
                name = "StarCompanion_DragHeader", opaque = true, touchable = true
            };
            header.SetXY(4f, 4f);
            header.SetSize(Math.Max(72f, width - 8f), PopupHeaderHeight - 6f);
            popup.AddChild(header);
            AttachPopupCloseButton(popup);
            return popup;
        }

        private GComponent AddRootCategory(GComponent menu, string label, int index,
            Action<GObject> open, bool enabled = true, bool diagnose = false) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, label + "   ›", 4f, MenuRowTop + MenuRowHeight * index,
                body.width - 8f, MenuRowHeight - 9f, 19);
            if (row is CompanionMenuButton expansion) expansion.SetExpandLabel(label);
            row.touchable = enabled;
            row.grayed = !enabled;
            if (enabled) {
                // 只有点击才切换；悬停只由按钮负责视觉高亮，不能打开或替换子窗口。
                row.onClick.Add(() => {
                    if (diagnose) SdkLog.Info("StarCompanion", "收到菜单点击：" + label);
                    if (_menuDragPressed) {
                        if (diagnose) SdkLog.Warn("StarCompanion", label + "：菜单仍在拖动，暂不打开。");
                        return;
                    }
                    if (ReferenceEquals(_submenuAnchor, row) && _submenu != null &&
                        !_submenu.isDisposed && _submenu.parent != null) {
                        CloseSubMenu();
                        return;
                    }
                    // 先取消旧选择页的临时角色，再根据正式角色构造其他子菜单（皮肤、礼物等）。
                    if (_subjectMenuRefreshPending) {
                        if (diagnose) SdkLog.Warn("StarCompanion", label + "：正在切换桌宠，请在列表刷新后重试。");
                        return;
                    }
                    try {
                        if (_subjectPreview != null) CloseSubMenu();
                        open(row);
                    } catch (Exception ex) {
                        SdkLog.Warn("StarCompanion", "菜单操作失败：" + label + "\n" + ex);
                    }
                });
            }
            return row;
        }

        private void AddRootCommand(GComponent menu, string label, int index,
            Action action, bool enabled = true) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, label, 4f, MenuRowTop + MenuRowHeight * index,
                body.width - 8f, MenuRowHeight - 9f, 19);
            row.touchable = enabled;
            row.grayed = !enabled;
            if (enabled) {
                row.onClick.Add(() => {
                    if (_menuDragPressed) return;
                    CloseSubMenu();
                    action();
                });
            }
        }

        private void AddVoiceSwitch(GComponent menu, int index) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, _individualVoiceEnabled ? "当前桌宠语音：开启" : "当前桌宠语音：关闭",
                4f, MenuRowTop + MenuRowHeight * index, body.width - 8f, MenuRowHeight - 9f, 19);
            row.onClick.Add(() => {
                SetIndividualVoiceEnabled(!_individualVoiceEnabled);
                SetMenuButtonText(row, _individualVoiceEnabled ? "当前桌宠语音：开启" : "当前桌宠语音：关闭");
            });
        }

        private void AddGlobalVoiceSwitch(GComponent menu, int index) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, _voiceEnabled ? "全部语音：开启" : "全部语音：关闭",
                4f, MenuRowTop + MenuRowHeight * index, body.width - 8f, MenuRowHeight - 9f, 19);
            row.onClick.Add(() => {
                SetVoiceEnabled(!_voiceEnabled);
                SetMenuButtonText(row, _voiceEnabled ? "全部语音：开启" : "全部语音：关闭");
            });
        }

        private static void SetMenuButtonText(GComponent row, string text) {
            if (row is CompanionMenuButton button) button.SetCaption(text);
            else row.text = text;
        }

        // 文字与底图位于同一个 GButton 内，事件命中/视觉尺寸一一对应。
        // 不再把邮件按钮缩放成短条后再另行叠加文本。
        private static GComponent AddButton(GComponent parent, string label, float x,
            float y, float width, float height, int fontSize = 18) {
            var button = new CompanionMenuButton(label, width, height,
                Math.Min(22, Math.Max(14, fontSize)));
            button.SetXY(x, y);
            parent.AddChild(button);
            return button;
        }

        private void ShowHeroMenu(GObject anchor, bool refresh = false) {
            if (!refresh && _submenuKind == "hero" && _submenu?.parent != null) return;
            var choices = new List<MenuChoice>();
            foreach (HeroCardData hero in SortedHeroes()) {
                HeroCardData selected = hero;
                var choice = Choice(HeroName(hero) + (hero.IsHas ? "" : "（预览）"),
                    PortraitForHero(hero.standingPainting), () => PreviewHeroChoice(selected),
                    hero.HeroId, !IsMonster && _hero?.HeroId == hero.HeroId);
                choice.Hero = hero;
                choices.Add(choice);
            }
            ShowHeroGridMenu(anchor, choices, preservePreview: refresh);
        }

        private void ShowSkinMenu(GObject anchor) {
            if (_hero == null || (_submenuKind == "skin" && _submenu?.parent != null)) return;
            var choices = new List<MenuChoice>();
            foreach (SkinStandingPaintingConfigureItem skin in AvailableSkins(_hero)) {
                SkinStandingPaintingConfigureItem selected = skin;
                MenuChoice option = Choice(
                    SkinName(skin) + (SkinOwned(skin) ? "" : "（未拥有·仅预览）"),
                    PortraitForSkin(skin), () => {
                        SelectSkin(selected);
                        UpdateCardSelection(selected.ItemID);
                    }, skin.ItemID, skin.ItemID == _savedSkinId);
                // 原生皮肤卡片的图片由升级图专用 TextureLoader 负责，
                // 不再由卡片内部默认的 Ready 高清预览图覆盖。
                choices.Add(option);
            }
            ShowCardMenu(anchor, "选择皮肤", "skin", choices);
        }

        private GComponent? _actionContent;
        private GComponent? _actionViewport;
        private float _actionScroll;
        private float _actionMaxScroll;
        private bool _actionScrollDragging;
        private Vector2 _actionScrollStartPoint;
        private float _actionScrollStartOffset;

        private void ScrollActions(float amount) {
            if (_actionContent == null || _actionContent.isDisposed) return;
            _actionScroll = Math.Max(0f, Math.Min(_actionMaxScroll, _actionScroll + amount));
            if (_actionContent is GList native && native.scrollPane != null)
                native.scrollPane.SetPosY(_actionScroll, false);
            else _actionContent.SetXY(0f, -_actionScroll);
        }

        private string _actionMenuStage = "";
        private GComponent? _actionMenuDraft;
        private List<CompanionAction>? _pendingRefereeVoiceExport;

        private void OpenActionMenuSafely(GObject anchor, bool gif) {
            string title = gif ? "导出动作 GIF" : "播放动作";
            _actionMenuStage = "进入窗口创建方法";
            _actionMenuDraft = null;
            try {
                ShowActionMenu(anchor, gif);
                string kind = gif ? "gif" : "action";
                if (_submenuKind == kind && _submenu != null && !_submenu.isDisposed && _submenu.parent != null) {
                    SdkLog.Info("StarCompanion", title + "窗口已打开：" + _actionMenuStage);
                } else {
                    SdkLog.Warn("StarCompanion", title + "窗口未挂载：" + _actionMenuStage);
                }
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", title + "窗口创建失败，阶段=" + _actionMenuStage + "\n" + ex);
                // 窗口尚未挂载时，GIF 底部控件也可能已部分创建。
                if (gif && _actionMenuDraft != null && !ReferenceEquals(_submenu, _actionMenuDraft)) {
                    try { CloseGifMenu(); }
                    catch (Exception cleanup) { SdkLog.Warn("StarCompanion", "清理未完成的 GIF 窗口失败：" + cleanup); }
                }
                try { CloseSubMenu(); }
                catch (Exception cleanup) { SdkLog.Warn("StarCompanion", "清理未完成的子窗口失败：" + cleanup); }
                Tip(title + "窗口打开失败，请查看控制台日志。");
            } finally {
                GComponent? draft = _actionMenuDraft;
                _actionMenuDraft = null;
                if (draft != null && !ReferenceEquals(_submenu, draft) && !draft.isDisposed) {
                    try { draft.Dispose(); }
                    catch (Exception ex) { SdkLog.Warn("StarCompanion", "释放未挂载的动作窗口失败：" + ex); }
                }
            }
        }

        // 隔离窗口创建入口；可选的语音候选导出不参与菜单构建。
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ShowActionMenu(GObject anchor, bool gif) {
            string kind = gif ? "gif" : "action";
            if (_submenuKind == kind && _submenu?.parent != null) return;
            _actionMenuStage = "关闭旧子窗口";
            CloseSubMenu();
            _actionMenuStage = "读取可用动作";
            List<CompanionAction> actions = AvailableActions(gif);
            _actionMenuStage = "计算窗口布局";
            // 动作超过两列时使用三列按钮，避免 30+ 个动作纵向排成很长的两列。
            const int columns = 3;
            const float rowHeight = 56f;
            int rows = (actions.Count + columns - 1) / columns;
            Rect usable = GetMenuViewport(_home!.UIObject);
            float minWidth = gif ? GifMinimumBodyWidth + PopupSideInset * 2f : 580f;
            float width = Math.Min(gif ? 980f : 860f, Math.Max(minWidth, usable.width - 30f));
            const float actionListTop = 15f;
            const float actionFooterBottom = 10f;
            const float actionFooterGap = 8f;
            float bodyWidth = width - PopupSideInset * 2f;
            float footerHeight = gif ? GifFooterHeight : ActionAppearanceFooterHeight(bodyWidth);
            float fixedHeight = PopupHeaderHeight + PopupBottomInset + actionListTop +
                actionFooterGap + footerHeight + actionFooterBottom;
            // 列表只占实际需要的高度；高度不足时由列表滚动和整窗缩放处理，不裁切底部控件。
            float desiredViewHeight = gif ? Math.Max(90f, Math.Min(8, rows) * rowHeight + 4f)
                : Math.Max(3, Math.Min(8, rows)) * rowHeight + 15f;
            float viewHeight = Math.Max(90f, Math.Min(desiredViewHeight, usable.height - 12f - fixedHeight));
            float height = fixedHeight + viewHeight;
            _actionMenuStage = "创建窗口外框";
            var panel = MakePopup((gif ? "导出动作 GIF（" : "可用动作（") + actions.Count + "）", width, height);
            _actionMenuDraft = panel;
            GComponent body = PopupBody(panel);
            float viewWidth = Math.Max(160f, body.width - 12f);
            float columnWidth = (viewWidth - (columns - 1) * 10f - 28f) / columns;
            _actionMenuStage = "创建动作按钮列表（" + actions.Count + " 项）";
            GList? list = CreateNativeChoiceList(false);
            if (list != null) {
                list.name = "StarCompanion_ActionNativeList";
                list.layout = ListLayoutType.FlowHorizontal;
                list.columnCount = columns;
                list.lineCount = 0;
                list.autoResizeItem = false;
                list.columnGap = 10;
                list.lineGap = 6;
                list.SetXY(3f, actionListTop);
                list.SetSize(viewWidth, viewHeight);
                body.AddChild(list);
                // ScrollPane.viewWidth 已扣除非浮动滚动条；浮动滚动条还需要额外预留。
                float actualView = Math.Min(viewWidth, list.scrollPane.viewWidth);
                float barWidth = list.scrollPane.vtScrollBar?.width ?? 0f;
                float reserved = Math.Max(0f, barWidth - (viewWidth - actualView)) + 14f;
                columnWidth = Math.Max(1f, (actualView - (columns - 1) * 10f - reserved) / columns);
                for (int i = 0; i < actions.Count; i++) {
                    CompanionAction action = actions[i];
                    GComponent button = AddButton(list, action.Name, 0f, 0f,
                        columnWidth, rowHeight - 6f, 20);
                    button.tooltips = _config?.GetBool("companion.exportMissingActionTranslations", false) == true
                        ? action.Clip + "\n" + action.TranslationKey : action.Clip;
                    if (gif) BindGifActionButton(button, action);
                    else button.onClick.Add(() => RequestAnimation(action.Clip, action.Duration));
                }
                _actionContent = list;
                _actionViewport = list;
                list.EnsureBoundsCorrect();
                list.scrollPane.scrollStep = rowHeight;
                list.scrollPane.onScroll.Add(() => _actionScroll = list.scrollPane.posY);
            } else {
                var viewport = new GComponent { name = "StarCompanion_ActionFallbackView", opaque = true };
                viewport.SetXY(3f, actionListTop);
                viewport.SetSize(viewWidth, viewHeight);
                viewport.rootContainer.clipRect = new Rect(0f, 0f, viewWidth, viewHeight);
                body.AddChild(viewport);
                var content = new GComponent { name = "StarCompanion_ActionFallbackItems" };
                content.SetSize(viewWidth, Math.Max(viewHeight, rows * rowHeight));
                viewport.AddChild(content);
                for (int i = 0; i < actions.Count; i++) {
                    CompanionAction action = actions[i];
                    GComponent button = AddButton(content, action.Name,
                        (i % columns) * (columnWidth + 9f), (i / columns) * rowHeight,
                        columnWidth, rowHeight - 6f, 20);
                    button.tooltips = _config?.GetBool("companion.exportMissingActionTranslations", false) == true
                        ? action.Clip + "\n" + action.TranslationKey : action.Clip;
                    if (gif) BindGifActionButton(button, action);
                    else button.onClick.Add(() => RequestAnimation(action.Clip, action.Duration));
                }
                _actionContent = content;
                _actionViewport = viewport;
                viewport.displayObject.onMouseWheel.Add(context => {
                    if (context.inputEvent == null) return;
                    ScrollActions(Math.Sign(context.inputEvent.mouseWheelDelta) * rowHeight);
                    context.StopPropagation();
                });
            }
            if (actions.Count == 0) {
                var note = MakeLabel("动画资源加载中，稍后重新打开", 8f, 8f,
                    body.width - 16f, 30f, 16);
                body.AddChild(note);
            }
            _actionScroll = 0f;
            _actionMaxScroll = Math.Max(0f, rows * rowHeight - viewHeight);
            float footerY = actionListTop + viewHeight + actionFooterGap;
            _actionMenuStage = gif ? "创建 GIF 导出控件" : "创建大小及朝向控件";
            if (gif) BuildGifFooter(body, footerY);
            else BuildActionAppearanceFooter(body, footerY);
            _actionMenuStage = "挂载窗口";
            OpenSubMenu(anchor, panel, kind);
            _actionMenuStage = "动作数=" + actions.Count;
            if (!gif && IsReferee && ReferenceEquals(_submenu, panel) && panel.parent != null) {
                // 下一次更新再执行开发用导出，失败也不会中断这次菜单点击。
                _pendingRefereeVoiceExport = actions;
            }
        }

        private void ShowCardMenu(GObject anchor, string title, string kind, List<MenuChoice> choices) {
            CloseSubMenu();
            float width = Math.Min(675f, Math.Max(390f, GRoot.inst.width - 24f));
            float height = kind == "gift" ? 545f : kind == "skin" ? 421f : 330f;
            var panel = MakePopup(title, width, height);
            GComponent body = PopupBody(panel);
            if (choices.Count == 0) {
                var empty = MakeLabel("暂无可选内容", 10f, 22f, body.width - 20f, 50f, 18);
                body.AddChild(empty);
                OpenSubMenu(anchor, panel, kind);
                return;
            }
            float cardWidth = kind == "skin" ? 172f : 146f;
            float cardStep = cardWidth + 8f;
            float viewWidth = body.width - 86f;
            float viewHeight = kind == "skin" ? 239f : 194f;
            float cardTop = kind == "skin" ? 25f : 6f;
            _cardCheckmarks.Clear();
            // 皮肤与角色使用同款卡片外框，仅复用原生 GList/ScrollPane。
            // 不再把整张 Hero_Com_SkinSelector 的额外框架叠在列表后面。
            GList? list = CreateNativeChoiceList(true);
            GComponent? manualContent = null;
            if (list != null) {
                list.name = "StarCompanion_HorizontalNativeList";
                list.lineCount = 1;
                list.columnGap = (int)(cardStep - cardWidth);
                list.SetXY(43f, cardTop);
                // 给水平 GScrollBar 留出底部空间，不挤占卡片本身。
                list.SetSize(viewWidth, viewHeight + (kind == "skin" ? 23f : 0f));
                body.AddChild(list);
            } else {
                var viewport = new GComponent { name = "StarCompanion_HorizontalFallbackView", opaque = true };
                viewport.SetSize(viewWidth, viewHeight);
                viewport.SetXY(43f, cardTop);
                viewport.rootContainer.clipRect = new Rect(0f, 0f, viewWidth, viewHeight);
                body.AddChild(viewport);
                manualContent = new GComponent { name = "StarCompanion_ScrollContent" };
                manualContent.SetSize(choices.Count * cardStep, viewHeight);
                viewport.AddChild(manualContent);
                _cardViewport = viewport;
                viewport.displayObject.onMouseWheel.Add(context => {
                    if (context.inputEvent == null) return;
                    ScrollCards(Math.Sign(context.inputEvent.mouseWheelDelta) * cardStep);
                    context.StopPropagation();
                });
                viewport.onTouchBegin.Add(OnCardScrollBegin);
                viewport.onTouchMove.Add(OnCardScrollMove);
                viewport.onTouchEnd.Add(OnCardScrollEnd);
            }
            for (int i = 0; i < choices.Count; i++) {
                MenuChoice choice = choices[i];
                TextureLoader? portrait;
                GComponent card = BuildChoiceCard(choice, kind, cardWidth,
                    kind == "skin" ? 227f : 183f,
                    out portrait);
                if (portrait != null) portrait.url = choice.Portrait ?? "";
                if (list != null) list.AddChild(card);
                else {
                    card.SetXY(i * cardStep, 1f);
                    manualContent!.AddChild(card);
                }
            }
            _cardContent = list != null ? (GComponent)list : manualContent;
            _cardViewport = list != null ? (GComponent)list : _cardViewport;
            _cardScrollKind = kind;
            _cardMaxScroll = Math.Max(0f, choices.Count * cardStep - 8f - viewWidth);
            _cardScroll = Math.Min(_cardMaxScroll,
                kind == "hero" ? _heroScroll : kind == "skin" ? _skinScroll : _giftScroll);
            if (list?.scrollPane != null) {
                list.EnsureBoundsCorrect();
                list.scrollPane.scrollStep = cardStep;
                list.scrollPane.SetPosX(_cardScroll, false);
                list.scrollPane.onScroll.Add(() => {
                    _cardScroll = list.scrollPane.posX;
                    SaveCardScrollPosition();
                    UpdateSkinScrollbar();
                });
            } else if (manualContent != null) manualContent.SetXY(-_cardScroll, 0f);
            AddScrollArrow(body, "◀", 3f, cardTop + 70f, () => ScrollCards(-cardStep * 2));
            AddScrollArrow(body, "▶", body.width - 37f, cardTop + 70f,
                () => ScrollCards(cardStep * 2));
            if (kind == "gift") BuildGiftConfirmation(body, body.width);
            if (kind == "skin") ConfigureSkinScrollbar(body, list,
                choices.Count * cardStep, viewWidth, cardTop + viewHeight + 4f);
            OpenSubMenu(anchor, panel, kind);
        }

        private void SaveCardScrollPosition() {
            if (_cardScrollKind == "hero") _heroScroll = _cardScroll;
            else if (_cardScrollKind == "skin") _skinScroll = _cardScroll;
            else if (_cardScrollKind == "gift") _giftScroll = _cardScroll;
        }

        private static GComponent AddScrollArrow(GComponent parent, string label, float x,
            float y, Action action) {
            var button = AddButton(parent, label, x, y, 33f, 43f, 19);
            button.onClick.Add(() => action());
            return button;
        }

        private void UpdateCardSelection(int id) {
            foreach (KeyValuePair<int, GTextField> pair in _cardCheckmarks) {
                if (pair.Value.isDisposed) continue;
                bool selected = pair.Key == id;
                string mark = selected ? "✓" : "";
                if (pair.Value.text == mark) continue;
                pair.Value.text = mark;
                if (pair.Value.parent is GComponent card &&
                    card.GetChild("StarCompanion_CardFrame") is GGraph frame)
                    DrawCardFrame(frame, card.width, card.height, selected, false);
            }
        }

        private void ScrollCards(float delta) {
            if (_cardContent == null || _cardContent.isDisposed) return;
            _cardScroll = Math.Max(0f, Math.Min(_cardMaxScroll, _cardScroll + delta));
            if (_cardContent is GList list && list.scrollPane != null)
                list.scrollPane.SetPosX(_cardScroll, false);
            else _cardContent.SetXY(-_cardScroll, 0f);
            SaveCardScrollPosition();
            UpdateSkinScrollbar();
        }

        private bool _cardScrollPressed;
        private bool _cardScrollDragging;
        private Vector2 _cardScrollStartPointer;
        private float _cardScrollStartOffset;

        private void OnCardScrollBegin(EventContext context) {
            if (context.inputEvent == null || context.inputEvent.button != 0) return;
            _cardScrollPressed = true;
            _cardScrollDragging = false;
            if (_cardViewport == null) return;
            _cardScrollStartPointer = _cardViewport.GlobalToLocal(context.inputEvent.position);
            _cardScrollStartOffset = _cardScroll;
            context.CaptureTouch();
        }

        private void OnCardScrollMove(EventContext context) {
            if (!_cardScrollPressed || context.inputEvent == null || _submenu == null) return;
            if (_cardViewport == null) return;
            float dx = _cardViewport.GlobalToLocal(context.inputEvent.position).x -
                _cardScrollStartPointer.x;
            if (!_cardScrollDragging && Math.Abs(dx) < 10f) return;
            _cardScrollDragging = true;
            ScrollCards(_cardScrollStartOffset - dx - _cardScroll);
        }

        private void OnCardScrollEnd(EventContext context) { _cardScrollPressed = false; }

        private void OpenSubMenu(GObject anchor, GComponent panel, string kind) {
            if (_menu == null || _menu.parent == null || _menu.isDisposed ||
                _home?.UIObject == null || _home.UIObject.isDisposed) {
                panel.Dispose();
                CancelSubjectPreview();
                _subjectPreviewHint = null;
                return;
            }
            GComponent page = _home.UIObject;
            _submenu = panel;
            _submenuKind = kind;
            ScalePopupToPage(page, panel);
            page.AddChild(panel);
            _submenuAnchor = anchor;
            if (anchor is CompanionMenuButton category && !category.isDisposed)
                category.SetActive(true);
            AttachMenuDrag(panel);
            PositionSubMenu();
        }

        private void CloseSubMenu() => CloseSubMenuCore(false);

        private void CloseSubMenuCore(bool preserveSubjectPreview) {
            _pendingRefereeVoiceExport = null;
            if (_submenuKind == "gif") CloseGifMenu();
            if (_submenuKind == "referee_voice") CloseRefereeVoiceMenu();
            if (!preserveSubjectPreview) CancelSubjectPreview();
            _subjectPreviewHint = null;
            ReleaseMonsterPortraits();
            if (_submenuAnchor is CompanionMenuButton category && !category.isDisposed) {
                category.SetActive(false);
                category.SetExpandDirection(true);
            }
            GComponent? panel = _submenu;
            _submenu = null;
            _submenuAnchor = null;
            _submenuKind = "";
            _cardContent = null;
            _cardViewport = null;
            _actionContent = null;
            _actionViewport = null;
            _actionScroll = 0f;
            _actionScrollDragging = false;
            _cardScrollKind = "";
            _cardScrollPressed = false;
            _cardScrollDragging = false;
            _cardCheckmarks.Clear();
            ResetHeroGridReferences();
            ResetSkinScrollbar();
            CloseGiftConfirmation();
            if (panel != null && !panel.isDisposed) {
                try {
                    panel.Dispose();
                } catch (Exception) { /* 主界面退出时根节点可能已释放。 */ }
            }
        }

        // 确认角色/怪物选择后，下一个 Tick 重新构建分类列表；临时预览不走这里。
        // 延迟到本次点击事件派发结束后，避免在卡片 onClick 内销毁触发事件的对象。
        private void RequestSubjectMenuRefresh() {
            if (_menu != null && !_menu.isDisposed && _menu.parent != null)
                _subjectMenuRefreshPending = true;
        }

        private void RefreshSubjectMenuAfterSelection() {
            if (!_subjectMenuRefreshPending) return;
            _subjectMenuRefreshPending = false;
            if (_menu == null || _menu.isDisposed || _menu.parent == null) return;
            Vector2 lastPosition = new Vector2(_menu.x, _menu.y);
            ShowRootMenu(lastPosition);
        }

        private void CloseMenu() {
            _subjectMenuRefreshPending = false;
            CloseSubMenu();
            _heroMenuAnchor = null;
            _giftMenuAnchor = null;
            GComponent? root = _menu;
            _menu = null;
            _menuDragPressed = false;
            if (root != null && !root.isDisposed) {
                try { root.Dispose(); }
                catch (Exception) { /* 避免窗口切换时残留失效引用。 */ }
            }
            GComponent? dismiss = _menuDismissLayer;
            _menuDismissLayer = null;
            if (dismiss != null && !dismiss.isDisposed) {
                try { dismiss.Dispose(); }
                catch (Exception) { /* 窗口已被游戏回收。 */ }
            }
        }

        private void CleanupDismissedMenu() {
            if (_menu != null && (_menu.isDisposed || _menu.parent == null)) CloseMenu();
            else if (_submenu != null && (_submenu.isDisposed || _submenu.parent == null)) CloseSubMenu();
            ConstrainOpenMenuToViewport();
        }

        private sealed class CompanionAction {
            internal string Clip = "";
            internal string Name = "";
            internal string TranslationKey = "";
            internal bool TranslationMissing;
            internal float Duration;
        }

        private List<CompanionAction> AvailableActions(bool forGif = false) {
            var list = new List<CompanionAction>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Animator? animator = _previewAnimator?.animator;
            if (animator == null || _activeRoleAsset == null) return list;
            var clips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
            foreach (AnimationClip clip in CompanionUnityCalls.Clips(animator)) {
                if (clip != null && !string.IsNullOrEmpty(CompanionUnityCalls.Name(clip)))
                    clips[CompanionUnityCalls.Name(clip)] = clip;
            }
            if (_activeRoleAsset.animationClips != null) {
                foreach (AnimationClip clip in _activeRoleAsset.animationClips) {
                    if (clip != null && !string.IsNullOrEmpty(CompanionUnityCalls.Name(clip)))
                        clips[CompanionUnityCalls.Name(clip)] = clip;
                }
            }
            var paramsByName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AnimatorControllerParameter param in CompanionUnityCalls.Parameters(animator)) {
                if (param.type == AnimatorControllerParameterType.Bool ||
                    param.type == AnimatorControllerParameterType.Trigger)
                    paramsByName.Add(param.name);
            }
            bool IsPresent(string name) => paramsByName.Contains(name) || clips.ContainsKey(name) ||
                CompanionUnityCalls.FindState(animator, name) != 0;
            void Add(string name, float defaultDuration = 1.8f, bool force = false) {
                // 睡眠仅从确切的动画片段中识别：某些通用控制器虽含 Sleep
                // 参数，但该角色实际并未配置专属睡眠片段。
                if (!forGif && (name.Equals("Vomit", StringComparison.OrdinalIgnoreCase) ||
                    name.IndexOf("Vomit", StringComparison.OrdinalIgnoreCase) >= 0)) return;
                if (!forGif && name == "Sleep") {
                    bool hasSleepClip = false;
                    foreach (string assetName in clips.Keys) {
                        if (assetName.IndexOf("Sleep", StringComparison.OrdinalIgnoreCase) >= 0) {
                            hasSleepClip = true;
                            break;
                        }
                    }
                    if (!hasSleepClip) return;
                }
                if (!force && !IsPresent(name)) return;
                if (!seen.Add(name)) return;
                float duration = clips.TryGetValue(name, out AnimationClip value) ?
                    Math.Max(0.3f, CompanionUnityCalls.ClipLength(value)) : defaultDuration;
                // 名称恢复为易读的动作名，但不同片段保留区别；
                // UI 的中文名不参与资源查找，真正播放使用原始 Clip。
                string title = ActionLocalization.Resolve(name, _hero?.HeroId ?? 0,
                    _monster?.Id ?? 0, _skin?.ItemID ?? 0, out string key, out bool missing);
                list.Add(new CompanionAction { Clip = name, Name = title,
                    TranslationKey = key, TranslationMissing = missing, Duration = duration });
            }

            // 仅展示控制器、独立动画片段或当前皮肤战斗资源确实提供的动作。
            Add("Idle", 0f);
            Add("Show");
            Add("Walk", 2f);
            string[] known = { "Walk-Back", "Attack", "Dodge", "Hit", "Hit_01", "Hit_02",
                "Die", "Dead", "Talent", "Talenting", "Cheer", "Eat", "Cry", "Lose",
                "Hospitalized", "Sleep", "Electricshock", "Vomit" };
            foreach (string name in known) {
                bool battle = (name == "Attack" || name == "Dodge" || name == "Hit" ||
                    name == "Die") && FindBattleAnimation(name) != null;
                Add(name, 1.8f, battle);
            }
            // 直接片段也可通过独立 PlayableGraph 播放；不把没有实际资源的动作硬塞进列表。
            var extras = new List<string>(clips.Keys);
            extras.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string name in extras) {
                if (name.Length == 0 || name.StartsWith("__", StringComparison.Ordinal)) continue;
                Add(name);
            }
            // 对应角色本身的 Bool/Trigger 动作；排除引擎默认的基础状态控制参数。
            foreach (string name in paramsByName) {
                if (name == "Speed" || name == "Moving" || name == "IsGrounded" ||
                    (!forGif && name.IndexOf("Vomit", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                Add(name);
            }
            // 可选导出只记录实际访问的动作，不扫描或提前加载全部角色资源。
            if (_config?.GetBool("companion.exportMissingActionTranslations", false) == true) {
                var missing = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (CompanionAction action in list)
                    if (action.TranslationMissing) missing[action.TranslationKey] = action.Clip;
                ActionLocalization.ExportMissing((_rootCompanion ?? this)._rosterStore?.FilePath, missing);
            }
            return list;
        }

    }
}
