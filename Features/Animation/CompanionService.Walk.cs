#nullable enable
using System;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Playables;
using UnityEngine.ResourceManagement.AsyncOperations;
using Tools;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private GGraph? _walkGraph;
        private GameObject? _walkPreviewObject;
        private bool _walkPreviewLoading;
        private bool _walkActive;
        private int _walkGeneration;
        private float _walkStopAt;
        private float _walkReleaseAt;
        private float _walkStartedAt;
        private float _walkClipLength;
        private bool _walkClipLoops;
        private double _walkLoopEnd = -1;
        private bool _walkPoseHeld;
        private PlayableGraph _walkPlayable;
        private bool _walkPlayableCreated;
        private bool _hasWalkPrefab;
        private bool _hasWalkClip;
        private AsyncOperationHandle<UnityEngine.Object> _walkPrefabHandle;
        private AsyncOperationHandle<UnityEngine.Object> _walkClipHandle;

        // 独立 Walk 使用原版 ExternalAssetManager 的预制体和资源键，
        // 但由桌宠持有播放图，才能读到实际时长和周期进度。
        private bool StartWalkPreview(float seconds) {
            if (_skin == null || _walkGraph == null || _walkGraph.isDisposed || _walkPreviewLoading)
                return false;
            if (_walkReleaseAt > 0f || _walkPreviewObject != null) ReleaseWalkPreview();
            ++_walkGeneration;
            _walkPreviewLoading = true;
            _walkStopAt = 0f;
            PlayWalkAsync(_walkGeneration, _skin, _walkGraph, seconds).Forget();
            return true;
        }

        private async UniTaskVoid PlayWalkAsync(int generation,
            SkinStandingPaintingConfigureItem skin, GGraph graph, float seconds) {
            AsyncOperationHandle<UnityEngine.Object> prefab = default, asset = default;
            bool hasPrefab = false, hasAsset = false, hasGraph = false;
            GameObject? created = null;
            PlayableGraph playable = default;
            try {
                prefab = Addressables.LoadAssetAsync<UnityEngine.Object>("ExternalAnimationInstance");
                hasPrefab = true;
                await prefab;
                if (generation != _walkGeneration || graph.isDisposed) return;
                string key = skin.GetCharacterLabel() + "_Walk_" + AddressableLabel.GetPlatformLabel();
                asset = Addressables.LoadAssetAsync<UnityEngine.Object>(key);
                hasAsset = true;
                await asset;
                if (generation != _walkGeneration || graph.isDisposed) return;
                if (!(prefab.Result is GameObject template) || !(asset.Result is AnimationClip clip))
                    throw new InvalidOperationException("缺少独立走路动画资源");
                created = CompanionUnityCalls.Instantiate(template);
                if (created == null) throw new InvalidOperationException("无法创建独立走路角色");
                CharacterAnimator? character = CompanionUnityCalls.Character(created);
                if (character?.animator == null) throw new InvalidOperationException("缺少走路动画组件");
                character.defaultAnimationScale = skin.SkinScale.Count > 0 ? skin.SkinScale[0] * 4f : 4f;
                if (!CompanionUnityCalls.PlayBattleClip(character.animator, clip, out playable))
                    throw new InvalidOperationException("无法播放独立走路片段");
                hasGraph = true;
                if (graph.displayObject is GoWrapper wrapper) wrapper.wrapTarget = created;
                else graph.SetNativeObject(new GoWrapper(created));
                graph.displayObject.scale = Vector2.one * AnimationUiScale();
                _walkPreviewObject = created;
                _walkPlayable = playable;
                _walkPlayableCreated = true;
                _walkClipLength = Math.Max(.001f, CompanionUnityCalls.ClipLength(clip));
                _walkClipLoops = CompanionUnityCalls.ClipLoops(clip, true);
                _walkLoopEnd = -1;
                _walkPoseHeld = false;
                _walkPrefabHandle = prefab;
                _walkClipHandle = asset;
                _hasWalkPrefab = _hasWalkClip = true;
                created = null;
                hasPrefab = hasAsset = hasGraph = false;
                CompanionUnityCalls.SetFacing(_walkPreviewObject, _faceLeft);
                _walkActive = true;
                RequestActionVoice("Walk");
                _walkStartedAt = Realtime();
                _walkStopAt = _walkStartedAt + Math.Max(.6f, seconds);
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
                    ReleaseWalkPreview();
                    ClearRefereeActionAudio();
                    SdkLog.Warn("StarCompanion", "独立走路动作不可用：" + ex.Message);
                    Tip("当前角色的走路动画不可用。");
                    if (_fallbackImage != null && !_fallbackImage.isDisposed && _previewAnimator == null)
                        _fallbackImage.visible = true;
                    if (_previewAnimator == null && !_animationLoading) _animationDirty = true;
                }
            } finally {
                if (hasGraph) CompanionUnityCalls.DestroyBattleGraph(playable);
                CompanionUnityCalls.Destroy(created);
                if (hasAsset) { try { Addressables.Release(asset); } catch (Exception) { } }
                if (hasPrefab) { try { Addressables.Release(prefab); } catch (Exception) { } }
                // StartWalkPreview 禁止上一请求结束之前在同一个 GGraph 上并发加载。
                _walkPreviewLoading = false;
            }
        }

        private void UpdateWalkPreview(float now) {
            if (_walkActive && _walkStopAt > 0f) {
                bool voicePending = IsActionVoicePending(now);
                if (CompanionUnityCalls.PlaybackComplete(_walkPlayable, _walkClipLength, _walkClipLoops,
                    now - _walkStartedAt, now >= _walkStopAt, voicePending,
                    ref _walkLoopEnd, ref _walkPoseHeld) && !voicePending) FinishWalkPreview();
            }
            if (!_walkActive && _walkReleaseAt > 0f && now >= _walkReleaseAt)
                ReleaseWalkPreview();
        }

        private void FinishWalkPreview() {
            ClearRefereeActionAudio();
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
                if (!_animationLoading) _animationDirty = true;
            }
        }

        private void ReleaseWalkPreview() {
            ++_walkGeneration;
            _walkActive = false;
            _walkStopAt = 0f;
            _walkReleaseAt = 0f;
            _walkStartedAt = 0f;
            _walkClipLength = 0f;
            _walkLoopEnd = -1;
            _walkPoseHeld = false;
            if (_walkPlayableCreated) CompanionUnityCalls.DestroyBattleGraph(_walkPlayable);
            _walkPlayable = default;
            _walkPlayableCreated = false;
            if (_walkGraph != null && !_walkGraph.isDisposed) {
                try {
                    GTween.Kill(_walkGraph);
                    if (_walkGraph.displayObject is GoWrapper wrapper) wrapper.wrapTarget = null;
                    _walkGraph.visible = false;
                    _walkGraph.alpha = 1f;
                    _walkGraph.SetXY(0f, 0f);
                } catch (Exception) { }
            }
            CompanionUnityCalls.Destroy(_walkPreviewObject);
            _walkPreviewObject = null;
            if (_hasWalkClip) { try { Addressables.Release(_walkClipHandle); } catch (Exception) { } }
            if (_hasWalkPrefab) { try { Addressables.Release(_walkPrefabHandle); } catch (Exception) { } }
            _hasWalkClip = _hasWalkPrefab = false;
            if (_animation != null && !_animation.isDisposed) {
                GTween.Kill(_animation);
                _animation.alpha = 1f;
            }
        }
    }
}
