#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _dragPressed;
        private bool _dragMoved;
        private Vector2 _dragStartPointer;
        private Vector2 _dragStartPosition;
        private int _savedPosX = -1;
        private int _savedPosY = -1;
        private bool _positionInitialized;
        private float _positionPageWidth;
        private float _positionPageHeight;

        // 坐标从按钮父级（首页）计算，拖动时不受屏幕缩放比例影响。
        private void OnPetTouchBegin(EventContext context) {
            if (context.inputEvent == null || _host == null || _host.parent == null) return;
            // 游戏随包 Stage.HandleMouseEvents 实际为 0=左、1=右、2=中；
            // 不按在线文档假设 2 是右键。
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
        }

        private void OnPetTouchMove(EventContext context) {
            if (!_dragPressed || _host == null || _host.parent == null ||
                context.inputEvent == null) return;
            Vector2 position = _host.parent.GlobalToLocal(context.inputEvent.position);
            Vector2 delta = position - _dragStartPointer;
            if (!_dragMoved && delta.sqrMagnitude < 64f) return;
            _dragMoved = true;
            GComponent page = _host.parent;
            float x = Math.Max(8f, Math.Min(page.width - _host.width - 8f,
                _dragStartPosition.x + delta.x));
            float y = Math.Max(8f, Math.Min(page.height - _host.height - 8f,
                _dragStartPosition.y + delta.y));
            _host.SetXY(x, y);
        }

        private void OnPetTouchEnd(EventContext context) {
            if (!_dragPressed) return;
            _dragPressed = false;
            if (_dragMoved) SaveDraggedPosition();
            else OnPetClick();
            _dragMoved = false;
        }

        private void SaveDraggedPosition() {
            if (_host == null || _host.parent == null) return;
            var page = _host.parent;
            float rangeX = Math.Max(1f, page.width - _host.width - 16f);
            float rangeY = Math.Max(1f, page.height - _host.height - 16f);
            _savedPosX = (int)Math.Round(Math.Max(0f, Math.Min(1f,
                (_host.x - 8f) / rangeX)) * 10000f);
            _savedPosY = (int)Math.Round(Math.Max(0f, Math.Min(1f,
                (_host.y - 8f) / rangeY)) * 10000f);
            _positionInitialized = true;
            _positionPageWidth = page.width;
            _positionPageHeight = page.height;
            SavePositionConfig();
        }

        private void ResetPosition() {
            _savedPosX = -1;
            _savedPosY = -1;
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
                _config.SaveIfDirty();
            } catch (Exception ex) {
                CesiumLoader.SDK.Logging.SdkLog.Warn("StarCompanion", "保存桌宠位置失败：" + ex.Message);
            }
        }
    }
}
