#nullable enable
using System;
using System.Collections.Generic;
using Core;
using UI;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        // 战斗界面的攻击、闪避和死亡实际上由 BattleActor 的 Timeline 控制，
        // 与地图上的 Animator 触发器是两套资源。只提取人物 AnimationTrack 的片段，
        // 不播放屏幕过场、摄像机、音频、特效轨道，避免将整段战斗 UI 搬进首页。
        private CharacterAsset? _activeRoleAsset;
        private PlayableGraph _battleGraph;
        private bool _battleClipPlaying;
        private float _battleClipDuration;
        private float _battleBaselineHeight;
        private float _lastIdleSpriteHeight;
        private float _battleScaleFactor = 1f;

        private bool TryPlayBattleTail(string action) {
            if (_previewAnimator?.animator == null || _activeRoleAsset == null || _skin == null)
                return false;
            if (action != "Attack" && action != "Dodge" && action != "Hit" && action != "Die")
                return false;
            AnimationClip? clip = FindBattleAnimation(action);
            if (clip == null) return false;
            return PlayCharacterClip(clip, action);
        }

        private AnimationClip? FindBattleAnimation(string action) {
            if (_activeRoleAsset == null || _skin == null) return null;
            try {
                BattleResourceInfoConfigure? config = _skin.CharacterBattlleRes.GetTimelineAssetName();
                string? timelineName = null;
                if (config != null) {
                    switch (action) {
                        case "Attack":
                            // 对局根据骰点、技能、角色覆盖条件选择具体 Attack，桌宠先取
                            // 当前皮肤提供的第一条可用战斗人物动作，再逐角色完善。
                            if (!config.Attack.TryGetValue(1, out timelineName)) {
                                if (!config.Attack.TryGetValue(0, out timelineName)) {
                                    foreach (var entry in config.Attack) {
                                        if (!string.IsNullOrEmpty(entry.Value)) { timelineName = entry.Value; break; }
                                    }
                                }
                            }
                            break;
                        case "Dodge": timelineName = config.Dodge; break;
                        case "Hit": timelineName = config.Hurt; break;
                        case "Die": timelineName = config.Dead; break;
                    }
                }
                if (!string.IsNullOrEmpty(timelineName) && _activeRoleAsset.timelineAssets != null) {
                    foreach (TimelineAsset timeline in _activeRoleAsset.timelineAssets) {
                        if (timeline != null && timeline.name == timelineName) {
                            AnimationClip? found = ExtractLastActorClip(timeline, action);
                            if (found != null) return found;
                        }
                    }
                }
                // 少数皮肤使用独立片段而不是 Timeline；按名称保守回退。
                if (_activeRoleAsset.animationClips != null) {
                    foreach (AnimationClip candidate in _activeRoleAsset.animationClips) {
                        if (candidate != null && candidate.name.IndexOf(action,
                            StringComparison.OrdinalIgnoreCase) >= 0) return candidate;
                    }
                }
            } catch (Exception) { /* 缺资源时仍使用地图角色 Animator 回退。 */ }
            return null;
        }

        private static AnimationClip? ExtractLastActorClip(TimelineAsset timeline, string action) {
            AnimationClip? chosen = null;
            double chosenScore = double.MinValue;
            foreach (TrackAsset track in timeline.GetOutputTracks()) {
                if (!(track is AnimationTrack)) continue;
                foreach (TimelineClip part in track.GetClips()) {
                    if (!(part.asset is AnimationPlayableAsset playable) || playable.clip == null)
                        continue;
                    AnimationClip candidate = playable.clip;
                    string name = candidate.name ?? "";
                    double score = part.start;
                    if (name.IndexOf(action, StringComparison.OrdinalIgnoreCase) >= 0) score += 10.0;
                    if (name.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Intro", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("CutIn", StringComparison.OrdinalIgnoreCase) >= 0)
                        score -= 30.0;
                    if (score > chosenScore) { chosenScore = score; chosen = candidate; }
                }
            }
            return chosen;
        }

        private bool PlayCharacterClip(AnimationClip clip, string name) {
            if (_previewAnimator?.animator == null) return false;
            StopBattleClip();
            _battleScaleFactor = 1f;
            _battleBaselineHeight = _lastIdleSpriteHeight;
            // 在 Animator 进入战斗片段之前记录原本桌宠的可见高度。
            if (_home?.UIObject != null && _previewObject != null &&
                CompanionUnityCalls.TrySpriteRect(_previewObject,
                    _home.UIObject.displayObject.cachedTransform, out Rect baseline))
                _battleBaselineHeight = baseline.height;
            if (!CompanionUnityCalls.PlayBattleClip(_previewAnimator.animator, clip, out _battleGraph))
                return false;
            _battleClipDuration = Math.Max(0.25f,
                Math.Min(8f, CompanionUnityCalls.ClipLength(clip)));
            _battleClipPlaying = true;
            _runningClip = name;
            return true;
        }

        private void RememberIdleVisualSize() {
            if (_battleClipPlaying || _runningClip != "Idle" ||
                _previewObject == null || _home?.UIObject == null) return;
            if (CompanionUnityCalls.TrySpriteRect(_previewObject,
                _home.UIObject.displayObject.cachedTransform, out Rect visible) &&
                visible.height > 12f && visible.height < _home.UIObject.height * 1.4f &&
                (_lastIdleSpriteHeight <= 0f ||
                    (visible.height > _lastIdleSpriteHeight * 0.65f &&
                     visible.height < _lastIdleSpriteHeight * 1.4f)))
                _lastIdleSpriteHeight = visible.height;
        }

        // 部分皮肤的 Timeline 将角色缩放写进动画曲线，按入场前可见高度
        // 修正 UI 展示缩放，避免播放攻击/闪避时角色突然变成几倍大小。
        private void UpdateBattleVisualScale() {
            if (!_battleClipPlaying || _battleBaselineHeight < 12f ||
                _previewObject == null || _animation == null || _animation.isDisposed ||
                _home?.UIObject == null) return;
            if (!CompanionUnityCalls.TrySpriteRect(_previewObject,
                _home.UIObject.displayObject.cachedTransform, out Rect actual) ||
                actual.height < 1f) return;
            float target = _battleScaleFactor * _battleBaselineHeight / actual.height;
            if (float.IsNaN(target) || float.IsInfinity(target)) return;
            _battleScaleFactor = Math.Max(0.3f, Math.Min(1.08f, target));
            _animation.displayObject.scale = Vector2.one * (AnimationUiScale() * _battleScaleFactor);
        }

        private void StopBattleClip() {
            if (!_battleClipPlaying) return;
            _battleClipPlaying = false;
            _battleClipDuration = 0f;
            _battleBaselineHeight = 0f;
            _battleScaleFactor = 1f;
            CompanionUnityCalls.DestroyBattleGraph(_battleGraph);
            _battleGraph = default;
        }
    }
}
