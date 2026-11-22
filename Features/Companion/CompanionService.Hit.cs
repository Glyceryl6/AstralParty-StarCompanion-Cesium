#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private bool _spriteFitted;

        /// <summary>
        /// GoWrapper 的 Unity 精灵可能超出 GGraph 的名义大小。以实际渲染边界
        /// 对齐显示与命中区域，不能再使用固定在角色右下角的 220×252 按钮。
        /// </summary>
        private void RefreshPetHitArea() {
            if (_host == null || _host.isDisposed || _hitTarget == null || _hitTarget.isDisposed ||
                _dragPressed) return;
            GameObject? visibleObject = _walkActive ? _walkPreviewObject : _previewObject;
            if (visibleObject != null && _animation != null && !_animation.isDisposed &&
                CompanionUnityCalls.TrySpriteRect(visibleObject, _host.displayObject.cachedTransform,
                    out Rect spriteRect)) {
                if (!_walkActive && !_spriteFitted) {
                    // 初次测量时将真实可见的精灵约束到桌宠的画框内。动画对象不是交互锚点。
                    float ratio = Math.Min(2.5f, Math.Min(195f / Math.Max(1f, spriteRect.width),
                        226f / Math.Max(1f, spriteRect.height)));
                    if (ratio > 0.04f) {
                        _animation.displayObject.scale = Vector2.one * (10f * ratio);
                        if (CompanionUnityCalls.TrySpriteRect(visibleObject,
                            _host.displayObject.cachedTransform, out spriteRect)) {
                            _animation.SetXY(_animation.x + (_host.width * 0.5f - spriteRect.center.x),
                                _animation.y + (_host.height * 0.5f - spriteRect.center.y));
                            CompanionUnityCalls.TrySpriteRect(visibleObject,
                                _host.displayObject.cachedTransform, out spriteRect);
                        }
                    }
                    _spriteFitted = true;
                }
                if (spriteRect.width > 2f && spriteRect.height > 2f) {
                    // 不让空白处劫持首页按钮；拖动命中随动画帧位置变化。
                    float left = Math.Max(0f, spriteRect.xMin - 9f);
                    float top = Math.Max(0f, spriteRect.yMin - 9f);
                    float right = Math.Min(_host.width, spriteRect.xMax + 9f);
                    float bottom = Math.Min(_host.height, spriteRect.yMax + 9f);
                    if (right > left && bottom > top) {
                        _hitTarget.SetXY(left, top);
                        _hitTarget.SetSize(right - left, bottom - top);
                        return;
                    }
                }
            }
            // 首次加载和静态立绘回退期间也能正常拖动/右键。
            _hitTarget.SetXY(13f, 8f);
            _hitTarget.SetSize(194f, 238f);
        }
    }
}
