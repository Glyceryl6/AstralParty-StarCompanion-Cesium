#nullable enable
using System;
using System.Runtime.CompilerServices;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using Tools;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private int _animGeneration;
        private bool _animationLoading;
        private bool _animationDirty;
        private string _desiredClip = "Idle";
        private float _resumeIdleAt;
        private float _requestedActionDuration;
        private string _runningClip = "";
        private string _activeBool = "";
        private bool _playingPlayable;
        private CharacterAnimator? _previewAnimator;
        private GameObject? _previewObject;
        private bool _hasPrefabHandle;
        private AsyncOperationHandle<UnityEngine.Object> _prefabHandle;
        private bool _hasRoleHandle;
        private AsyncOperationHandle<object> _roleHandle;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float RealtimeRaw() => Time.realtimeSinceStartup;
        private static float Realtime() {
            try { return RealtimeRaw(); }
            catch (Exception) { return 0f; }
        }

        private void InvalidateAnimation() {
            _animGeneration++;
            _animationLoading = false;
            _animationDirty = true;
            _desiredClip = "Idle";
            _runningClip = "";
            _resumeIdleAt = 0f;
            _requestedActionDuration = 0f;
            ReleasePreview();
        }

        private void RequestAnimation(string clip, float seconds) {
            if (_skin == null) return;
            _desiredClip = clip;
            // 从实际播放开始计时，避免首次加载动画资源时把动作时长耗尽。
            _resumeIdleAt = 0f;
            _requestedActionDuration = seconds;
            _animationDirty = true;
            UpdateAnimation(Realtime());
        }

        private void UpdateAnimation(float now) {
            if (_hero == null || _skin == null || _animation == null || _animation.isDisposed) {
                if (_hero == null && _host != null) PopulateInitialHero();
                return;
            }
            if (_resumeIdleAt > 0f && now >= _resumeIdleAt) {
                _resumeIdleAt = 0f;
                _requestedActionDuration = 0f;
                _desiredClip = "Idle";
                _animationDirty = true;
            }
            if (_animationLoading) return;
            if (_previewAnimator == null) {
                if (!_animationDirty) return;
                _animationDirty = false;
                // 对局动作来自角色动画控制器，不能继续调用只载入 Walk/Idle
                // 等单独预览片段的 ExternalAssetManager.PlayAnimationInUI。
                _animationLoading = true;
                InitializePreviewAsync(_animGeneration, _animation, _skin).Forget();
                return;
            }
            if (!_animationDirty) return;
            _animationDirty = false;
            if (_desiredClip == "Idle" && _playingPlayable) {
                // Playable 独立片段播放过后重新挂上 AnimatorController，保证真正恢复待机。
                ReleasePreview();
                _animationDirty = true;
                UpdateAnimation(now);
                return;
            }
            if (!TryPlayControllerAction(_desiredClip)) {
                if (_desiredClip != "Idle") Tip("当前角色没有“" + _desiredClip + "”动作，已恢复待机。");
                _desiredClip = "Idle";
                _resumeIdleAt = 0f;
                _requestedActionDuration = 0f;
                TryPlayControllerAction("Idle");
            } else if (_desiredClip != "Idle" && _requestedActionDuration > 0f) {
                _resumeIdleAt = now + _requestedActionDuration;
            }
        }

        private async UniTaskVoid InitializePreviewAsync(int generation, GGraph graph,
            SkinStandingPaintingConfigureItem skin) {
            AsyncOperationHandle<UnityEngine.Object> prefabHandle = default;
            AsyncOperationHandle<object> roleHandle = default;
            bool hasPrefab = false;
            bool hasRole = false;
            GameObject? created = null;
            try {
                // 使用与游戏本体相同的预览角色实例 + 与对局相同的 CharacterAsset 动画控制器。
                prefabHandle = await AddressableHelper.LoadAssetAsync<UnityEngine.Object>("ExternalAnimationInstance");
                hasPrefab = true;
                if (generation != _animGeneration || graph.isDisposed) return;
                string roleKey = skin.GetCharacterLabel() + "_" + AddressableLabel.GetPlatformLabel();
                roleHandle = await AddressableHelper.LoadAssetAsync<object>(roleKey);
                hasRole = true;
                if (generation != _animGeneration || graph.isDisposed) return;

                GameObject? template = prefabHandle.Result as GameObject;
                CharacterAsset? roleAsset = roleHandle.Result as CharacterAsset;
                if (template == null || roleAsset?.animationController == null)
                    throw new InvalidOperationException("预览角色资源或对局动作控制器缺失");

                created = CompanionUnityCalls.Instantiate(template);
                if (created == null) throw new InvalidOperationException("无法创建桌宠动画对象");
                CharacterAnimator? character = CompanionUnityCalls.Character(created);
                if (character == null || character.animator == null)
                    throw new InvalidOperationException("角色预览对象缺少动画组件");
                if (!CompanionUnityCalls.SetController(character.animator, roleAsset.animationController) ||
                    !CompanionUnityCalls.Rebind(character.animator))
                    throw new InvalidOperationException("角色动作控制器初始化失败");
                float scale = skin.SkinScale.Count > 0 ? skin.SkinScale[0] * 4f : 4f;
                character.defaultAnimationScale = scale;
                if (generation != _animGeneration || graph.isDisposed) return;

                if (graph.displayObject is GoWrapper wrapper) wrapper.wrapTarget = created;
                else graph.SetNativeObject(new GoWrapper(created));
                graph.displayObject.scale = Vector2.one * 10f;
                graph.visible = true;
                _previewAnimator = character;
                _previewObject = created;
                _prefabHandle = prefabHandle;
                _roleHandle = roleHandle;
                _hasPrefabHandle = true;
                _hasRoleHandle = true;
                hasPrefab = false;
                hasRole = false;
                created = null;
                if (_fallbackImage != null && !_fallbackImage.isDisposed)
                    _fallbackImage.visible = false;
                _animationDirty = true;
            } catch (Exception ex) {
                if (generation == _animGeneration) {
                    SdkLog.Warn("StarCompanion", "角色对局动作初始化失败：" + ex.Message);
                    if (_fallbackImage != null && !_fallbackImage.isDisposed)
                        _fallbackImage.visible = true;
                    // 本次失败停止自动重试，以免每帧重复尝试加载不存在的资源。
                    _animationDirty = false;
                }
            } finally {
                CompanionUnityCalls.Destroy(created);
                if (hasRole) Addressables.Release(roleHandle);
                if (hasPrefab) Addressables.Release(prefabHandle);
                if (generation == _animGeneration) {
                    _animationLoading = false;
                    if (_previewAnimator != null) UpdateAnimation(Realtime());
                }
            }
        }

        private bool TryPlayControllerAction(string clip) {
            CharacterAnimator? character = _previewAnimator;
            if (character == null || character.animator == null) return false;
            Animator animator = character.animator;
            if (clip == "Idle") {
                // 默认状态交由原版 Animator 状态机恢复，不查找不存在的 Idle 地址资源。
                _activeBool = "";
                if (!CompanionUnityCalls.Rebind(animator)) return false;
                _runningClip = "Idle";
                return true;
            }
            if (!string.IsNullOrEmpty(_activeBool)) {
                SetBoolIfPresent(animator, _activeBool, false);
                _activeBool = "";
            }
            // 移动与死亡是 Animator 的布尔状态，其余多为触发器。
            if (clip == "Walk" || clip == "Walk-Back" || clip == "Die" ||
                clip == "Hospitalized" || clip == "Sleep") {
                if (SetBoolIfPresent(animator, clip, true)) {
                    _activeBool = clip;
                    _runningClip = clip;
                    return true;
                }
            }
            if (TriggerIfPresent(animator, clip)) {
                _runningClip = clip;
                return true;
            }
            // 角色之间存在 Hit_01/Hit_02 等命名差异。
            if (clip == "Hit" && (TriggerIfPresent(animator, "Hit_01") ||
                TriggerIfPresent(animator, "Hit_02"))) {
                _runningClip = clip;
                return true;
            }
            if (clip == "Cry" && TriggerIfPresent(animator, "Lose")) {
                _runningClip = clip;
                return true;
            }
            if (clip == "Talent" && SetBoolIfPresent(animator, "Talenting", true)) {
                _activeBool = "Talenting";
                _runningClip = clip;
                return true;
            }
            if (CompanionUnityCalls.HasState(animator, clip) &&
                CompanionUnityCalls.Play(animator, clip)) {
                _runningClip = clip;
                return true;
            }
            // 有些角色动画以独立 Clip 保存，而不在动画控制器参数中；优先用
            // 原版 CharacterAnimator 的 Playable 播放，结束后重新建立状态机。
            foreach (AnimationClip candidate in CompanionUnityCalls.Clips(animator)) {
                if (candidate != null && string.Equals(CompanionUnityCalls.Name(candidate), clip, StringComparison.OrdinalIgnoreCase)) {
                    character.PlayAnimationByPlayable(candidate);
                    _playingPlayable = true;
                    _runningClip = clip;
                    return true;
                }
            }
            return false;
        }

        private static bool SetBoolIfPresent(Animator animator, string name, bool value) {
            foreach (AnimatorControllerParameter param in CompanionUnityCalls.Parameters(animator)) {
                if (param.name == name && param.type == AnimatorControllerParameterType.Bool) {
                    return CompanionUnityCalls.SetBool(animator, name, value);
                }
            }
            return false;
        }

        private static bool TriggerIfPresent(Animator animator, string name) {
            foreach (AnimatorControllerParameter param in CompanionUnityCalls.Parameters(animator)) {
                if (param.name == name && param.type == AnimatorControllerParameterType.Trigger) {
                    return CompanionUnityCalls.Trigger(animator, name);
                }
            }
            return false;
        }

        private void ReleasePreview() {
            _previewAnimator = null;
            _playingPlayable = false;
            _activeBool = "";
            GGraph? graph = _animation;
            if (graph != null && !graph.isDisposed) {
                try {
                    if (graph.displayObject is GoWrapper wrapper) wrapper.wrapTarget = null;
                    graph.visible = false;
                } catch (Exception) { /* UI 退出时资源可能先行释放。 */ }
            }
            if (_previewObject != null) {
                CompanionUnityCalls.Destroy(_previewObject);
                _previewObject = null;
            }
            if (_hasRoleHandle) {
                try { Addressables.Release(_roleHandle); }
                catch (Exception) { /* 尽量释放已加载的资源。 */ }
                _hasRoleHandle = false;
            }
            if (_hasPrefabHandle) {
                try { Addressables.Release(_prefabHandle); }
                catch (Exception) { /* 尽量释放已加载的资源。 */ }
                _hasPrefabHandle = false;
            }
        }
    }
}
