#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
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
            if (panel.isDisposed || panel.numChildren < 2) return;
            GObject header = panel.GetChildAt(1);
            if (header.name != "StarCompanion_DragHeader") return;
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
            if (panel == null || panel.isDisposed || anchor == null || anchor.isDisposed ||
                _home?.UIObject == null || _home.UIObject.isDisposed) return;
            GComponent page = _home.UIObject;
            Rect usable = GetMenuViewport(page);
            Vector2 origin = page.GlobalToLocal(anchor.LocalToGlobal(Vector2.zero));
            Vector2 end = page.GlobalToLocal(anchor.LocalToGlobal(
                new Vector2(anchor.width, anchor.height)));
            float width = panel.width * panel.scaleX;
            float height = panel.height * panel.scaleY;
            float x = Math.Max(origin.x, end.x) + 8f;
            if (x + width > usable.xMax - 4f) x = origin.x - width - 8f;
            panel.SetXY(ClampMenuCoordinate(x, usable.xMin, usable.xMax, width),
                ClampMenuCoordinate(origin.y - 20f, usable.yMin, usable.yMax, height));
        }
    }
}
