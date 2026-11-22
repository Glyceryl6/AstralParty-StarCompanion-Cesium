#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        /// <summary>
        /// GoWrapper 绘制的角色不是有尺寸的 FairyGUI 图片：精灵可超出 GGraph/host。
        /// 点击层独立挂在 HomePanel，使用与页面一致的坐标系，不能裁剪到 host。
        /// 本方法仅移动透明点击层，绝不改动角色渲染对象的尺寸或位置。
        /// </summary>
        private void RefreshPetHitArea() {
            if (_host == null || _host.isDisposed || _hitTarget == null || _hitTarget.isDisposed ||
                _dragPressed || _home?.UIObject == null || _home.UIObject.isDisposed) return;

            GComponent page = _home.UIObject;
            // 动画未加载、切换角色或预览对象不在渲染层时的稳定兜底命中区。
            // 独立于 host 的尺寸，可覆盖原版预览比 GGraph 更大的部分。
            Rect hit = new Rect(_host.x - 26f, _host.y - 34f,
                _host.width + 52f, _host.height + 68f);

            GameObject? visible = _walkActive ? _walkPreviewObject : _previewObject;
            if (visible != null && CompanionUnityCalls.TrySpriteRect(visible,
                    page.displayObject.cachedTransform, out Rect actual) &&
                IsSensiblePetRect(actual, page)) {
                // Unity 世界精灵边界已经被换算成 HomePanel 的本地坐标，
                // 不应再减去 host.x/y，亦不应裁剪为 host 的 220×252。
                hit = new Rect(actual.xMin - 14f, actual.yMin - 14f,
                    actual.width + 28f, actual.height + 28f);
            }

            float left = Math.Max(0f, hit.xMin);
            float top = Math.Max(0f, hit.yMin);
            float right = Math.Min(page.width, hit.xMax);
            float bottom = Math.Min(page.height, hit.yMax);
            if (right <= left + 8f || bottom <= top + 8f) return;
            _hitTarget.SetXY(left, top);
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
