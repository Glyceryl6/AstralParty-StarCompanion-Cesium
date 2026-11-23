#nullable enable
using System;
using FairyGUI;
using Tools;
using UI;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private void AddOriginalHeroSortControls(GComponent parent, float width) {
            // 原版控件有自己的背景尺寸和动画：必须等 Hero 包加载完，
            // 只用等比例缩放，绝不使用 SetSize(231,35) 压扁资源。
            if (_nativeUiReady) {
                GComboBox? combo = null;
                GButton? order = null;
                try {
                    combo = UIPackage.CreateObject("Hero", "Hero_Com_ComboBox") as GComboBox;
                    order = UIPackage.CreateObject("Hero", "Hero_Btn_Sort") as GButton;
                    if (combo != null && order != null && combo.width > 1f && combo.height > 1f &&
                        order.width > 1f && order.height > 1f) {
                        float factor = Math.Min(1.4f, Math.Min(
                            43f / Math.Max(combo.height, order.height),
                            (width - 28f) / (combo.width + order.width + 12f)));
                        float scaledComboWidth = combo.width * factor;
                        float scaledSortWidth = order.width * factor;
                        float rowWidth = scaledComboWidth + 9f + scaledSortWidth;
                        float left = Math.Max(12f, (width - rowWidth) * 0.5f);
                        combo.SetScale(factor, factor);
                        combo.SetXY(left, 45f + (43f - combo.height * factor) * 0.5f);
                        combo.items = new[] {
                            1070001.GetLocal(UIStringType.GUI),
                            1070002.GetLocal(UIStringType.GUI),
                            1070003.GetLocal(UIStringType.GUI)
                        };
                        combo.values = new[] { "0", "1", "2" };
                        combo.selectedIndex = _heroSortMode;
                        // 实际可见字体大小和 Mod 标题一致，补偿组件本身的缩放。
                        combo.titleFontSize = Math.Max(16,
                            (int)Math.Round(19f / Math.Max(0.1f, factor)));
                        if (combo.dropdown != null) combo.dropdown.SetScale(factor, factor);
                        combo.onChanged.Add(() => ChangeHeroSort(combo.selectedIndex));
                        parent.AddChild(combo);

                        order.SetScale(factor, factor);
                        order.SetXY(left + scaledComboWidth + 9f,
                            45f + (43f - order.height * factor) * 0.5f);
                        Controller? control = order is UIHero_Btn_Sort native ? native.sort :
                            (order.Controllers.Count > 1 ? order.GetControllerAt(1) : null);
                        if (control != null) control.selectedIndex = _heroSortAscending ? 0 : 1;
                        order.tooltips = _heroSortAscending ? "升序" : "降序";
                        order.onClick.Add(() => ChangeHeroSort(_heroSortMode, true));
                        parent.AddChild(order);
                        return;
                    }
                } catch (Exception) { /* 确认回退后只丢弃没挂载的原生控件。 */ }
                if (combo != null && combo.parent == null && !combo.isDisposed) combo.Dispose();
                if (order != null && order.parent == null && !order.isDisposed) order.Dispose();
            }
            // Hero 资源还在异步加载时允许操作，完成后列表自动升级成原版控件。
            string[] names = { "默认", "友情等级", "PVE 等级" };
            float buttonWidth = (width - 144f) / 3f;
            for (int i = 0; i < names.Length; i++) {
                int mode = i;
                var button = AddButton(parent, (_heroSortMode == i ? "✓ " : "") + names[i],
                    10f + i * (buttonWidth + 4f), 46f, buttonWidth, 39f, 16);
                button.onClick.Add(() => ChangeHeroSort(mode));
            }
            var direction = AddButton(parent, _heroSortAscending ? "升序 ↑" : "降序 ↓",
                width - 119f, 46f, 109f, 39f, 16);
            direction.onClick.Add(() => ChangeHeroSort(_heroSortMode, true));
        }
    }
}
