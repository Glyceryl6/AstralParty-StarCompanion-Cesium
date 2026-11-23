#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private const float BaseAnimationUiScale = 10f;

        /// <summary>
        /// 以游戏首页的 FairyGUI 逻辑尺寸为参照统一放大菜单与角色。
        /// GRoot/UIContentScaler 已负责屏幕像素到 UI 坐标的缩放，这里只增加
        /// 相对原生 UI 的展示尺寸，不再根据 SpriteRenderer 单帧 bounds 反复缩小。
        /// </summary>
        private float PresentationScale() {
            GComponent? page = _home?.UIObject;
            if (page == null || page.isDisposed || page.width < 1f || page.height < 1f)
                return 1.22f;
            float pageRatio = Math.Min(page.width / 1600f, page.height / 900f);
            return Math.Max(1.18f, Math.Min(1.35f, 1.22f * pageRatio));
        }

        private float AnimationUiScale() => BaseAnimationUiScale * PresentationScale() * (_scalePercent / 100f);

        /// <summary>扩大文字及图片时，同时限制菜单的可见尺寸，避免超出主界面。</summary>
        private void ScalePopupToPage(GComponent page, GComponent popup) {
            Rect usable = GetMenuViewport(page);
            // 原版 UI 已经由 FairyGUI 的全局内容缩放器匹配分辨率。
            // 弹窗不再额外放大 1.22 倍，以免字体、原版资源及裁剪边界各用一套比例。
            float scale = Math.Min(1f,
                Math.Min((usable.width - 12f) / Math.Max(1f, popup.width),
                    (usable.height - 12f) / Math.Max(1f, popup.height)));
            popup.SetScale(Math.Max(0.25f, scale), Math.Max(0.25f, scale));
        }

        /// <summary>适配主界面大小变化，角色与静态兜底图使用同一显示比例。</summary>
        private void SyncPortraitScale() {
            float scale = PresentationScale() * (_scalePercent / 100f);
            float animationScale = AnimationUiScale();
            if (_previewAnimator != null && _animation != null && !_animation.isDisposed) {
                float displayedScale = animationScale * (_battleClipPlaying ? _battleScaleFactor : 1f);
                if (Math.Abs(_animation.displayObject.scale.x - displayedScale) > 0.01f)
                    _animation.displayObject.scale = Vector2.one * displayedScale;
            }
            if (_walkActive && _walkGraph != null && !_walkGraph.isDisposed) {
                if (Math.Abs(_walkGraph.displayObject.scale.x - animationScale) > 0.01f)
                    _walkGraph.displayObject.scale = Vector2.one * animationScale;
            }
            if (_fallbackImage != null && !_fallbackImage.isDisposed && _host != null) {
                float width = 194f * scale;
                float height = 238f * scale;
                if (Math.Abs(width - _fallbackImage.width) > 0.5f ||
                    Math.Abs(height - _fallbackImage.height) > 0.5f) {
                    _fallbackImage.SetSize(width, height);
                    _fallbackImage.SetXY((_host.width - width) * 0.5f,
                        (_host.height - height) * 0.5f);
                }
                // 静态兜底和动态图遵循相同朝向，翻转轴以人物中心为准。
                _fallbackImage.scaleX = _faceLeft ? 1f : -1f;
                _fallbackImage.SetXY(_faceLeft ? (_host.width - width) * 0.5f :
                    (_host.width + width) * 0.5f, (_host.height - height) * 0.5f);
            }
        }
    }
}
