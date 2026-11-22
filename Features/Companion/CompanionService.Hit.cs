#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        /// <summary>可见立绘边界（首页坐标）；动画加载中使用静态图范围。</summary>
        private Rect GetVisiblePetRect(GComponent page) {
            GComponent? host = _host;
            if (host == null) return default;
            GameObject? visible = _walkActive ? _walkPreviewObject : _previewObject;
            if (visible != null && TryGetVisibleSpriteRect(page, out Rect measured))
                return measured;
            if (_fallbackImage != null && !_fallbackImage.isDisposed && _fallbackImage.visible)
                return new Rect(host.x + _fallbackImage.x, host.y + _fallbackImage.y,
                    _fallbackImage.width, _fallbackImage.height);
            return new Rect(host.x, host.y, host.width, host.height);
        }

        private bool TryGetVisibleSpriteRect(GComponent page, out Rect result) {
            result = default;
            GameObject? visible = _walkActive ? _walkPreviewObject : _previewObject;
            return visible != null && CompanionUnityCalls.TrySpriteRect(visible,
                page.displayObject.cachedTransform, out result) && IsSensiblePetRect(result, page);
        }

        /// <summary>点击层随真正立绘移动，不改变角色缩放或位置。</summary>
        private void RefreshPetHitArea() {
            if (_host == null || _host.isDisposed || _hitTarget == null || _hitTarget.isDisposed ||
                _dragPressed || _home?.UIObject == null || _home.UIObject.isDisposed) return;
            GComponent page = _home.UIObject;
            Rect visible = GetVisiblePetRect(page);
            const float hitPadding = 12f;
            float left = Math.Max(0f, visible.xMin - hitPadding);
            float top = Math.Max(0f, visible.yMin - hitPadding);
            float right = Math.Min(page.width, visible.xMax + hitPadding);
            float bottom = Math.Min(page.height, visible.yMax + hitPadding);
            if (right <= left + 8f || bottom <= top + 8f) return;
            // 命中区域使用 host 局部坐标。v0.1.2+ 曾用首页坐标给 host 子组件，
            // 同时切换父级，导致位置变更时出现不可预期的命中错位。
            _hitTarget.SetXY(left - _host.x, top - _host.y);
            _hitTarget.SetSize(right - left, bottom - top);
        }

        private static bool IsSensiblePetRect(Rect actual, GComponent page) {
            // 排除骨骼/特效在加载首帧产生的零尺寸、无穷值或全屏异常边界。
            if (float.IsNaN(actual.xMin) || float.IsNaN(actual.yMin) ||
                float.IsNaN(actual.width) || float.IsNaN(actual.height) ||
                float.IsInfinity(actual.width) || float.IsInfinity(actual.height)) return false;
            if (actual.width < 22f || actual.height < 36f ||
                actual.width > Math.Max(430f, page.width * 0.55f) ||
                actual.height > Math.Max(470f, page.height * 0.88f)) return false;
            return actual.xMax > 0f && actual.yMax > 0f &&
                actual.xMin < page.width && actual.yMin < page.height;
        }
    }
}
