#nullable enable
using System;
using FairyGUI;
using Tools;
using UI;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        // 优先实例化角色面板使用的同一 Hero 包控件及其皮肤；仅资源未就绪时绘制后备按钮。
        private void AddOriginalHeroSortControls(GComponent parent, float width) {
            GComboBox? combo = null;
            GButton? order = null;
            try {
                combo = UIPackage.CreateObject("Hero", "Hero_Com_ComboBox") as GComboBox;
                order = UIPackage.CreateObject("Hero", "Hero_Btn_Sort") as GButton;
                if (combo != null && order != null) {
                    combo.SetXY(10f, 46f);
                    combo.SetSize(231f, 35f);
                    combo.items = new string[] {
                        1070001.GetLocal(UIStringType.GUI),
                        1070002.GetLocal(UIStringType.GUI),
                        1070003.GetLocal(UIStringType.GUI)
                    };
                    combo.values = new[] { "0", "1", "2" };
                    combo.selectedIndex = _heroSortMode;
                    combo.onChanged.Add(() => ChangeHeroSort(combo.selectedIndex));
                    parent.AddChild(combo);
                    order.SetXY(width - 80f, 46f);
                    order.SetSize(65f, 35f);
                    Controller? controller = order.Controllers.Count > 1 ? order.GetControllerAt(1) : null;
                    if (controller != null) controller.selectedIndex = _heroSortAscending ? 0 : 1;
                    order.tooltips = _heroSortAscending ? "升序" : "降序";
                    order.onClick.Add(() => ChangeHeroSort(_heroSortMode, true));
                    parent.AddChild(order);
                    return;
                }
            } catch (Exception) { /* Hero UI 包尚未完成注册，使用等效控件。 */ }
            if (combo != null && combo.parent == null && !combo.isDisposed) combo.Dispose();
            if (order != null && order.parent == null && !order.isDisposed) order.Dispose();
            string[] names = { "默认", "友情等级", "PVE 等级" };
            for (int i = 0; i < names.Length; i++) {
                int mode = i;
                float buttonWidth = (width - 134f) / 3f;
                var button = AddButton(parent, (_heroSortMode == i ? "✓ " : "") + names[i],
                    10f + i * (buttonWidth + 4f), 46f, buttonWidth, 35f, 14);
                button.onClick.Add(() => ChangeHeroSort(mode));
            }
            var direction = AddButton(parent, _heroSortAscending ? "升序 ↑" : "降序 ↓",
                width - 112f, 46f, 100f, 35f, 14);
            direction.onClick.Add(() => ChangeHeroSort(_heroSortMode, true));
        }
    }
}
