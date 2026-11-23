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
        private void OnPetClick() => RequestAnimation("Cheer", 1.1f);

        private void ShowRootMenu() {
            if (_hero == null) { Tip("角色数据尚未就绪。"); return; }
            if (!_nativeUiReady && !_nativeUiFailed) { _pendingNativeMenuOpen = true; EnsureNativeUi(); return; }
            if (_home?.UIObject == null || _home.UIObject.isDisposed) return;
            CloseOtherCompanionMenus();
            CloseMenu();
            var menu = MakePopup(HeroDisplayName(_hero), RootWidth, 486f);
            int row = 0;
            AddRootCategory(menu, "切换角色", row++, anchor => ShowHeroMenu(anchor));
            AddRootCategory(menu, "切换皮肤", row++, anchor => ShowSkinMenu(anchor));
            AddRootCategory(menu, "播放动作", row++, anchor => ShowActionMenu(anchor));
            AddRootCategory(menu,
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
            if (_hero == null || _menu == null || _menu.isDisposed || _menu.numChildren < 2)
                return;
            if (_menu.GetChildAt(1) is GComponent header && header.numChildren > 0 &&
                header.GetChildAt(0) is GTextField title && !title.isDisposed)
                title.text = HeroDisplayName(_hero);
            RefreshNativePopupTitle(_menu, HeroDisplayName(_hero));
        }

        private GComponent MakePopup(string title, float width, float height) {
            // 使用 FairyGUI.Window + 游戏完整的 MessageBoxWindow 内容资源。
            // 菜单仍挂在 HomePanel 层级，保证它位于底部功能栏上方的可用区域。
            var menu = new Window { name = "StarCompanion_NativePopupWindow",
                opaque = true, touchable = true };
            GComponent? nativeWindow = CreateOriginalPopupShell(menu, title, width, height);
            if (nativeWindow != null) menu.contentPane = nativeWindow;
            else {
                // 只有原版资源尚不可用时，才退回简化外观以保证功能可操作。
                var fallback = new GComponent { name = "StarCompanion_FallbackChrome", touchable = false };
                fallback.SetSize(width, height);
                var bg = new GGraph { touchable = false };
                bg.DrawRect(width, height, 1, new Color(0.60f, 0.67f, 0.75f),
                    new Color(0.09f, 0.13f, 0.18f, 0.98f));
                fallback.AddChild(bg);
                menu.AddChild(fallback);
            }
            menu.SetSize(width, height);
            // 标题栏作为唯一的菜单拖动手柄，避免与列表滚动和子菜单按钮争夺事件。
            var header = new GComponent { name = "StarCompanion_DragHeader", opaque = true, touchable = true };
            header.SetXY(1f, 1f);
            // 右侧按原版关闭按钮的实际宽度预留命中区域。
            float headerWidth = width - 45f;
            if (nativeWindow is UIMessageBoxWindow original &&
                original.bottom is UICom_PopUpWindow_Bottom nativeBottom)
                headerWidth = Math.Max(85f, width - nativeBottom.closeButton.width - 18f);
            header.SetSize(headerWidth, 40f);
            var titleText = MakeLabel(title, 12f, 7f, headerWidth - 12f, 29f, 19);
            titleText.touchable = false;
            titleText.visible = nativeWindow == null; // 原版窗口自带标题文字
            header.AddChild(titleText);
            menu.AddChild(header);
            return menu;
        }

        private void AddRootCategory(GComponent menu, string label, int index,
            Action<GObject> open, bool enabled = true) {
            var row = AddButton(menu, label + "   ›", 9f, 45f + MenuRowHeight * index,
                menu.width - 18f, MenuRowHeight - 3f, 17);
            row.touchable = enabled;
            row.grayed = !enabled;
            if (enabled) {
                row.onRollOver.Add(() => { if (!_menuDragPressed) open(row); });
                row.onClick.Add(() => open(row));
            }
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
                if (row.GetChildAt(1) is GTextField text && !text.isDisposed)
                    text.text = _individualVoiceEnabled ? "当前桌宠语音：开启" : "当前桌宠语音：关闭";
            });
        }

        private void AddGlobalVoiceSwitch(GComponent menu, int index) {
            var row = AddButton(menu, _voiceEnabled ? "全部语音：开启" : "全部语音：关闭",
                9f, 45f + MenuRowHeight * index, menu.width - 18f, MenuRowHeight - 3f, 17);
            row.onRollOver.Add(() => { if (!_menuDragPressed) CloseSubMenu(); });
            row.onClick.Add(() => {
                SetVoiceEnabled(!_voiceEnabled);
                if (row.GetChildAt(1) is GTextField text && !text.isDisposed)
                    text.text = _voiceEnabled ? "全部语音：开启" : "全部语音：关闭";
            });
        }

        private static GComponent AddButton(GComponent parent, string label, float x,
            float y, float width, float height, int fontSize = 17) {
            var row = new GComponent { name = "StarCompanion_Option", opaque = true, touchable = true };
            row.SetSize(width, height);
            row.SetXY(x, y);
            var backdrop = new GComponent { name = "StarCompanion_NativeButtonSkin", touchable = false };
            backdrop.SetSize(width, height);
            backdrop.rootContainer.clipRect = new Rect(0f, 0f, width, height);
            var background = new GGraph { touchable = false };
            background.DrawRect(width, height, 1, new Color(0.29f, 0.36f, 0.45f, 0.9f),
                new Color(0.17f, 0.23f, 0.30f, 0.97f));
            backdrop.AddChild(background);
            GButton? nativeSkin = CreateNativeButtonSkin(width, height);
            if (nativeSkin != null) backdrop.AddChild(nativeSkin);
            row.AddChild(backdrop);
            var text = MakeLabel(label, 12f, Math.Max(4f, (height - 27f) * 0.5f),
                width - 20f, 29f, fontSize);
            text.touchable = false;
            row.AddChild(text);
            // 所有动作和列表操作复用相同的悬停高亮；离开后还原，不依赖 GButton 资源。
            row.onRollOver.Add(() => {
                if (row.isDisposed || !row.touchable) return;
                if (nativeSkin != null && !nativeSkin.isDisposed) nativeSkin.alpha = 1f;
                background.DrawRect(width, height, 1,
                    new Color(0.56f, 0.72f, 0.91f, 1f),
                    new Color(0.27f, 0.42f, 0.59f, 1f));
            });
            row.onRollOut.Add(() => {
                if (row.isDisposed) return;
                if (nativeSkin != null && !nativeSkin.isDisposed) nativeSkin.alpha = 0.85f;
                background.DrawRect(width, height, 1,
                    new Color(0.29f, 0.36f, 0.45f, 0.9f),
                    new Color(0.17f, 0.23f, 0.30f, 0.97f));
            });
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

        private void ShowActionMenu(GObject anchor) {
            if (_submenuKind == "action" && _submenu?.parent != null) return;
            // 可点击任意次数；动作执行不销毁列表，保持与 Windows 子菜单一致的交互。
            CloseSubMenu();
            var actions = new (string Name, string Clip, float Seconds)[] {
                ("待机 / 防御准备", "Idle", 0f), ("入场", "Show", 1.8f),
                ("走路", "Walk", 2f), ("向后走", "Walk-Back", 2f),
                ("受伤", "Hit", 1.3f), ("失落", "Cry", 1.8f),
                ("使用技能", "Talent", 2.1f), ("攻击", "Attack", 1.6f),
                ("闪避", "Dodge", 1.2f), ("死亡", "Die", 2.7f),
                ("住院", "Hospitalized", 2.3f), ("睡眠", "Sleep", 2.4f),
                ("欢呼", "Cheer", 1.6f), ("进食", "Eat", 1.8f),
                ("触电", "Electricshock", 1.7f), ("呕吐", "Vomit", 1.6f)
            };
            const int columns = 3;
            const float itemWidth = 147f;
            const float itemHeight = 43f;
            float width = columns * itemWidth + 22f;
            int rows = (actions.Length + columns - 1) / columns;
            float height = 55f + rows * itemHeight + 49f;
            var panel = MakePopup("播放动作（选择后菜单保持打开）", width, height);
            for (int i = 0; i < actions.Length; i++) {
                var action = actions[i];
                var button = AddButton(panel, action.Name, 10f + i % columns * itemWidth,
                    51f + i / columns * itemHeight, itemWidth - 5f, itemHeight - 4f, 15);
                button.onClick.Add(() => RequestAnimation(action.Clip, action.Seconds));
            }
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
                var back = new GGraph { touchable = false };
                back.DrawRect(CardWidth, 181f, 1, new Color(0.37f, 0.42f, 0.48f, 1f),
                    new Color(0.14f, 0.20f, 0.27f, 0.96f));
                card.AddChild(back);
                if (!string.IsNullOrEmpty(choice.Portrait)) {
                    // 动态创建的普通 GLoader 不会走本游戏 TextureManager 的外部资源加载器。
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
