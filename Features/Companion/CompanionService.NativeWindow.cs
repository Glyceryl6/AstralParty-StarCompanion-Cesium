#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _pendingNativeMenuOpen;

        /// <summary>
        /// 一个窗口只保留一个本地坐标系：原生 MessageBoxWindow 是窗口内容中的底层，
        /// 所有菜单项、卡片和标题命中层都是同一 GComponent 的直接子项。
        /// 不再在 FairyGUI.Window.contentPane 之外另外绘制菜单。
        /// </summary>
        private GComponent CreateOriginalPopupShell(string title, float width, float height) {
            var popup = new GComponent {
                name = "StarCompanion_Popup", opaque = true, touchable = true
            };
            popup.SetSize(width, height);

            // 背景兜底只绘制一次，原版资源存在时位于原版资源之下。
            // 即使 MessageBox 皮肤局部透明，也不会出现空白或从右侧露出另一个窗口。
            var underlay = new GGraph {
                name = "StarCompanion_WindowUnderlay", touchable = false
            };
            underlay.DrawRect(width, height, 0, Color.clear,
                new Color(0.12f, 0.18f, 0.27f, 0.97f));
            popup.AddChild(underlay);

            if (!_nativeUiReady || UIPackage.GetByName("MessageBox") == null ||
                UIPackage.GetByName("Common") == null) return popup;
            // 使用游戏 Common 包的完整原生背景，不再以纯色空框冒充原版界面。
            GObject? nativeBackdrop = CreateNativeChrome(width, height);
            if (nativeBackdrop != null) popup.AddChild(nativeBackdrop);

            UIMessageBoxWindow? native = null;
            try {
                native = UIMessageBoxWindow.CreateInstance();
                if (native.bottom is not UICom_PopUpWindow_Bottom footer) {
                    native.Dispose();
                    return popup;
                }
                native.name = "StarCompanion_OriginalMessageBoxWindow";
                native.SetXY(0f, 0f);
                native.SetSize(width, height);
                // MessageBox 的半透明全屏遮罩与业务确认内容不是弹窗边框。
                // 将其关闭后仅使用原生弹窗面板，避免遮挡真正的选择内容。
                if (native.mohu != null) native.mohu.visible = false;
                if (native.content != null) native.content.visible = false;
                if (native.btn_DoubleStatus != null) native.btn_DoubleStatus.visible = false;

                footer.visible = true;
                footer.SetScale(1f, 1f);
                footer.SetSize(width, height);
                footer.SetXY(0f, 0f);
                footer.btnsState.selectedIndex = 0;
                footer.btn_Sure.visible = false;
                footer.btn_Sure_Only.visible = false;
                footer.btn_Cancel.visible = false;
                footer.title = title;
                footer.titleFontSize = 17;
                GTextField? nativeTitle = footer.GetTextField();
                if (nativeTitle != null) {
                    nativeTitle.SetXY(10f, 5f);
                    nativeTitle.SetSize(Math.Max(55f, width - 70f), 31f);
                    nativeTitle.align = AlignType.Center;
                }
                footer.closeButton.visible = true;
                footer.closeButton.SetScale(1f, 1f);
                footer.closeButton.SetXY(width - footer.closeButton.width - 8f, 6f);
                footer.closeButton.onClick.Add(() => {
                    if (ReferenceEquals(_menu, popup)) CloseMenu();
                    else if (ReferenceEquals(_submenu, popup)) CloseSubMenu();
                });
                // 原版窗体必须是同一局部原点的子对象，绝不再另外挂到 HomePanel。
                popup.AddChild(native);
            } catch (Exception) {
                if (native != null && !native.isDisposed && native.parent == null)
                    native.Dispose();
            }
            return popup;
        }

        private static void RefreshNativePopupTitle(GComponent panel, string title) {
            if (panel.isDisposed) return;
            if (panel.GetChild("StarCompanion_OriginalMessageBoxWindow")
                is UIMessageBoxWindow native && native.bottom is UICom_PopUpWindow_Bottom footer) {
                footer.title = title;
                footer.titleFontSize = 17;
            }
            if (panel.GetChild("StarCompanion_FallbackTitle") is GTextField fallback)
                fallback.text = title;
        }
    }
}
