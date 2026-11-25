#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private bool _menuDragPressed;
        private Vector2 _menuDragPointer;
        private Vector2 _menuDragOrigin;

        // 底部菜单栏以上的 HomePanel 可视区域。所有弹窗使用相同约束。
        private Rect GetMenuViewport(GComponent page) => GetPetMovementViewport(page);

        private static float ClampMenuCoordinate(float desired, float minimum, float maximum,
            float visualLength) => Math.Max(minimum + 4f,
                Math.Min(desired, Math.Max(minimum + 4f, maximum - visualLength - 4f)));

        private void AttachMenuDrag(GComponent panel) {
            if (panel.isDisposed) return;
            GObject? header = panel.GetChild("StarCompanion_DragHeader");
            if (header == null || header.isDisposed) return;
            header.onTouchBegin.Add(context => BeginMenuDrag(context));
            header.onTouchMove.Add(context => MoveMenuDrag(context));
            header.onTouchEnd.Add(context => _menuDragPressed = false);
        }

        private void BeginMenuDrag(EventContext context) {
            if (context.inputEvent == null || context.inputEvent.button != 0 ||
                _menu == null || _menu.isDisposed || _menu.parent == null) return;
            _menuDragPressed = true;
            _menuDragPointer = _menu.parent.GlobalToLocal(context.inputEvent.position);
            _menuDragOrigin = new Vector2(_menu.x, _menu.y);
            context.CaptureTouch();
            context.StopPropagation();
        }

        private void MoveMenuDrag(EventContext context) {
            if (!_menuDragPressed || context.inputEvent == null ||
                _menu == null || _menu.isDisposed || _menu.parent is not GComponent page) return;
            Vector2 point = page.GlobalToLocal(context.inputEvent.position);
            Vector2 delta = point - _menuDragPointer;
            Rect usable = GetMenuViewport(page);
            _menu.SetXY(ClampMenuCoordinate(_menuDragOrigin.x + delta.x,
                    usable.xMin, usable.xMax, _menu.width * _menu.scaleX),
                ClampMenuCoordinate(_menuDragOrigin.y + delta.y,
                    usable.yMin, usable.yMax, _menu.height * _menu.scaleY));
            // 子菜单根据原始按钮重新定位；菜单拖动时列表、确认按钮一起跟随。
            PositionSubMenu();
            context.StopPropagation();
        }

        private void ConstrainOpenMenuToViewport() {
            if (_home?.UIObject == null || _home.UIObject.isDisposed ||
                _menu == null || _menu.isDisposed || _menu.parent == null) return;
            GComponent page = _home.UIObject;
            Rect usable = GetMenuViewport(page);
            if (_menuDismissLayer != null && !_menuDismissLayer.isDisposed) {
                _menuDismissLayer.SetXY(usable.xMin, usable.yMin);
                _menuDismissLayer.SetSize(usable.width, usable.height);
            }
            if (_menuDragPressed) return;
            ScalePopupToPage(page, _menu);
            _menu.SetXY(ClampMenuCoordinate(_menu.x, usable.xMin, usable.xMax,
                    _menu.width * _menu.scaleX),
                ClampMenuCoordinate(_menu.y, usable.yMin, usable.yMax,
                    _menu.height * _menu.scaleY));
            if (_submenu != null && !_submenu.isDisposed) {
                ScalePopupToPage(page, _submenu);
                PositionSubMenu();
            }
        }

        private void PositionSubMenu() {
            GComponent? panel = _submenu;
            GObject? anchor = _submenuAnchor;
            GComponent? menu = _menu;
            if (panel == null || panel.isDisposed || anchor == null || anchor.isDisposed ||
                menu == null || menu.isDisposed || menu.parent == null ||
                _home?.UIObject == null || _home.UIObject.isDisposed) return;
            GComponent page = _home.UIObject;
            Rect usable = GetMenuViewport(page);
            float menuLeft = menu.x;
            float menuRight = menu.x + menu.width * menu.scaleX;
            float gap = 3f;
            float leftFree = Math.Max(0f, menuLeft - usable.xMin - 6f - gap);
            float rightFree = Math.Max(0f, usable.xMax - menuRight - 6f - gap);
            // 宽选择页不要因初始右键位置靠中间而整体缩小。
            // 当首页可以并排容纳两窗时，先平移主菜单留出完整宽度。
            float desiredWidth = panel.width * panel.scaleX;
            float combined = desiredWidth + menu.width * menu.scaleX + gap + 12f;
            if (!_menuDragPressed && combined <= usable.width - 8f &&
                Math.Max(leftFree, rightFree) < desiredWidth) {
                float moveRight = desiredWidth - leftFree;
                float moveLeft = desiredWidth - rightFree;
                float targetX = moveRight <= moveLeft ? menu.x + moveRight : menu.x - moveLeft;
                targetX = ClampMenuCoordinate(targetX, usable.xMin, usable.xMax,
                    menu.width * menu.scaleX);
                menu.SetXY(targetX, menu.y);
                menuLeft = menu.x;
                menuRight = menu.x + menu.width * menu.scaleX;
                leftFree = Math.Max(0f, menuLeft - usable.xMin - 6f - gap);
                rightFree = Math.Max(0f, usable.xMax - menuRight - 6f - gap);
            }
            // 以菜单外边缘为基准，向左展开不覆盖主菜单。
            bool placeRight = rightFree >= desiredWidth || rightFree >= leftFree;
            if (anchor is CompanionMenuButton expansion && !expansion.isDisposed)
                expansion.SetExpandDirection(placeRight);
            float available = placeRight ? rightFree : leftFree;
            float fit = Math.Min(panel.scaleX, Math.Min(
                available / Math.Max(1f, panel.width),
                (usable.height - 12f) / Math.Max(1f, panel.height)));
            // 极小分辨率下退化为单列：保证右/左两侧没有遮挡，同时支持点击操作。
            fit = Math.Max(0.08f, fit);
            panel.SetScale(fit, fit);
            float visualWidth = panel.width * panel.scaleX;
            float visualHeight = panel.height * panel.scaleY;
            float x = placeRight ? menuRight + gap : menuLeft - visualWidth - gap;
            Vector2 anchorOrigin = page.GlobalToLocal(anchor.LocalToGlobal(Vector2.zero));
            float y = ClampMenuCoordinate(anchorOrigin.y - 15f,
                usable.yMin, usable.yMax, visualHeight);
            panel.SetXY(x, y);
        }
    }
}
