#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _dragPressed;
        private bool _dragMoved;
        private Vector2 _dragStartPointer;
        private Vector2 _dragStartPosition;
        private Rect _dragStartVisibleRect;
        private Vector2 _dragLastDelta;
        private int _savedVisualX = -1;
        private int _savedVisualY = -1;
        private bool _visualPositionRestored;
        private int _savedPosX = -1;
        private int _savedPosY = -1;
        private bool _positionInitialized;
        private float _positionPageWidth;
        private float _positionPageHeight;

        // 坐标从按钮父级（首页）计算，拖动时不受屏幕缩放比例影响。
        private void OnPetTouchBegin(EventContext context) {
            if (context.inputEvent == null || _host == null || _host.parent == null) return;
            // 注意：游戏随包 Stage.HandleMouseEvents 的实际映射是 0=左、1=右、2=中，
            // 与部分 FairyGUI 在线文档不同。用 2 会把鼠标中键当成右键。
            if (context.inputEvent.button == 1) {
                ShowRootMenu();
                context.StopPropagation();
                return;
            }
            if (context.inputEvent.button != 0) return;
            CloseMenu();
            context.CaptureTouch();
            _dragPressed = true;
            _dragMoved = false;
            _dragStartPointer = _host.parent.GlobalToLocal(context.inputEvent.position);
            _dragStartPosition = new Vector2(_host.x, _host.y);
            // 用真正可见的角色边界做移动范围，而不是固定 220×252 容器。
            _dragStartVisibleRect = GetVisiblePetRect(_host.parent);
            _dragLastDelta = Vector2.zero;
        }

        private void OnPetTouchMove(EventContext context) {
            if (!_dragPressed || _host == null || _host.parent == null ||
                context.inputEvent == null) return;
            Vector2 position = _host.parent.GlobalToLocal(context.inputEvent.position);
            Vector2 delta = position - _dragStartPointer;
            if (!_dragMoved && delta.sqrMagnitude < 64f) return;
            _dragMoved = true;
            Rect viewport = GetPetMovementViewport(_host.parent);
            // 允许 host 的原点位于窗口外：只要实际立绘边界还在窗口内即可。
            // 旧版按 host 宽高计算，出现右/下提前停止、左/上越界的非对称现象。
            float minDx = viewport.xMin - _dragStartVisibleRect.xMin;
            float maxDx = viewport.xMax - _dragStartVisibleRect.xMax;
            float minDy = viewport.yMin - _dragStartVisibleRect.yMin;
            float maxDy = viewport.yMax - _dragStartVisibleRect.yMax;
            float dx = LimitDragDelta(delta.x, minDx, maxDx);
            float dy = LimitDragDelta(delta.y, minDy, maxDy);
            _dragLastDelta = new Vector2(dx, dy);
            _host.SetXY(_dragStartPosition.x + dx, _dragStartPosition.y + dy);
        }

        private void OnPetTouchEnd(EventContext context) {
            if (!_dragPressed) return;
            _dragPressed = false;
            if (_dragMoved) SaveDraggedPosition();
            else OnPetClick();
            _dragMoved = false;
        }

        private static float LimitDragDelta(float desired, float minimum, float maximum) {
            // 仅在角色尺寸大于可用空间时居中，否则四个方向都严格贴齐可见边界。
            return minimum > maximum ? (minimum + maximum) * 0.5f :
                Math.Max(minimum, Math.Min(maximum, desired));
        }

        private Rect GetPetMovementViewport(GComponent page) {
            float bottomEdge = page.height;
            try {
                if (UIManager.hasInstance && UIManager.inst.bottomMenuPanel is BottomMenuPanel bottom &&
                    bottom.UIObject != null && !bottom.UIObject.isDisposed && bottom.UIObject.visible) {
                    // 底栏是另一面板。把其可见按钮列表的上沿转换到 HomePanel 局部坐标。
                    // 某些分辨率下 BottomMenuPanel 自身覆盖整屏，此时不能用其容器的 y=0。
                    float top = page.GlobalToLocal(bottom.UIObject.LocalToGlobal(Vector2.zero)).y;
                    if (IsBottomMenuTop(top, page.height)) bottomEdge = Math.Min(bottomEdge, top);
                    if (bottom.UIObject is UIBottomMenuPanel ui) {
                        GObject[] controls = { ui.list_Function, ui.list_Token, ui.com_Label };
                        foreach (GObject control in controls) {
                            if (control == null || control.isDisposed || !control.visible) continue;
                            top = page.GlobalToLocal(control.LocalToGlobal(Vector2.zero)).y;
                            if (IsBottomMenuTop(top, page.height)) bottomEdge = Math.Min(bottomEdge, top);
                        }
                    }
                }
            } catch (Exception) { /* 主界面切换时使用页面底边。 */ }
            return Rect.MinMaxRect(0f, 0f, page.width, Math.Max(1f, bottomEdge));
        }

        private static bool IsBottomMenuTop(float top, float height) =>
            top > height * 0.55f && top < height - 1f;

        private void SaveDraggedPosition() {
            if (_host == null || _host.parent == null) return;
            GComponent page = _host.parent;
            Rect viewport = GetPetMovementViewport(page);
            Rect visible = new Rect(_dragStartVisibleRect.x + _dragLastDelta.x,
                _dragStartVisibleRect.y + _dragLastDelta.y,
                _dragStartVisibleRect.width, _dragStartVisibleRect.height);
            // v2 记录的是立绘可见范围相对屏幕的比例，而非透明容器原点。
            // 保留旧键以便旧版本回退；新键可以保存贴近左/右/底边的任意位置。
            _savedVisualX = ToPositionRatio(visible.xMin - viewport.xMin, viewport.width - visible.width);
            _savedVisualY = ToPositionRatio(visible.yMin - viewport.yMin, viewport.height - visible.height);
            _visualPositionRestored = true;
            float rangeX = Math.Max(1f, page.width - _host.width - 16f);
            float rangeY = Math.Max(1f, page.height - _host.height - 16f);
            _savedPosX = ToPositionRatio(_host.x - 8f, rangeX);
            _savedPosY = ToPositionRatio(_host.y - 8f, rangeY);
            _positionInitialized = true;
            _positionPageWidth = page.width;
            _positionPageHeight = page.height;
            SavePositionConfig();
        }

        private static int ToPositionRatio(float coordinate, float range) =>
            (int)Math.Round(Math.Max(0f, Math.Min(1f, coordinate / Math.Max(1f, range))) * 10000f);

        private void ResetPosition() {
            _savedPosX = -1;
            _savedPosY = -1;
            _savedVisualX = -1;
            _savedVisualY = -1;
            _visualPositionRestored = false;
            _positionInitialized = false;
            SavePositionConfig();
            if (_home?.UIObject != null && !_home.UIObject.isDisposed)
                Position(_home.UIObject);
            CloseMenu();
        }

        private void SavePositionConfig() {
            if (_config == null) return;
            try {
                _config.Set("companion.positionX", _savedPosX);
                _config.Set("companion.positionY", _savedPosY);
                _config.Set("companion.positionVisualX", _savedVisualX);
                _config.Set("companion.positionVisualY", _savedVisualY);
                _config.SaveIfDirty();
            } catch (Exception ex) {
                CesiumLoader.SDK.Logging.SdkLog.Warn("StarCompanion", "保存桌宠位置失败：" + ex.Message);
            }
        }
    }
}
