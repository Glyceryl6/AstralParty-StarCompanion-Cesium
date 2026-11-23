#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _pendingNativeMenuOpen;

        /// <summary>
        /// 原版 MessageBoxWindow 完整资源作为弹窗外壳，保留其原生标题栏、
        /// 面板底图和关闭按钮；桌宠自己的列表/礼物/动作内容叠加在可用空间内。
        /// 不实例化游戏 MessageBoxWindow 业务控制器，避免抢占原版消息队列。
        /// </summary>
        private GComponent? CreateOriginalPopupShell(GComponent panel, string title,
            float width, float height) {
            if (!_nativeUiReady || UIPackage.GetByName("MessageBox") == null) return null;
            UIMessageBoxWindow? native = null;
            try {
                native = UIMessageBoxWindow.CreateInstance();
                if (!(native.bottom is UICom_PopUpWindow_Bottom footer)) {
                    native.Dispose();
                    return null;
                }
                native.name = "StarCompanion_OriginalMessageBoxWindow";
                native.SetSize(width, height);
                native.SetXY(0f, 0f);
                native.rootContainer.clipRect = new Rect(0f, 0f, width, height);
                // 原版 MessageBoxWindow 的全屏模糊背景不适用于首页浮动菜单。
                // 保留完整外框及其关闭按钮，关闭这一层的全屏遮罩与消息文本。
                native.mohu.visible = false;
                native.content.visible = false;
                native.btn_DoubleStatus.visible = false;
                footer.visible = true;
                footer.SetXY(0f, 0f);
                footer.SetSize(width, height);
                footer.title = title;
                footer.btnsState.selectedIndex = 0;
                footer.btn_Sure.visible = false;
                footer.btn_Sure_Only.visible = false;
                footer.btn_Cancel.visible = false;
                footer.closeButton.visible = true;
                footer.closeButton.SetXY(width - footer.closeButton.width - 8f, 6f);
                footer.closeButton.onClick.Add(() => {
                    if (ReferenceEquals(_menu, panel)) CloseMenu();
                    else if (ReferenceEquals(_submenu, panel)) CloseSubMenu();
                });
                // 直接使用游戏的完整原版窗口资源，而不是用 GGraph 绘制窗口外框。
                return native;
            } catch (Exception) {
                if (native != null && !native.isDisposed) native.Dispose();
                return null;
            }
        }

        private void RefreshNativePopupTitle(GComponent panel, string title) {
            if (panel.numChildren == 0 || panel.GetChildAt(0) is not UIMessageBoxWindow native ||
                native.isDisposed || native.bottom == null) return;
            native.bottom.title = title;
        }
    }
}
