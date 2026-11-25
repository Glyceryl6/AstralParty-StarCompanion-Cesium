#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using FairyGUI;
using GameLogic;
using UI;

namespace StarCompanion.Features.Companion {
    /// <summary>
    /// 仅在原版角色图鉴/角色面板的选择页显示完整角色列表。
    /// 不修改 HeroCardLogic.GetHeroCards 的行为，避免影响对局选人等业务。
    /// 原版 HeroPanel 把筛选后的角色保存在私有 heroCards 中，故仅在面板
    /// 已创建时替换该显示列表；不解锁任何账号角色。
    /// </summary>
    internal static class HeroPanelVisibility {
        private static HeroPanel? _updatedPanel;
        private static HeroPanel? _failedPanel;
        private static FieldInfo? _cardsField;

        internal static void Update() {
            if (!UIManager.hasInstance) {
                _updatedPanel = null;
                _failedPanel = null;
                return;
            }
            HeroPanel? panel = UIManager.inst.currentPanel as HeroPanel;
            if (panel == null) {
                _updatedPanel = null;
                _failedPanel = null;
                return;
            }
            if (ReferenceEquals(panel, _updatedPanel) || ReferenceEquals(panel, _failedPanel)) return;
            if (!(panel.UIObject is UIHeroPanel ui) || ui.com_HeroList?.list_Hero == null)
                return;
            try {
                var logic = GameLogicManager.inst?.heroCard;
                if (logic == null) return;
                if (_cardsField == null)
                    _cardsField = typeof(HeroPanel).GetField("heroCards",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                if (_cardsField == null) { _failedPanel = panel; return; }
                var visible = _cardsField.GetValue(panel) as List<HeroCardData>;
                if (visible == null) return;
                List<HeroCardData>? all = logic.GetHeroCards(false);
                if (all == null) return;
                all.RemoveAll(h => h == null || h.InfoConfig == null || h.standingPainting == null);
                if (all.Count <= visible.Count) { _updatedPanel = panel; return; }

                int index = ui.com_HeroList.list_Hero.selectedIndex;
                int selectedId = index >= 0 && index < visible.Count ? visible[index].HeroId : 0;
                int sortMode = ui.com_HeroSort?.selectedIndex ?? 0;
                bool ascending = ui.Btn_sort?.sort?.selectedIndex == 0;
                switch (sortMode) {
                    case 1: all.Sort((a, b) => logic.CompareToLVAndExp(a, b, ascending)); break;
                    case 2: all.Sort((a, b) => logic.CompareToPve(a, b, ascending)); break;
                    default: all.Sort((a, b) => logic.CompareTo(a, b, ascending)); break;
                }

                _cardsField.SetValue(panel, all);
                GList list = ui.com_HeroList.list_Hero;
                list.numItems = all.Count;
                int newIndex = selectedId == 0 ? 0 : all.FindIndex(h => h.HeroId == selectedId);
                list.selectedIndex = Math.Max(0, newIndex);
                _updatedPanel = panel;
            } catch (Exception) {
                // AOT 裁剪/游戏更新导致私有字段不可访问时，只跳过原版面板增强；
                // 不能因为显示更多角色让原版角色面板反复抛错。
                _failedPanel = panel;
            }
        }
    }
}
