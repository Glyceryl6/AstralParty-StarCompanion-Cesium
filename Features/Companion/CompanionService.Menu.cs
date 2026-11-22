#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using GameLogic;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    /// <summary>模仿原生深色浮动菜单，用纯 FairyGUI 组件绘制，不依赖不稳定的活动资源。</summary>
    internal sealed partial class CompanionService {
        private const float MenuWidth = 395f;
        private const float RowHeight = 76f;
        private const int MenuPageSize = 4;
        private sealed class MenuChoice {
            internal string Label = "";
            internal string? Portrait;
            internal Action Action = () => { };
        }

        private void OnPetRightClick() => ShowRootMenu();
        private void OnPetClick() => RequestAnimation("Cheer", 1.1f);

        private void ShowRootMenu() {
            if (_hero == null) { Tip("角色数据尚未就绪。"); return; }
            ShowMenu("星伴桌宠", new List<MenuChoice> {
                Choice("切换角色", null, ShowHeroMenu),
                Choice("切换皮肤", null, ShowSkinMenu),
                Choice("播放动作", null, ShowActionMenu),
                Choice("投喂礼物", null, ShowGiftMenu),
                Choice("重置桌宠位置", null, ResetPosition),
                Choice("关闭菜单", null, CloseMenu),
            });
        }

        private void ShowHeroMenu() {
            var list = new List<MenuChoice>();
            foreach (HeroCardData hero in AvailableHeroes()) {
                HeroCardData chosen = hero;
                list.Add(Choice((hero.HeroId == _savedHeroId ? "✓ " : "") + HeroName(hero) +
                        (hero.IsHas ? "" : "（未拥有，仅预览）"),
                    PortraitForHero(hero.standingPainting), () => { SelectHero(chosen, true); CloseMenu(); }));
            }
            ShowMenu("选择角色", list, 0, ShowRootMenu);
        }

        private void ShowSkinMenu() {
            if (_hero == null) return;
            var list = new List<MenuChoice>();
            foreach (SkinStandingPaintingConfigureItem skin in AvailableSkins(_hero)) {
                SkinStandingPaintingConfigureItem selected = skin;
                list.Add(Choice((_savedSkinId == skin.ItemID ? "✓ " : "") + SkinName(skin),
                    PortraitForSkin(skin), () => { SelectSkin(selected); CloseMenu(); }));
            }
            ShowMenu("选择皮肤", list, 0, ShowRootMenu);
        }

        private void ShowActionMenu() {
            var list = new List<MenuChoice>();
            AddAction(list, "待机 / 防御准备", "Idle", 0f);
            AddAction(list, "入场", "Show", 1.8f);
            AddAction(list, "走路", "Walk", 2.0f);
            AddAction(list, "受伤", "Hit", 1.2f);
            AddAction(list, "负面事件 / 失落", "Cry", 2f);
            AddAction(list, "使用技能", "Talent", 2.2f);
            AddAction(list, "攻击", "Attack", 1.5f);
            AddAction(list, "闪避", "Dodge", 1.2f);
            AddAction(list, "欢呼", "Cheer", 1.6f);
            AddAction(list, "进食", "Eat", 1.8f);
            AddAction(list, "负面事件 / 触电", "Electricshock", 1.7f);
            AddAction(list, "负面事件 / 呕吐", "Vomit", 1.6f);
            ShowMenu("选择动作", list, 0, ShowRootMenu);
        }

        private void AddAction(List<MenuChoice> list, string label, string clip, float seconds) {
            list.Add(Choice(label, null, () => { RequestAnimation(clip, seconds); CloseMenu(); }));
        }

        private static MenuChoice Choice(string text, string? image, Action onClick) =>
            new MenuChoice { Label = text, Portrait = image, Action = onClick };

        private void ShowMenu(string title, List<MenuChoice> choices, int page = 0, Action? goBack = null) {
            CloseMenu();
            if (_home?.UIObject == null || _home.UIObject.isDisposed || _host == null) return;
            if (choices.Count == 0) choices.Add(Choice("这里暂无可选内容", null, () => { }));
            int pageCount = Math.Max(1, (choices.Count + MenuPageSize - 1) / MenuPageSize);
            page = Math.Max(0, Math.Min(page, pageCount - 1));
            int start = page * MenuPageSize;
            int end = Math.Min(start + MenuPageSize, choices.Count);
            int rowCount = end - start + (goBack != null ? 1 : 0) +
                (page > 0 ? 1 : 0) + (page < pageCount - 1 ? 1 : 0);
            float height = 47 + rowCount * RowHeight + 8;
            var menu = new GComponent { name = "StarCompanion_Menu", opaque = true };
            menu.SetSize(MenuWidth, height);
            var bg = new GGraph { name = "MenuBackground", touchable = false };
            bg.DrawRect(MenuWidth, height, 2,
                new Color(0.58f, 0.54f, 0.41f, 0.97f), new Color(0.11f, 0.15f, 0.2f, 0.97f));
            menu.AddChild(bg);
            GTextField heading = MakeLabel(title, 18, 8, MenuWidth - 40, 33, 21);
            heading.touchable = false;
            menu.AddChild(heading);
            int row = 0;
            for (int i = start; i < end; i++) AddRow(menu, choices[i], row++);
            if (page > 0) {
                int previous = page - 1;
                AddRow(menu, Choice("◀ 上一页  (" + (page + 1) + "/" + pageCount + ")", null,
                    () => ShowMenu(title, choices, previous, goBack)), row++);
            }
            if (page < pageCount - 1) {
                int next = page + 1;
                AddRow(menu, Choice("下一页 ▶  (" + (page + 1) + "/" + pageCount + ")", null,
                    () => ShowMenu(title, choices, next, goBack)), row++);
            }
            if (goBack != null) AddRow(menu, Choice("‹ 返回上一级", null, goBack), row++);
            _home.UIObject.AddChild(menu);
            float menuX = Math.Max(8f, Math.Min(_home.UIObject.width - MenuWidth - 8f,
                _host.x - MenuWidth + 52f));
            float menuY = Math.Max(8f, Math.Min(_home.UIObject.height - height - 8f,
                _host.y + _host.height - height));
            menu.SetXY(menuX, menuY);
            _menu = menu;
        }

        private static void AddRow(GComponent menu, MenuChoice choice, int index) {
            float y = 46f + index * RowHeight;
            var row = new GComponent { opaque = true, touchable = true };
            row.SetXY(8f, y);
            row.SetSize(MenuWidth - 16f, RowHeight - 3f);
            var background = new GGraph { touchable = false };
            background.DrawRect(MenuWidth - 16f, RowHeight - 3f, 1,
                new Color(0.38f, 0.42f, 0.48f, 0.65f),
                index % 2 == 0 ? new Color(0.18f, 0.24f, 0.31f, 0.96f) :
                    new Color(0.16f, 0.21f, 0.28f, 0.96f));
            row.AddChild(background);
            float textX = 14f;
            if (!string.IsNullOrEmpty(choice.Portrait)) {
                // 原生角色/皮肤列表分别使用 GetCharacterPhoto/GetCharacterReady。
                // 动态创建 GLoader 必须先设置大小、加入 UI，再设 url，否则图片可能不显示。
                var portraitBg = new GGraph { touchable = false };
                portraitBg.SetXY(5f, 3f);
                portraitBg.DrawRect(67f, RowHeight - 10f, 1,
                    new Color(0.3f, 0.38f, 0.44f, 0.8f),
                    new Color(0.08f, 0.12f, 0.16f, 0.75f));
                row.AddChild(portraitBg);
                var portrait = new GLoader { fill = FillType.Scale, touchable = false };
                portrait.SetSize(64f, RowHeight - 12f);
                portrait.SetXY(6f, 5f);
                row.AddChild(portrait);
                portrait.url = choice.Portrait!;
                textX = 80f;
            }
            var text = MakeLabel(choice.Label, textX, 16, row.width - textX - 5, 45, 17);
            text.touchable = false;
            row.AddChild(text);
            row.onClick.Add(() => choice.Action());
            menu.AddChild(row);
        }

        private void CloseMenu() {
            GComponent? menu = _menu;
            _menu = null;
            if (menu != null && !menu.isDisposed) {
                try { menu.Dispose(); }
                catch (Exception) { /* 正在关闭主界面。 */ }
            }
        }
    }
}
