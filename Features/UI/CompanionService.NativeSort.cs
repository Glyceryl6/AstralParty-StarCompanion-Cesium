#nullable enable
using System;
using FairyGUI;
using Tools;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 原版排序箭头的背景画面有自己的内边距；对齐实际可见底图，
        // 而不是只比较两个根 GObject 的外框中心。
        private static void AlignSortArtwork(GComponent combo, GComponent order,
            GComponent parent) {
            float comboY = GetSortArtworkCenterY(combo);
            float orderY = GetSortArtworkCenterY(order);
            float y1 = parent.GlobalToLocal(new UnityEngine.Vector2(0f, comboY)).y;
            float y2 = parent.GlobalToLocal(new UnityEngine.Vector2(0f, orderY)).y;
            order.y += y1 - y2;
        }

        private static float GetSortArtworkCenterY(GComponent component) {
            float largestArea = 0f;
            float visualY = component.LocalToGlobal(new UnityEngine.Rect(
                0f, 0f, component.width, component.height)).center.y;
            for (int i = 0; i < component.numChildren; i++) {
                GObject child = component.GetChildAt(i);
                // 以实际显示的图像为基准；标题文本的字体基线不能代表按钮中心。
                if (!child.visible || !(child is GImage || child is GLoader ||
                    child is GGraph)) continue;
                float area = child.width * child.height;
                if (area <= largestArea) continue;
                UnityEngine.Rect rect = child.LocalToGlobal(new UnityEngine.Rect(
                    0f, 0f, child.width, child.height));
                largestArea = area;
                visualY = rect.center.y;
            }
            return visualY;
        }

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
                        // 原生控件的 pivot/pivotAsAnchor 可能不同。
                        // 改用统一的中心锚点，而不是只让两个 SetXY 的 y 相同。
                        const float visibleHeight = 52f;
                        const float sortTop = 8f;
                        const float gap = 18f;
                        float comboScale = visibleHeight / combo.height;
                        float orderScale = visibleHeight / order.height;
                        float fullWidth = combo.width * comboScale +
                            order.width * orderScale + gap;
                        float fit = Math.Min(1f, Math.Max(0.1f,
                            (width - 18f) / fullWidth));
                        comboScale *= fit;
                        orderScale *= fit;
                        float scaledComboWidth = combo.width * comboScale;
                        float scaledOrderWidth = order.width * orderScale;
                        float middleY = sortTop + visibleHeight * fit * 0.5f;
                        // 先挂在共同的父容器，再配置视觉中心；避免原版轴心偏移。
                        parent.AddChild(combo);
                        parent.AddChild(order);
                        combo.SetPivot(0.5f, 0.5f, true);
                        order.SetPivot(0.5f, 0.5f, true);
                        combo.SetScale(comboScale, comboScale);
                        order.SetScale(orderScale, orderScale);
                        combo.SetXY(scaledComboWidth * 0.5f, middleY);
                        order.SetXY(scaledComboWidth + gap + scaledOrderWidth * 0.5f,
                            middleY);
                        AlignSortArtwork(combo, order, parent);
                        combo.items = new[] {
                            1070001.GetLocal(UIStringType.GUI),
                            1070002.GetLocal(UIStringType.GUI),
                            1070003.GetLocal(UIStringType.GUI)
                        };
                        combo.values = new[] { "0", "1", "2" };
                        combo.selectedIndex = _heroSortMode;
                        // 实际可见字体大小和 Mod 标题一致，补偿组件本身的缩放。
                        combo.titleFontSize = Math.Max(16,
                            (int)Math.Round(22f / Math.Max(0.1f, comboScale)));
                        if (combo.dropdown != null) combo.dropdown.SetScale(comboScale, comboScale);
                        combo.onChanged.Add(() => ChangeHeroSort(combo.selectedIndex));

                        Controller? control = order is UIHero_Btn_Sort native ? native.sort :
                            (order.Controllers.Count > 1 ? order.GetControllerAt(1) : null);
                        if (control != null) control.selectedIndex = _heroSortAscending ? 0 : 1;
                        order.tooltips = _heroSortAscending ? "升序" : "降序";
                        order.onClick.Add(() => ChangeHeroSort(_heroSortMode, true));
                        return;
                    }
                } catch (Exception) { /* 原版组件初始化失败时完整清理，避免与备用按钮重叠。 */ }
                try { if (combo != null && !combo.isDisposed) combo.Dispose(); } catch (Exception) { }
                try { if (order != null && !order.isDisposed) order.Dispose(); } catch (Exception) { }
            }
            // Hero 资源还在异步加载时允许操作，完成后列表自动升级成原版控件。
            string[] names = { "默认", "友情等级", "PVE 等级" };
            const float fallbackGap = 8f;
            float directionWidth = Math.Min(120f, width * .28f);
            float buttonWidth = Math.Max(1f, (width - directionWidth - 3f * fallbackGap) / 3f);
            for (int i = 0; i < names.Length; i++) {
                int mode = i;
                var button = AddButton(parent, (_heroSortMode == i ? "✓ " : "") + names[i],
                    i * (buttonWidth + fallbackGap), 8f, buttonWidth, 52f, 18);
                button.onClick.Add(() => ChangeHeroSort(mode));
            }
            var direction = AddButton(parent, _heroSortAscending ? "升序 ↑" : "降序 ↓",
                width - directionWidth, 8f, directionWidth, 52f, 18);
            direction.onClick.Add(() => ChangeHeroSort(_heroSortMode, true));
        }
    }
}
