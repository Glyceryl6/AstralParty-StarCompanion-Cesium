#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    /// <summary>使用 FairyGUI 的 Popup 栈实现可连续操作的右键菜单与横向图片选择。</summary>
    internal sealed partial class CompanionService {
        private const float RootWidth = 305f;
        private const float MenuRowHeight = 49f;
        private const float CardWidth = 145f;
        private const float CardStep = 150f;
        // 菜单和透明关闭层挂回 HomePanel，与 v0.1.1 相同的可见层级。
        // GRoot.ShowPopup 在本游戏主界面可能被其他面板遮挡，不再作为桌宠菜单的承载层。
        private GComponent? _menuDismissLayer;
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
        private void OnPetClick() {
            if (!IsMonster) { RequestAnimation("Cheer", 1.1f); return; }
            // 怪物不一定有欢呼：左键也从其真实存在的片段里挑一个动作。
            foreach (CompanionAction action in AvailableActions()) {
                if (action.Clip == "Idle") continue;
                RequestAnimation(action.Clip, action.Duration);
                return;
            }
        }

        private void ShowRootMenu() {
            if (_hero == null && _monster == null) { Tip("桌宠数据尚未就绪。"); return; }
            if (!_nativeUiReady && !_nativeUiFailed) { _pendingNativeMenuOpen = true; EnsureNativeUi(); return; }
            if (_home?.UIObject == null || _home.UIObject.isDisposed) return;
            CloseOtherCompanionMenus();
            CloseMenu();
            // 菜单高度按实际条目数计算，避免最后的按钮绘制到窗口背景以外。
            var menu = MakePopup(CurrentSubjectName(), RootWidth,
                PopupHeaderHeight + PopupBottomInset + (IsMonster ? 9 : 11) * MenuRowHeight + 12f);
            int row = 0;
            _heroMenuAnchor = AddRootCategory(menu, "切换角色", row++, anchor => ShowHeroMenu(anchor));
            AddRootCategory(menu, "切换怪物", row++, anchor => ShowMonsterMenu(anchor));
            if (!IsMonster) AddRootCategory(menu, "切换皮肤", row++, anchor => ShowSkinMenu(anchor));
            AddRootCategory(menu, "播放动作", row++, anchor => ShowActionMenu(anchor));
            _giftMenuAnchor = null;
            if (!IsMonster) _giftMenuAnchor = AddRootCategory(menu,
                CanGiveGift(_hero) ? "投喂礼物" : "投喂礼物（已满级或未解锁）",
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
            AddRootCategory(menu, "大小与朝向", row++, anchor => ShowAppearanceMenu(anchor));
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
            Vector2 at = page.GlobalToLocal(Stage.inst.touchPosition);
            float visualWidth = menu.width * menu.scaleX;
            float visualHeight = menu.height * menu.scaleY;
            float x = at.x + 12f + visualWidth <= usable.xMax - 6f ? at.x + 12f :
                at.x - visualWidth - 12f;
            menu.SetXY(ClampMenuCoordinate(x, usable.xMin, usable.xMax, visualWidth),
                ClampMenuCoordinate(at.y - 28f, usable.yMin, usable.yMax, visualHeight));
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
            header.SetSize(Math.Max(72f, width - 65f), 38f);
            popup.AddChild(header);
            return popup;
        }

        private GComponent AddRootCategory(GComponent menu, string label, int index,
            Action<GObject> open, bool enabled = true) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, label + "   ›", 4f, 4f + MenuRowHeight * index,
                body.width - 8f, MenuRowHeight - 4f, 19);
            row.touchable = enabled;
            row.grayed = !enabled;
            if (enabled) {
                row.onRollOver.Add(() => { if (!_menuDragPressed) open(row); });
                row.onClick.Add(() => open(row));
            }
            return row;
        }

        private void AddRootCommand(GComponent menu, string label, int index,
            Action action, bool enabled = true) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, label, 4f, 4f + MenuRowHeight * index,
                body.width - 8f, MenuRowHeight - 4f, 19);
            row.touchable = enabled;
            row.grayed = !enabled;
            if (enabled) {
                row.onRollOver.Add(() => { if (!_menuDragPressed) CloseSubMenu(); });
                row.onClick.Add(() => action());
            }
        }

        private void AddVoiceSwitch(GComponent menu, int index) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, _individualVoiceEnabled ? "当前桌宠语音：开启" : "当前桌宠语音：关闭",
                4f, 4f + MenuRowHeight * index, body.width - 8f, MenuRowHeight - 4f, 19);
            row.onRollOver.Add(() => { if (!_menuDragPressed) CloseSubMenu(); });
            row.onClick.Add(() => {
                SetIndividualVoiceEnabled(!_individualVoiceEnabled);
                SetMenuButtonText(row, _individualVoiceEnabled ? "当前桌宠语音：开启" : "当前桌宠语音：关闭");
            });
        }

        private void AddGlobalVoiceSwitch(GComponent menu, int index) {
            GComponent body = PopupBody(menu);
            var row = AddButton(body, _voiceEnabled ? "全部语音：开启" : "全部语音：关闭",
                4f, 4f + MenuRowHeight * index, body.width - 8f, MenuRowHeight - 4f, 19);
            row.onRollOver.Add(() => { if (!_menuDragPressed) CloseSubMenu(); });
            row.onClick.Add(() => {
                SetVoiceEnabled(!_voiceEnabled);
                SetMenuButtonText(row, _voiceEnabled ? "全部语音：开启" : "全部语音：关闭");
            });
        }

        private static void SetMenuButtonText(GComponent row, string text) {
            if (row.GetChild("StarCompanion_ButtonCaption") is GTextField caption)
                caption.text = text;
            // 原生按钮只负责状态和背景，文字始终由顶层 caption 管理。
            if (row.GetChild("StarCompanion_ButtonArt") is GButton native) {
                native.title = "";
                native.selectedTitle = "";
            }
        }

        // 原版 Mail.btn_All 是一枚非常扁的长按钮，强行 SetSize(width,height)
        // 只会把包内装饰/文字变形。根据来源组件的原始宽高比选择合适的按钮，
        // 只使用等比缩放；比例明显不合适时采用圆角占位，绝不绘制扁平的长条。
        private static GButton? CreateFittedNativeButton(float width, float height,
            out float artWidth, out float artHeight) {
            artWidth = artHeight = 0f;
            if (!_nativeUiReady) return null;
            GButton? best = null;
            float bestScore = float.MaxValue;
            string?[] urls = { _nativePopupButtonUrl, UIHero_Button_UpgradeOperate.URL,
                _nativeActionButtonUrl };
            foreach (string? url in urls) {
                if (string.IsNullOrEmpty(url)) continue;
                GButton? candidate = null;
                try { candidate = UIPackage.CreateObjectFromURL(url) as GButton; }
                catch (Exception) { /* 缺失资源继续检查其它原生按钮。 */ }
                if (candidate == null) continue;
                if (candidate.width < 2f || candidate.height < 2f) {
                    candidate.Dispose();
                    continue;
                }
                float fit = Math.Min(width / candidate.width, height / candidate.height);
                float drawnWidth = candidate.width * fit;
                float drawnHeight = candidate.height * fit;
                // 要求视觉高度达到按钮区域的 78%，避免 Mail 的扁长底图。
                float score = (height - drawnHeight) / height +
                    (width - drawnWidth) / width * 0.22f;
                if (score < bestScore) {
                    if (best != null) best.Dispose();
                    best = candidate;
                    bestScore = score;
                    artWidth = drawnWidth;
                    artHeight = drawnHeight;
                } else candidate.Dispose();
            }
            if (best == null || artHeight < height * 0.78f) {
                if (best != null) best.Dispose();
                return null;
            }
            return best;
        }

        private static void HidePrefabCaptions(GComponent component) {
            for (int i = 0; i < component.numChildren; i++) {
                GObject child = component.GetChildAt(i);
                if (child is GTextField field) field.visible = false;
                else if (child is GComponent nested) HidePrefabCaptions(nested);
            }
        }

        private static GComponent AddButton(GComponent parent, string label, float x,
            float y, float width, float height, int fontSize = 18) {
            var hit = new GComponent {
                name = "StarCompanion_Button", opaque = true, touchable = true
            };
            hit.SetSize(width, height);
            hit.SetXY(x, y);
            float artWidth, artHeight;
            GButton? native = CreateFittedNativeButton(width, height, out artWidth, out artHeight);
            if (native != null) {
                native.name = "StarCompanion_ButtonArt";
                float factor = Math.Min(width / native.width, height / native.height);
                native.SetScale(factor, factor);
                native.SetXY((width - artWidth) * 0.5f, (height - artHeight) * 0.5f);
                native.title = "";
                native.selectedTitle = "";
                HidePrefabCaptions(native);
                hit.AddChild(native);
            } else {
                // 圆角形状仅用于不存在合适原版按钮的情况；尺寸与交互区域一致。
                float radius = Math.Min(19f, height * 0.5f);
                var background = new GGraph {
                    name = "StarCompanion_ButtonBackground", touchable = false
                };
                background.DrawRoundRect(width, height,
                    new Color(0.95f, 0.21f, 0.55f, 1f),
                    new[] { radius, radius, radius, radius });
                hit.AddChild(background);
                hit.onRollOver.Add(() => background.DrawRoundRect(width, height,
                    new Color(1f, 0.41f, 0.70f, 1f),
                    new[] { radius, radius, radius, radius }));
                hit.onRollOut.Add(() => background.DrawRoundRect(width, height,
                    new Color(0.95f, 0.21f, 0.55f, 1f),
                    new[] { radius, radius, radius, radius }));
            }
            var caption = MakeLabel(label, 6f, 0f, Math.Max(1f, width - 12f), height,
                Math.Min(22, Math.Max(14, fontSize)));
            caption.name = "StarCompanion_ButtonCaption";
            caption.autoSize = AutoSizeType.None;
            caption.align = AlignType.Center;
            caption.verticalAlign = VertAlignType.Middle;
            caption.singleLine = true;
            caption.touchable = false;
            hit.AddChild(caption);
            parent.AddChild(hit);
            return hit;
        }

        private void ShowHeroMenu(GObject anchor, bool refresh = false) {
            if (!refresh && _submenuKind == "hero" && _submenu?.parent != null) return;
            var choices = new List<MenuChoice>();
            foreach (HeroCardData hero in SortedHeroes()) {
                HeroCardData selected = hero;
                choices.Add(Choice(HeroName(hero) + (hero.IsHas ? "" : "（预览）"),
                    PortraitForHero(hero.standingPainting), () => {
                        SelectHero(selected, true);
                        UpdateCardSelection(selected.HeroId);
                    }, hero.HeroId, hero.HeroId == _savedHeroId));
            }
            ShowHeroGridMenu(anchor, choices);
        }

        private void ShowSkinMenu(GObject anchor) {
            if (_hero == null || (_submenuKind == "skin" && _submenu?.parent != null)) return;
            var choices = new List<MenuChoice>();
            foreach (SkinStandingPaintingConfigureItem skin in AvailableSkins(_hero)) {
                SkinStandingPaintingConfigureItem selected = skin;
                choices.Add(Choice(SkinName(skin) + (SkinOwned(skin) ? "" : "（未拥有·仅预览）"),
                    PortraitForSkin(skin), () => {
                    SelectSkin(selected);
                    UpdateCardSelection(selected.ItemID);
                }, skin.ItemID, skin.ItemID == _savedSkinId));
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

        private void ShowActionMenu(GObject anchor) {
            if (_submenuKind == "action" && _submenu?.parent != null) return;
            CloseSubMenu();
            List<CompanionAction> actions = AvailableActions();
            // 动作超过两列时使用三列按钮，避免 30+ 个动作纵向排成很长的两列。
            const int columns = 3;
            const float rowHeight = 52f;
            int rows = (actions.Count + columns - 1) / columns;
            float width = 692f;
            float height = Math.Min(690f, PopupHeaderHeight + PopupBottomInset +
                Math.Max(3, Math.Min(10, rows)) * rowHeight + 62f);
            var panel = MakePopup("可用动作（" + actions.Count + "）", width, height);
            GComponent body = PopupBody(panel);
            float viewHeight = body.height - 50f;
            float viewWidth = body.width - 7f;
            float columnWidth = (viewWidth - (columns - 1) * 10f) / columns;
            GList? list = CreateNativeChoiceList(false);
            if (list != null) {
                list.name = "StarCompanion_ActionNativeList";
                list.columnCount = columns;
                list.layout = ListLayoutType.FlowHorizontal;
                list.autoResizeItem = false;
                list.columnGap = 10;
                list.lineGap = 6;
                list.SetXY(3f, 4f);
                list.SetSize(viewWidth, viewHeight);
                body.AddChild(list);
                for (int i = 0; i < actions.Count; i++) {
                    CompanionAction action = actions[i];
                    GComponent button = AddButton(list, action.Name, 0f, 0f,
                        columnWidth, rowHeight - 6f, 17);
                    button.tooltips = action.Clip;
                    button.onClick.Add(() => RequestAnimation(action.Clip, action.Duration));
                }
                _actionContent = list;
                _actionViewport = list;
                list.EnsureBoundsCorrect();
                list.scrollPane.scrollStep = rowHeight;
                list.scrollPane.onScroll.Add(() => _actionScroll = list.scrollPane.posY);
            } else {
                var viewport = new GComponent { name = "StarCompanion_ActionFallbackView", opaque = true };
                viewport.SetXY(3f, 4f);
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
                        columnWidth, rowHeight - 6f, 17);
                    button.tooltips = action.Clip;
                    button.onClick.Add(() => RequestAnimation(action.Clip, action.Duration));
                }
                _actionContent = content;
                _actionViewport = viewport;
                viewport.onMouseWheel.Add(context => {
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
            var close = AddButton(body, "关闭动作列表", 5f, body.height - 44f,
                body.width - 10f, 39f, 16);
            close.onClick.Add(CloseSubMenu);
            OpenSubMenu(anchor, panel, "action");
        }

        private void ShowCardMenu(GObject anchor, string title, string kind, List<MenuChoice> choices) {
            CloseSubMenu();
            float width = Math.Min(675f, Math.Max(390f, GRoot.inst.width - 24f));
            float height = kind == "gift" ? 545f : 330f;
            var panel = MakePopup(title, width, height);
            GComponent body = PopupBody(panel);
            if (choices.Count == 0) {
                var empty = MakeLabel("暂无可选内容", 10f, 22f, body.width - 20f, 50f, 18);
                body.AddChild(empty);
                OpenSubMenu(anchor, panel, kind);
                return;
            }
            const float cardWidth = 146f;
            const float cardStep = 154f;
            float viewWidth = body.width - 86f;
            const float viewHeight = 194f;
            _cardCheckmarks.Clear();
            GList? list = CreateNativeChoiceList(true);
            GComponent? manualContent = null;
            if (list != null) {
                list.name = "StarCompanion_HorizontalNativeList";
                list.lineCount = 1;
                list.columnGap = (int)(cardStep - cardWidth);
                list.SetXY(43f, 6f);
                list.SetSize(viewWidth, viewHeight);
                body.AddChild(list);
            } else {
                var viewport = new GComponent { name = "StarCompanion_HorizontalFallbackView", opaque = true };
                viewport.SetSize(viewWidth, viewHeight);
                viewport.SetXY(43f, 6f);
                viewport.rootContainer.clipRect = new Rect(0f, 0f, viewWidth, viewHeight);
                body.AddChild(viewport);
                manualContent = new GComponent { name = "StarCompanion_ScrollContent" };
                manualContent.SetSize(choices.Count * cardStep, viewHeight);
                viewport.AddChild(manualContent);
                _cardViewport = viewport;
                viewport.onMouseWheel.Add(context => {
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
                GComponent card = BuildChoiceCard(choice, kind, cardWidth, 183f, out portrait);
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
                });
            } else if (manualContent != null) manualContent.SetXY(-_cardScroll, 0f);
            AddScrollArrow(body, "◀", 3f, 76f, () => ScrollCards(-cardStep * 2));
            AddScrollArrow(body, "▶", body.width - 37f, 76f,
                () => ScrollCards(cardStep * 2));
            if (kind == "gift") BuildGiftConfirmation(body, body.width);
            // 原版横向列表自带 ScrollPane.hzScrollBar (GScrollBar)，不再画一个假滑条。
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
            foreach (KeyValuePair<int, GTextField> pair in _cardCheckmarks)
                if (!pair.Value.isDisposed) pair.Value.text = pair.Key == id ? "✓" : "";
        }

        private void ScrollCards(float delta) {
            if (_cardContent == null || _cardContent.isDisposed) return;
            _cardScroll = Math.Max(0f, Math.Min(_cardMaxScroll, _cardScroll + delta));
            if (_cardContent is GList list && list.scrollPane != null)
                list.scrollPane.SetPosX(_cardScroll, false);
            else _cardContent.SetXY(-_cardScroll, 0f);
            SaveCardScrollPosition();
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
                return;
            }
            GComponent page = _home.UIObject;
            _submenu = panel;
            _submenuKind = kind;
            ScalePopupToPage(page, panel);
            page.AddChild(panel);
            _submenuAnchor = anchor;
            AttachMenuDrag(panel);
            PositionSubMenu();
        }

        private void CloseSubMenu() {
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

        private void CloseMenu() {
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
    }
}
