#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _pendingNativeMenuOpen;

        /// <summary>
        /// 使用游戏完整的 MessageBoxWindow 资源，并使其实际面板与菜单尺寸一致。
        /// 原版资源通常是全屏画布，不能只更改根对象宽高：内层 bottom 会仍停在
        /// 原来的屏幕坐标，结果就是看不到背景、标题与菜单内容不对齐。
        /// </summary>
        private GComponent CreateOriginalPopupShell(GComponent panel, string title,
            float width, float height) {
            var shell = new GComponent {
                name = "StarCompanion_OriginalWindowPane", opaque = false, touchable = true
            };
            shell.SetSize(width, height);

            // 独立兜底：无论 FairyGUI 原版包是否能创建，都有覆盖整个内容区的面板。
            // 不再把兜底层直接挂在 Window 后调用 contentPane，避免其被窗口重排覆盖。
            var background = new GGraph { name = "StarCompanion_WindowBackground", touchable = false };
            background.DrawRect(width, height, 1,
                new Color(0.57f, 0.69f, 0.82f, 0.96f),
                new Color(0.11f, 0.16f, 0.24f, 0.98f));
            shell.AddChild(background);

            if (!_nativeUiReady || UIPackage.GetByName("MessageBox") == null) return shell;
            UIMessageBoxWindow? native = null;
            try {
                native = UIMessageBoxWindow.CreateInstance();
                GLabel? bottom = native.bottom;
                if (bottom == null) { native.Dispose(); return shell; }
                native.name = "StarCompanion_OriginalMessageBoxWindow";
                native.SetSize(width, height);
                native.SetXY(0f, 0f);
                // 消息框的 mohu 是铺满屏幕的遮罩，不是弹窗背景。
                // 不显示其业务遮罩/确认文本，仅保留原生窗口的完整面板资源。
                if (native.mohu != null) native.mohu.visible = false;
                if (native.content != null) native.content.visible = false;
                if (native.btn_DoubleStatus != null) native.btn_DoubleStatus.visible = false;

                bottom.visible = true;
                bottom.SetScale(1f, 1f);
                bottom.SetXY(0f, 0f);
                bottom.SetSize(width, height);
                bottom.title = ""; // 使用与菜单实际宽度匹配的统一标题，避免原版字号过大。
                if (bottom is UICom_PopUpWindow_Bottom footer) {
                    footer.btnsState.selectedIndex = 0;
                    footer.btn_Sure.visible = false;
                    footer.btn_Sure_Only.visible = false;
                    footer.btn_Cancel.visible = false;
                    footer.closeButton.visible = true;
                    footer.closeButton.SetScale(1f, 1f);
                    footer.closeButton.SetXY(width - footer.closeButton.width - 8f, 6f);
                    footer.closeButton.onClick.Add(() => {
                        if (ReferenceEquals(_menu, panel)) CloseMenu();
                        else if (ReferenceEquals(_submenu, panel)) CloseSubMenu();
                    });
                }
                // FairyGUI 根节点尺寸与原版背景组件实际尺寸必须同时设置。
                // 绘制兜底始终在最下层，可覆盖不同弹窗尺寸形成的留白。
                shell.AddChild(native);
            } catch (Exception) {
                if (native != null && !native.isDisposed && native.parent == null)
                    native.Dispose();
            }
            return shell;
        }

        private void RefreshNativePopupTitle(GComponent panel, string title) {
            // 统一的标题是拖动栏中的 GTextField；原版 footer.title 为空以免叠字。
            if (panel.numChildren <= 1 || !(panel.GetChildAt(1) is GComponent header) ||
                header.numChildren == 0 || !(header.GetChildAt(0) is GTextField label) ||
                label.isDisposed) return;
            label.text = title;
        }
    }
}
