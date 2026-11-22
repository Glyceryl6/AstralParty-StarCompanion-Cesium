#nullable enable
using System;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private GGraph? _walkGraph;
        private GameObject? _walkPreviewObject;
        private bool _walkPreviewLoading;
        private bool _walkActive;
        private int _walkGeneration;
        private float _walkStopAt;
        private float _walkReleaseAt;

        // 部分皮肤只随游戏的 UI 预览资源提供 Walk，保留上一版已验证可用的来源。
        private bool StartWalkPreview(float seconds) {
            if (_skin == null || _walkGraph == null || _walkGraph.isDisposed || _walkPreviewLoading)
                return false;
            // 上次走路正在淡出时，先释放旧实例，再加载新的一次。
            if (_walkReleaseAt > 0f) ReleaseWalkPreview();
            ++_walkGeneration;
            _walkPreviewLoading = true;
            _walkStopAt = 0f;
            PlayWalkAsync(_walkGeneration, _skin, _walkGraph, seconds).Forget();
            return true;
        }

        private async UniTaskVoid PlayWalkAsync(int generation,
            SkinStandingPaintingConfigureItem skin, GGraph graph, float seconds) {
            try {
                // 原游戏 UIRoomHero/ActivityTrial 同样用 Walk 的独立动画资源。
                CharacterAnimator animator = await ExternalAssetManager.inst.PlayAnimationInUI(
                    skin, "Walk", graph, AnimationUiScale());
                if (generation != _walkGeneration || _walkGraph != graph || graph.isDisposed) {
                    if (!graph.isDisposed) ExternalAssetManager.inst.StopAnimationInUI(graph);
                    return;
                }
                _walkPreviewObject = animator.gameObject;
                CompanionUnityCalls.SetFacing(_walkPreviewObject, _faceLeft);
                // Walk 与完整动作控制器采用同一个首页相对缩放比例。
                // 不再按单帧 SpriteRenderer.bounds 缩小角色，也不对其二次偏移。
                _walkActive = true;
                RequestActionVoice("Walk");
                _walkStopAt = Realtime() + Math.Max(0.6f, seconds);
                graph.alpha = 0f;
                graph.visible = true;
                graph.TweenFade(1f, 0.16f);
                if (_animation != null && !_animation.isDisposed)
                    _animation.TweenFade(0f, 0.16f);
                if (_fallbackImage != null && !_fallbackImage.isDisposed)
                    _fallbackImage.visible = false;
                RefreshPetHitArea();
            } catch (Exception ex) {
                if (generation == _walkGeneration) {
                    SdkLog.Warn("StarCompanion", "独立走路动作不可用：" + ex.Message);
                    Tip("当前角色的走路动画不可用。");
                    if (_fallbackImage != null && !_fallbackImage.isDisposed && _previewAnimator == null)
                        _fallbackImage.visible = true;
                }
            } finally {
                _walkPreviewLoading = false;
            }
        }

        private void UpdateWalkPreview(float now) {
            if (_walkActive && _walkStopAt > 0f && now >= _walkStopAt) FinishWalkPreview();
            if (!_walkActive && _walkReleaseAt > 0f && now >= _walkReleaseAt)
                ReleaseWalkPreview();
        }

        private void FinishWalkPreview() {
            _walkActive = false;
            _walkStopAt = 0f;
            _walkReleaseAt = Realtime() + 0.24f;
            if (_animation != null && !_animation.isDisposed && _previewAnimator != null) {
                _animation.visible = true;
                _animation.TweenFade(1f, 0.16f);
            }
            if (_walkGraph != null && !_walkGraph.isDisposed) _walkGraph.TweenFade(0f, 0.16f);
            if (_previewAnimator == null) {
                if (_fallbackImage != null && !_fallbackImage.isDisposed)
                    _fallbackImage.visible = true;
                // 走路预览结束后继续加载完整动作控制器，不让后续操作停在静态画面。
                if (!_animationLoading) _animationDirty = true;
            }
        }

        private void ReleaseWalkPreview() {
            ++_walkGeneration;
            _walkActive = false;
            // 若异步资源尚未返回，禁止并发在同一个 GGraph 上开始新请求。
            _walkPreviewObject = null;
            _walkStopAt = 0f;
            _walkReleaseAt = 0f;
            if (_walkGraph != null && !_walkGraph.isDisposed) {
                try {
                    GTween.Kill(_walkGraph);
                    ExternalAssetManager.inst.StopAnimationInUI(_walkGraph);
                    _walkGraph.visible = false;
                    _walkGraph.alpha = 1f;
                    _walkGraph.SetXY(0f, 0f);
                } catch (Exception) { /* 游戏场景退出时资源可能已被释放。 */ }
            }
            if (_animation != null && !_animation.isDisposed) {
                GTween.Kill(_animation);
                _animation.alpha = 1f;
            }
        }
    }
}
