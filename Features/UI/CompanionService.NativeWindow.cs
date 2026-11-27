#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private bool _pendingNativeMenuOpen;
        private const float PopupHeaderHeight = 64f;
        private const float PortraitPopupHeaderHeight = 84f;
        private const int PortraitPopupTitleSize = 40;
        private const float PopupSideInset = 18f;
        private const float PopupBottomInset = 16f;
        // FairyGUI 逻辑坐标：4 单位约等于 96 DPI、100% 缩放下的 1 mm。
        private const float PopupCloseOffset = 4f;

        // 原版背景仅保留一份；所有菜单内容必须添加到其内部的 PopupBody，
        // 不能像旧版一样按“包含标题栏的整窗坐标”布局在原版背景上方。
        private GComponent CreateOriginalPopupShell(string title, float width, float height, bool allowNativeAtLogin = false) {
            var popup = new GComponent {
                name = "StarCompanion_Popup", opaque = true, touchable = true
            };
            popup.SetSize(width, height);
            float headerHeight = allowNativeAtLogin ? PortraitPopupHeaderHeight : PopupHeaderHeight;
            bool hasNativeResourceTitle = false;
            // 原版底板已存在时，不再绘制第二个不透明矩形。
            UICom_PopUpWindow_Bottom? frame = null;
            if ((_nativeUiReady || allowNativeAtLogin) && UIPackage.GetByName("Common") != null) {
                try {
                    frame = UICom_PopUpWindow_Bottom.CreateInstance();
                    frame.name = "StarCompanion_NativeFrame";
                    frame.SetXY(0f, 0f);
                    frame.SetSize(width, height);
                    frame.SetScale(1f, 1f);
                    // 资源消息框沿用 Common 原始背景类型，与 MessageBoxWindow 一致。
                    if (!allowNativeAtLogin) frame.bgType.selectedIndex = 0;
                    frame.btnsState.selectedIndex = 0;
                    frame.btn_Sure.visible = false;
                    frame.btn_Sure_Only.visible = false;
                    frame.btn_Cancel.visible = false;
                    GTextField? text = frame.GetTextField();
                    if (allowNativeAtLogin && text != null) {
                        // 和 MessageBoxWindow.OnShown 一样直接设置原版 GLabel.title。
                        // 保留模板的 font、color、渐变、描边及阴影；只放大字号。
                        frame.title = title;
                        text.visible = true;
                        text.touchable = false;
                        frame.titleFontSize = Math.Max(PortraitPopupTitleSize, frame.titleFontSize);
                        // 原版 title 为直接子节点时，按放大后的标题栏重新居中。
                        // 若标题由嵌套组件提供，则保留其原版布局关系。
                        if (ReferenceEquals(text.parent, frame)) {
                            text.autoSize = AutoSizeType.None;
                            text.SetSize(Math.Max(30f, width - 48f), headerHeight - 12f);
                            text.SetXY(24f, 6f);
                            text.align = AlignType.Center;
                            text.verticalAlign = VertAlignType.Middle;
                            text.singleLine = true;
                        }
                        hasNativeResourceTitle = true;
                    } else {
                        // 普通桌宠菜单继续使用原来的标题布局。
                        frame.title = "";
                        if (text != null) text.visible = false;
                    }
                    // 原版关闭按钮稍后提升到顶层，避免被拖动热区盖住。
                    frame.closeButton.visible = false;
                    frame.closeButton.touchable = false;
                    popup.AddChild(frame);
                } catch (Exception) {
                    if (frame != null && frame.parent == null && !frame.isDisposed)
                        frame.Dispose();
                    frame = null;
                    hasNativeResourceTitle = false;
                }
            }
            if (frame == null) {
                if (allowNativeAtLogin) {
                    // 仅在原版组件创建失败时使用浅色圆角备用底板；不叠加原版窗口。
                    var fallback = new GGraph { name = "StarCompanion_ResourceFallbackFrame", touchable = false };
                    fallback.DrawRoundRect(width, height, new Color(.96f,.95f,.96f,1f), new[] { 14f,14f,14f,14f });
                    popup.AddChild(fallback);
                } else AddPopupFallbackFrame(popup, width, height);
            }
            // 资源弹窗有原生标题时不再叠加另一份文本，也不强制覆盖标题颜色。
            if (!hasNativeResourceTitle) {
                GTextField titleText = MakeLabel(title, 24f, allowNativeAtLogin ? 6f : 10f,
                    Math.Max(30f, width - 48f), headerHeight - 12f,
                    allowNativeAtLogin ? PortraitPopupTitleSize : 29);
                titleText.name = "StarCompanion_WindowTitle";
                titleText.autoSize = AutoSizeType.None;
                titleText.stroke = 1.5f;
                titleText.strokeColor = Color.black;
                if (allowNativeAtLogin) {
                    // Common 标题不可用时才使用高对比度的深玫红备用标题。
                    TextFormat format = titleText.textFormat;
                    format.color = new Color(.48f,.15f,.32f,1f);
                    format.bold = true;
                    titleText.textFormat = format;
                    titleText.stroke = 0f;
                }
                titleText.align = AlignType.Center;
                titleText.verticalAlign = VertAlignType.Middle;
                titleText.singleLine = true;
                titleText.touchable = false;
                popup.AddChild(titleText);
            }
            // 实际内容容器：真正的窗口内边距和剪裁边界，所有交互组件在此坐标系排列。
            var body = new GComponent {
                name = "StarCompanion_PopupBody", touchable = true, opaque = false
            };
            body.SetXY(PopupSideInset, headerHeight);
            body.SetSize(Math.Max(1f, width - PopupSideInset * 2f),
                Math.Max(1f, height - headerHeight - PopupBottomInset));
            body.rootContainer.clipRect = new Rect(0f, 0f, body.width, body.height);
            popup.AddChild(body);
            return popup;
        }

        private static void AddPopupFallbackFrame(GComponent popup, float width, float height) {
            var underlay = new GGraph { name = "StarCompanion_FallbackFrame", touchable = false };
            underlay.DrawRect(width, height, 1,
                new Color(0.35f, 0.48f, 0.65f), new Color(0.10f, 0.17f, 0.26f, 0.97f));
            popup.AddChild(underlay);
        }

        /// <summary>
        /// 关闭按钮沿用原版窗口资源；从底层背景中提升到弹窗顶层，
        /// 避开覆盖整个标题区的拖动热区，保持鼠标点击有效。
        /// </summary>
        private void AttachPopupCloseButton(GComponent popup) {
            GButton? close = null;
            if (popup.GetChild("StarCompanion_NativeFrame") is UICom_PopUpWindow_Bottom frame)
                close = frame.closeButton;
            if (close != null && !close.isDisposed) {
                close.RemoveFromParent();
                // 原版关闭按钮按下时使用 Scale 效果；先将轴心置于中心，
                // 再按视觉中心定位，避免按下时从左上角向右下角单向膨胀。
                float factor = Math.Min(1f, Math.Min(53f / Math.Max(1f, close.width),
                    53f / Math.Max(1f, close.height)));
                close.SetPivot(0.5f, 0.5f, true);
                close.SetScale(factor, factor);
                float visualWidth = close.width * factor;
                float visualHeight = close.height * factor;
                close.SetXY(Math.Max(visualWidth * 0.5f + 2f,
                    popup.width - 27f - visualWidth * 0.5f + PopupCloseOffset),
                    17f + visualHeight * 0.5f - PopupCloseOffset);
            } else {
                close = new CompanionMenuButton("×", 48f, 48f, 31);
                close.SetPivot(0.5f, 0.5f, true);
                close.SetXY(Math.Max(26f, popup.width - 51f + PopupCloseOffset), 41f - PopupCloseOffset);
            }
            close.name = "StarCompanion_PopupClose";
            close.visible = true;
            close.touchable = true;
            popup.AddChild(close);
            close.onClick.Add(() => {
                if (ReferenceEquals(_submenu, popup)) CloseSubMenu();
                else if (ReferenceEquals(_menu, popup)) CloseMenu();
            });
        }

        private static GComponent PopupBody(GComponent panel) =>
            panel.GetChild("StarCompanion_PopupBody") as GComponent ?? panel;

        private static void RefreshNativePopupTitle(GComponent panel, string title) {
            if (panel.isDisposed) return;
            if (panel.GetChild("StarCompanion_WindowTitle") is GTextField text)
                text.text = title;
        }
    }
}
