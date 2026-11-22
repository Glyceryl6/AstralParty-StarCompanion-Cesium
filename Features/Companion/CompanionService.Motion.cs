#nullable enable
using System;
using System.Runtime.CompilerServices;
using Core;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private int _animGeneration;
        private bool _animationLoading;
        private bool _animationDirty;
        private string _desiredClip = "Idle";
        private string _idleClip = "Idle";
        private float _resumeIdleAt;
        private string _runningClip = "";

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float RealtimeRaw() => Time.realtimeSinceStartup;
        private static float Realtime() {
            try { return RealtimeRaw(); }
            catch (Exception) { return 0f; }
        }

        private void InvalidateAnimation() {
            _animGeneration++;
            _animationDirty = true;
            _animationLoading = false;
            _runningClip = "";
            _idleClip = "Idle";
            _resumeIdleAt = 0f;
        }

        private void RequestAnimation(string clip, float seconds) {
            if (_skin == null) return;
            _desiredClip = clip;
            _resumeIdleAt = seconds > 0f ? Realtime() + seconds : 0f;
            _animationDirty = true;
            UpdateAnimation(Realtime());
        }

        private void UpdateAnimation(float now) {
            if (_hero == null || _skin == null || _animation == null || _animation.isDisposed) {
                // 登录进入首页后，角色数据可能稍晚于面板初始化。
                if (_hero == null && _host != null) PopulateInitialHero();
                return;
            }
            if (_resumeIdleAt > 0f && now >= _resumeIdleAt) {
                _resumeIdleAt = 0f;
                _desiredClip = _idleClip;
                _animationDirty = true;
            }
            if (_animationLoading || !_animationDirty) return;
            string clip = _desiredClip == "Idle" ? _idleClip : _desiredClip;
            _animationDirty = false;
            PlayAnimationAsync(clip, _animGeneration, _animation, _skin).Forget();
        }

        private async UniTaskVoid PlayAnimationAsync(string clip, int generation,
            GGraph graph, SkinStandingPaintingConfigureItem skin) {
            _animationLoading = true;
            try {
                // PlayAnimationInUI 与 UIActivityTrialPanel、UIGachaPanel 共用原生资源加载方法。
                await ExternalAssetManager.inst.PlayAnimationInUI(skin, clip, graph, 10f);
                if (generation != _animGeneration || graph.isDisposed) {
                    // 旧资源的异步回调不能误销毁新角色正在显示的同一个 GGraph。
                    if (!graph.isDisposed && !ReferenceEquals(graph, _animation))
                        ExternalAssetManager.inst.StopAnimationInUI(graph);
                    else _animationDirty = true;
                    return;
                }
                _runningClip = clip;
                if (_fallbackImage != null && !_fallbackImage.isDisposed) _fallbackImage.visible = false;
            } catch (Exception ex) {
                if (generation != _animGeneration) return;
                if (clip == "Idle") {
                    // 有些角色没有 Idle 片段，改用原生角色预览已验证使用的 Walk。
                    _idleClip = "Walk";
                    _desiredClip = "Idle";
                    _animationDirty = true;
                } else {
                    if (_fallbackImage != null && !_fallbackImage.isDisposed) _fallbackImage.visible = true;
                    SdkLog.Warn("StarCompanion", "动作 " + clip + " 不可用：" + ex.Message);
                }
            } finally {
                if (generation == _animGeneration) _animationLoading = false;
            }
        }
    }
}
