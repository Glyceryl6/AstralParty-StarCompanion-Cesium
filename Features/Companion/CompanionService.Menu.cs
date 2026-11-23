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
        private const float RootWidth = 228f;
        private const float MenuRowHeight = 43f;
        private const float CardWidth = 145f;
        private const float CardStep = 150f;
        // 菜单和透明关闭层挂回 HomePanel，与 v0.1.1 相同的可见层级。
        // GRoot.ShowPopup 在本游戏主界面可能被其他面板遮挡，不再作为桌宠菜单的承载层。
        private GComponent? _menuDismissLayer;
        private GComponent? _submenu;
        private GObject? _submenuAnchor;
        private GObject? _heroMenuAnchor;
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
            var menu = MakePopup(CurrentSubjectName(), RootWidth, IsMonster ? 443f : 529f);
            int row = 0;
            _heroMenuAnchor = AddRootCategory(menu, "切换角色", row++, anchor => ShowHeroMenu(anchor));
            AddRootCategory(menu, "切换怪物", row++, anchor => ShowMonsterMenu(anchor));
            if (!IsMonster) AddRootCategory(menu, "切换皮肤", row++, anchor => ShowSkinMenu(anchor));
            AddRootCategory(menu, "播放动作", row++, anchor => ShowActionMenu(anchor));
            if (!IsMonster) AddRootCategory(menu,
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
            // 原版窗体和所有操作内容共用 popup (0,0) 原点，避免 Window.contentPane
            // 单独平移后与按钮、标题形成两套互相错位的 UI。
            var popup = CreateOriginalPopupShell(title, width, height);
            var header = new GComponent {
                name = "StarCompanion_DragHeader", opaque = true, touchable = true
            };
            header.SetXY(2f, 2f);
            header.SetSize(Math.Max(72f, width - 56f), 38f);
            popup.AddChild(header);
            if (popup.GetChild("StarCompanion_OriginalMessageBoxWindow") == null) {
                var text = MakeLabel(title, 12f, 8f, width - 62f, 29f, 17);
                text.name = "StarCompanion_FallbackTitle";
                text.touchable = false;
                popup.AddChild(text);
            }
            return popup;
        }

        private GComponent AddRootCategory(GComponent menu, string label, int index,
            Action<GObject> open, bool enabled = true) {
            var row = AddButton(menu, label + "   ›", 9f, 45f + MenuRowHeight * index,
                menu.width - 18f, MenuRowHeight - 3f, 17);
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
            var row = AddButton(menu, label, 9f, 45f + MenuRowHeight * index,
                menu.width - 18f, MenuRowHeight - 3f, 17);
            row.touchable = enabled;
            row.grayed = !enabled;
            if (enabled) {
                row.onRollOver.Add(() => { if (!_menuDragPressed) CloseSubMenu(); });
                row.onClick.Add(() => action());
            }
        }

        private void AddVoiceSwitch(GComponent menu, int index) {
            var row = AddButton(menu, _individualVoiceEnabled ? "当前桌宠语音：开启" : "当前桌宠语音：关闭",
                9f, 45f + MenuRowHeight * index, menu.width - 18f, MenuRowHeight - 3f, 17);
            row.onRollOver.Add(() => { if (!_menuDragPressed) CloseSubMenu(); });
            row.onClick.Add(() => {
                SetIndividualVoiceEnabled(!_individualVoiceEnabled);
                SetMenuButtonText(row, _individualVoiceEnabled ? "当前桌宠语音：开启" : "当前桌宠语音：关闭");
            });
        }

        private void AddGlobalVoiceSwitch(GComponent menu, int index) {
            var row = AddButton(menu, _voiceEnabled ? "全部语音：开启" : "全部语音：关闭",
                9f, 45f + MenuRowHeight * index, menu.width - 18f, MenuRowHeight - 3f, 17);
            row.onRollOver.Add(() => { if (!_menuDragPressed) CloseSubMenu(); });
            row.onClick.Add(() => {
                SetVoiceEnabled(!_voiceEnabled);
                SetMenuButtonText(row, _voiceEnabled ? "全部语音：开启" : "全部语音：关闭");
            });
        }

        private static void SetMenuButtonText(GComponent row, string text) {
            if (row is GButton nativeButton) nativeButton.title = text;
            else if (row.GetChild("StarCompanion_FallbackButtonText") is GTextField label)
                label.text = text;
        }

        private static GComponent AddButton(GComponent parent, string label, float x,
            float y, float width, float height, int fontSize = 17) {
            // 使用可交互的原生 GButton（包含原生悬停/按下状态），不再把 GButton
            // 当成不会响应事件的背景贴片叠在自绘按钮下面。
            GButton? button = null;
            if (_nativeUiReady) {
                try {
                    button = UIPackage.CreateObject("Hero", "Hero_Button_UpgradeOperate") as GButton;
                    if (button == null || button.width <= 1f || button.height <= 1f) {
                        button?.Dispose();
                        button = null;
                    }
                } catch (Exception) {
                    if (button != null && button.parent == null && !button.isDisposed)
                        button.Dispose();
                    button = null;
                }
            }
            if (button != null) {
                // 以原按钮高度为缩放基准，水平加宽采用 FairyGUI 布局，
                // 避免同时拉扁背景与字形。
                float factor = height / button.height;
                button.SetSize(width / factor, button.height);
                button.SetScale(factor, factor);
                button.SetXY(x, y);
                button.name = "StarCompanion_OriginalButton";
                button.title = label;
                button.titleFontSize = Math.Max(12,
                    (int)Math.Round(fontSize / Math.Max(0.1f, factor)));
                parent.AddChild(button);
                return button;
            }
            // 原版包未能加载时仅作为兜底，不能再额外叠加第二套可点击按钮。
            var row = new GComponent {
                name = "StarCompanion_FallbackButton", opaque = true, touchable = true
            };
            row.SetSize(width, height);
            row.SetXY(x, y);
            var background = new GGraph { touchable = false };
            background.DrawRect(width, height, 1,
                new Color(0.46f, 0.57f, 0.69f), new Color(0.18f, 0.25f, 0.33f));
            row.AddChild(background);
            var textField = MakeLabel(label, 10f, Math.Max(2f, (height - 27f) * 0.5f),
                width - 20f, 27f, fontSize);
            textField.name = "StarCompanion_FallbackButtonText";
            textField.touchable = false;
            row.AddChild(textField);
            row.onRollOver.Add(() => background.DrawRect(width, height, 1,
                new Color(0.75f, 0.85f, 1f), new Color(0.28f, 0.43f, 0.60f)));
            row.onRollOut.Add(() => background.DrawRect(width, height, 1,
                new Color(0.46f, 0.57f, 0.69f), new Color(0.18f, 0.25f, 0.33f)));
            parent.AddChild(row);
            return row;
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
            _actionContent.SetXY(0f, -_actionScroll);
        }

        private void ShowActionMenu(GObject anchor) {
            if (_submenuKind == "action" && _submenu?.parent != null) return;
            CloseSubMenu();
            // 每个角色/怪物按其已加载的 Animator 参数、动画片段和人物战斗轨道列出动作。
            // 没有 Sleep 等资源的对象不会看到对应按钮。
            List<CompanionAction> actions = AvailableActions();
            const int columns = 3;
            const float itemWidth = 147f;
            const float itemHeight = 44f;
            float width = columns * itemWidth + 35f;
            int rows = (actions.Count + columns - 1) / columns;
            float viewportHeight = Math.Max(itemHeight, Math.Min(6, Math.Max(1, rows)) * itemHeight);
            float height = 56f + viewportHeight + 55f;
            var panel = MakePopup("可用动作（" + actions.Count + "）", width, height);
            var viewport = new GComponent { name = "StarCompanion_ActionList", opaque = true };
            viewport.SetSize(width - 42f, viewportHeight);
            viewport.SetXY(9f, 51f);
            viewport.rootContainer.clipRect = new Rect(0f, 0f, viewport.width, viewport.height);
            panel.AddChild(viewport);
            var content = new GComponent { name = "StarCompanion_ActionItems" };
            content.SetSize(viewport.width, Math.Max(viewportHeight, rows * itemHeight));
            viewport.AddChild(content);
            for (int i = 0; i < actions.Count; i++) {
                CompanionAction action = actions[i];
                var button = AddButton(content, action.Name, (i % columns) * itemWidth,
                    (i / columns) * itemHeight, itemWidth - 5f, itemHeight - 4f, 15);
                button.tooltips = action.Clip;
                button.onClick.Add(() => RequestAnimation(action.Clip, action.Duration));
            }
            if (actions.Count == 0) {
                var pending = MakeLabel("动画资源加载中，稍后重新打开此列表", 12f, 6f,
                    viewport.width - 24f, 32f, 16);
                content.AddChild(pending);
            }
            _actionContent = content;
            _actionViewport = viewport;
            _actionScroll = 0f;
            _actionMaxScroll = Math.Max(0f, rows * itemHeight - viewportHeight);
            viewport.displayObject.onMouseWheel.Add(context => {
                if (context.inputEvent == null) return;
                ScrollActions(Math.Sign(context.inputEvent.mouseWheelDelta) * itemHeight);
                context.StopPropagation();
            });
            viewport.onTouchBegin.Add(context => {
                if (context.inputEvent == null || context.inputEvent.button != 0) return;
                _actionScrollDragging = true;
                _actionScrollStartPoint = viewport.GlobalToLocal(context.inputEvent.position);
                _actionScrollStartOffset = _actionScroll;
                context.CaptureTouch();
            });
            viewport.onTouchMove.Add(context => {
                if (!_actionScrollDragging || context.inputEvent == null) return;
                float dy = viewport.GlobalToLocal(context.inputEvent.position).y -
                    _actionScrollStartPoint.y;
                ScrollActions(_actionScrollStartOffset - dy - _actionScroll);
            });
            viewport.onTouchEnd.Add(() => _actionScrollDragging = false);
            var close = AddButton(panel, "关闭动作列表", 10f, height - 48f, width - 20f, 37f, 16);
            close.onClick.Add(CloseSubMenu);
            OpenSubMenu(anchor, panel, "action");
        }

        private void ShowCardMenu(GObject anchor, string title, string kind, List<MenuChoice> choices) {
            CloseSubMenu();
            float width = Math.Min(610f, Math.Max(330f, GRoot.inst.width - 24f));
            float height = kind == "gift" ? 475f : kind == "skin" ? 282f : 270f;
            var panel = MakePopup(title, width, height);
            if (choices.Count == 0) {
                var empty = MakeLabel("暂无可选内容", 24f, 95f, width - 40f, 48f, 18);
                panel.AddChild(empty);
                OpenSubMenu(anchor, panel, kind);
                return;
            }
            var viewport = new GComponent { name = "StarCompanion_HorizontalList", opaque = true };
            float viewWidth = width - 90f;
            viewport.SetSize(viewWidth, 186f);
            viewport.SetXY(45f, 48f);
            // FairyGUI 原生裁剪容器，不依靠逐页替换项目。
            viewport.rootContainer.clipRect = new Rect(0f, 0f, viewWidth, 186f);
            panel.AddChild(viewport);
            var content = new GComponent { opaque = false, name = "StarCompanion_ScrollContent" };
            content.SetSize(choices.Count * CardStep, 186f);
            viewport.AddChild(content);
            _cardCheckmarks.Clear();
            for (int i = 0; i < choices.Count; i++) {
                MenuChoice choice = choices[i];
                var card = new GComponent { name = "StarCompanion_Card", opaque = true, touchable = true };
                card.SetSize(CardWidth, 181f);
                card.SetXY(i * CardStep, 1f);
                GButton? nativeCard = AddNativeCardSkin(card, CardWidth, 181f, kind);
                if (nativeCard == null) {
                    var back = new GGraph { touchable = false };
                    back.DrawRect(CardWidth, 181f, 1,
                        new Color(0.37f, 0.42f, 0.48f),
                        new Color(0.14f, 0.20f, 0.27f, 0.96f));
                    card.AddChild(back);
                }
                if (!string.IsNullOrEmpty(choice.Portrait)) {
                    // 游戏 TextureLoader 才能正确解析升级立绘及怪物 Bust 外部资源。
                    var portrait = new TextureLoader {
                        fill = FillType.Scale, align = AlignType.Center,
                        verticalAlign = VertAlignType.Middle, touchable = false
                    };
                    portrait.SetXY(5f, 4f);
                    portrait.SetSize(135f, 138f);
                    card.AddChild(portrait);
                    portrait.url = choice.Portrait!;
                }
                var check = MakeLabel(choice.Selected ? "✓" : "", 8f, 5f, 26f, 29f, 22);
                check.touchable = false;
                card.AddChild(check);
                _cardCheckmarks[choice.Id] = check;
                var text = MakeLabel(choice.Label, 6f, 147f, 134f, 30f, 14);
                text.touchable = false;
                card.AddChild(text);
                card.tooltips = choice.Label;
                card.onRollOver.Add(() => {
                    if (nativeCard != null && !nativeCard.isDisposed) nativeCard.alpha = 1f;
                });
                card.onRollOut.Add(() => {
                    if (nativeCard != null && !nativeCard.isDisposed) nativeCard.alpha = 0.88f;
                });
                card.onClick.Add(() => {
                    if (_cardScrollDragging) return;
                    choice.Action();
                });
                content.AddChild(card);
            }
            AddScrollArrow(panel, "◀", 6f, 104f, () => ScrollCards(-CardStep * 2));
            AddScrollArrow(panel, "▶", width - 39f, 104f,
                () => ScrollCards(CardStep * 2));
            if (kind != "skin") {
                var foot = MakeLabel("选择后可继续操作", 46f, 238f, width - 70f, 27f, 13);
                foot.touchable = false;
                panel.AddChild(foot);
            }
            _cardContent = content;
            _cardViewport = viewport;
            _cardScrollKind = kind;
            _cardMaxScroll = Math.Max(0f, choices.Count * CardStep - 5f - viewWidth);
            _cardScroll = Math.Min(_cardMaxScroll,
                kind == "hero" ? _heroScroll : kind == "skin" ? _skinScroll : _giftScroll);
            content.SetXY(-_cardScroll, 0f);
            if (kind == "gift") BuildGiftConfirmation(panel, width);
            if (kind == "skin") BuildSkinScrollbar(panel, viewWidth, choices.Count * CardStep);
            viewport.displayObject.onMouseWheel.Add(context => {
                if (context.inputEvent != null) {
                    // 与 FairyGUI ScrollPane 一致：正滚轮增大滚动位置。
                    ScrollCards(Math.Sign(context.inputEvent.mouseWheelDelta) * CardStep);
                    context.StopPropagation();
                }
            });
            viewport.onTouchBegin.Add(OnCardScrollBegin);
            viewport.onTouchMove.Add(OnCardScrollMove);
            viewport.onTouchEnd.Add(OnCardScrollEnd);
            OpenSubMenu(anchor, panel, kind);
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
            _cardContent.SetXY(-_cardScroll, 0f);
            UpdateSkinScrollbarThumb();
            if (_cardScrollKind == "hero") _heroScroll = _cardScroll;
            else if (_cardScrollKind == "skin") _skinScroll = _cardScroll;
            else if (_cardScrollKind == "gift") _giftScroll = _cardScroll;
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
