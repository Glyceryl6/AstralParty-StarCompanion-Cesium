#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _pendingNativeMenuOpen;

        /// <summary>
        /// 原版 MessageBoxWindow 包含适配整个屏幕的遮罩和业务内容，不能作为小菜单的背景。
        /// 此处直接复用游戏各窗口真正使用的 Com_PopUpWindow_Bottom 窗框。
        /// 窗框、按钮、角色列表均是 popup 的子对象，且只使用 popup 的局部坐标。
        /// </summary>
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
                    frame.title = title;
                    frame.titleFontSize = 17;
                    GTextField? text = frame.GetTextField();
                    if (text != null) {
                        text.SetXY(10f, 6f);
                        text.SetSize(Math.Max(50f, width - 72f), 32f);
                        text.align = AlignType.Center;
                        text.singleLine = true;
                    }
                    frame.closeButton.SetScale(1f, 1f);
                    frame.closeButton.SetXY(width - frame.closeButton.width - 10f, 5f);
                    frame.closeButton.visible = true;
                    // 单一关闭入口，不再额外叠加 Window/contentPane 及外部空白窗。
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
                // 只有原版包不可用时才退回简单背景，不绘制第二套遮挡原版窗框的背景。
                var underlay = new GGraph {
                    name = "StarCompanion_FallbackFrame", touchable = false
                };
                underlay.DrawRect(width, height, 1,
                    new Color(0.43f, 0.58f, 0.73f),
                    new Color(0.10f, 0.17f, 0.26f, 0.97f));
                popup.AddChild(underlay);
            }
            return popup;
        }

        private static void RefreshNativePopupTitle(GComponent panel, string title) {
            if (panel.isDisposed) return;
            if (panel.GetChild("StarCompanion_NativeFrame") is UICom_PopUpWindow_Bottom frame) {
                frame.title = title;
                frame.titleFontSize = 17;
            }
            if (panel.GetChild("StarCompanion_FallbackTitle") is GTextField fallback)
                fallback.text = title;
        }
    }
}
