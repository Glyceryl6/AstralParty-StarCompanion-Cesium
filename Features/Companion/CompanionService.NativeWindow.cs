#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _pendingNativeMenuOpen;
        private const float PopupHeaderHeight = 56f;
        private const float PopupSideInset = 18f;
        private const float PopupBottomInset = 16f;

        // 原版背景仅保留一份；所有菜单内容必须添加到其内部的 PopupBody，
        // 不能像旧版一样按“包含标题栏的整窗坐标”布局在原版背景上方。
        private GComponent CreateOriginalPopupShell(string title, float width, float height) {
            var popup = new GComponent {
                name = "StarCompanion_Popup", opaque = true, touchable = true
            };
            popup.SetSize(width, height);
            UICom_PopUpWindow_Bottom? frame = null;
            if (_nativeUiReady && UIPackage.GetByName("Common") != null) {
                try {
                    frame = UICom_PopUpWindow_Bottom.CreateInstance();
                    frame.name = "StarCompanion_NativeFrame";
                    frame.SetXY(0f, 0f);
                    frame.SetSize(width, height);
                    frame.SetScale(1f, 1f);
                    frame.bgType.selectedIndex = 0;
                    frame.btnsState.selectedIndex = 0;
                    frame.btn_Sure.visible = false;
                    frame.btn_Sure_Only.visible = false;
                    frame.btn_Cancel.visible = false;
                    // 原生 GLabel 标题的锚点通常按设计稿整屏定位，
                    // 这里交给下方同坐标系的居中标题，避免字体大小和位置不同步。
                    frame.title = "";
                    GTextField? text = frame.GetTextField();
                    if (text != null) text.visible = false;
                    // 以标题栏为基准对齐关闭键，避免贴顶或大过标题高度。
                    float closeScale = Math.Min(1f,
                        Math.Min(44f / Math.Max(1f, frame.closeButton.width),
                            44f / Math.Max(1f, frame.closeButton.height)));
                    frame.closeButton.SetPivot(0f, 0f, false);
                    frame.closeButton.SetScale(closeScale, closeScale);
                    frame.closeButton.SetXY(width - frame.closeButton.width * closeScale - 9f,
                        (PopupHeaderHeight - frame.closeButton.height * closeScale) * 0.5f);
                    frame.closeButton.visible = true;
                    frame.closeButton.onClick.Add(() => {
                        if (ReferenceEquals(_menu, popup)) CloseMenu();
                        else if (ReferenceEquals(_submenu, popup)) CloseSubMenu();
                    });
                    popup.AddChild(frame);
                } catch (Exception) {
                    if (frame != null && frame.parent == null && !frame.isDisposed)
                        frame.Dispose();
                    frame = null;
                }
            }
            if (frame == null) {
                var underlay = new GGraph {
                    name = "StarCompanion_FallbackFrame", touchable = false
                };
                underlay.DrawRect(width, height, 1,
                    new Color(0.35f, 0.48f, 0.65f),
                    new Color(0.10f, 0.17f, 0.26f, 0.97f));
                popup.AddChild(underlay);
            }
            // 标题与背景同宽；居中标题不依赖原版窗口中写死的标题字体尺寸。
            GTextField titleText = MakeLabel(title, 56f, 2f,
                Math.Max(30f, width - 112f), PopupHeaderHeight - 4f, 29);
            titleText.name = "StarCompanion_WindowTitle";
            titleText.autoSize = AutoSizeType.None;
            titleText.stroke = 1.5f;
            titleText.strokeColor = Color.black;
            titleText.align = AlignType.Center;
            titleText.verticalAlign = VertAlignType.Middle;
            titleText.singleLine = true;
            titleText.touchable = false;
            popup.AddChild(titleText);
            // 实际内容容器：真正的窗口内边距和剪裁边界，所有交互组件在此坐标系排列。
            var body = new GComponent {
                name = "StarCompanion_PopupBody", touchable = true, opaque = false
            };
            body.SetXY(PopupSideInset, PopupHeaderHeight);
            body.SetSize(Math.Max(1f, width - PopupSideInset * 2f),
                Math.Max(1f, height - PopupHeaderHeight - PopupBottomInset));
            body.rootContainer.clipRect = new Rect(0f, 0f, body.width, body.height);
            popup.AddChild(body);
            return popup;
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
