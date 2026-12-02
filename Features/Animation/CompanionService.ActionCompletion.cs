#nullable enable
using System;
using CesiumLoader.SDK.Logging;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private float _actionStartedAt;
        private int _actionStartHash;
        private int _actionStateHash;
        private float _actionLastProgress;
        private float _actionLastLength;
        private bool _actionLastLoops;
        private float _actionLoopEnd = -1f;
        private AnimationClip? _actionObservedClip;
        private bool _actionPoseHeld;
        private Animator? _heldAnimator;
        private float _heldAnimatorSpeed = 1f;
        private bool _actionProgressWarned;

        private void ResetActionProgress() {
            if (_heldAnimator != null) CompanionUnityCalls.RestoreAnimatorSpeed(_heldAnimator, _heldAnimatorSpeed);
            _heldAnimator = null;
            _heldAnimatorSpeed = 1f;
            _actionStartedAt = 0f;
            _actionStartHash = 0;
            _actionStateHash = 0;
            _actionLastProgress = 0f;
            _actionLastLength = 0f;
            _actionLastLoops = false;
            _actionLoopEnd = -1f;
            _actionObservedClip = null;
            _actionPoseHeld = false;
            _actionSawState = false;
            _actionProgressWarned = false;
        }

        private void UpdateActionCompletion(float now) {
            if (_resumeIdleAt <= 0f) {
                // 待机不主动配音；清理可能残留的播放回调。
                if (!_walkActive && !_walkPreviewLoading && _desiredClip == "Idle" && _actionVoice != null)
                    IsActionVoicePending(now);
                return;
            }
            bool refereePending = UpdateRefereeActionAudio(now);
            bool battleEffectPending = UpdateBattleEffectAudio(now);
            bool voicePending = IsActionVoicePending(now) || refereePending || battleEffectPending;
            ArmAnimationSfxMute(.35f);
            // 必须逐帧观察动作，即使语音还没播完也要及时保存最后姿态。
            bool animationDone = HasActionReachedFinalFrame(now, voicePending);
            if (!animationDone || voicePending) return;
            _resumeIdleAt = 0f;
            _requestedActionDuration = 0f;
            _desiredClip = "Idle";
            RestoreControllerPose();
            _animationDirty = false;
        }

        private AnimationClip? FindActionCompletionClip(Animator animator) {
            string name = _runningClip;
            AnimationClip? Match(AnimationClip[] clips) {
                foreach (AnimationClip clip in clips) {
                    if (clip == null) continue;
                    string candidate = CompanionUnityCalls.Name(clip);
                    if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase) ||
                        (name == "Die" && (string.Equals(candidate, "Dead", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(candidate, "Death", StringComparison.OrdinalIgnoreCase)))) return clip;
                }
                return null;
            }
            AnimationClip? found = Match(CompanionUnityCalls.Clips(animator));
            if (found != null) return found;
            if (_activeRoleAsset?.animationClips != null) return Match(_activeRoleAsset.animationClips.ToArray());
            return null;
        }

        private bool ContinueObservedClip(float progress) {
            AnimationClip? clip = _actionObservedClip;
            if (clip == null || !PlayCharacterClip(clip, _runningClip)) return false;
            // 原控制器可能自带退出过渡，改用同一个动作片段接着播放，不重新触发语音。
            _battleClipLoops = _actionLastLoops;
            float seconds = Math.Max(0f, progress) * _battleClipDuration;
            if (!_battleClipLoops) seconds = Math.Min(_battleClipDuration, seconds);
            if (seconds > 0f && CompanionUnityCalls.SeekGraph(_battleGraph, seconds))
                _battleClipStartedAt -= seconds;
            return true;
        }

        private bool HasActionReachedFinalFrame(float now, bool voicePending) {
            if (_actionPoseHeld) return true;
            if (_battleClipPlaying)
                return CompanionUnityCalls.PlaybackComplete(_battleGraph, _battleClipDuration, _battleClipLoops,
                    now - _battleClipStartedAt, now >= _resumeIdleAt, voicePending,
                    ref _battleLoopEnd, ref _battlePoseHeld);
            Animator? animator = _previewAnimator?.animator;
            if (animator == null || string.IsNullOrEmpty(_runningClip)) return now >= _resumeIdleAt;
            if (CompanionUnityCalls.TryMotionStates(animator, _runningClip, out var current, out var next)) {
                bool CurrentMatches(CompanionUnityCalls.MotionState state) => state.Hash != 0 &&
                    (state.Matches || (_actionStateHash != 0 && state.Hash == _actionStateHash) ||
                        (!_actionSawState && state.Hash != _baseStateHash && state.Hash != _actionStartHash));
                bool useNext = CurrentMatches(next) && !CurrentMatches(current);
                var state = useNext ? next : current;
                if (CurrentMatches(state)) {
                    bool entered = !_actionSawState || state.Hash != _actionStateHash;
                    _actionSawState = true;
                    _actionStateHash = state.Hash;
                    _actionLastProgress = Math.Max(0f, state.Progress);
                    _actionLastLength = !float.IsNaN(state.Length) && !float.IsInfinity(state.Length) ? Math.Max(0f, state.Length) : 0f;
                    _actionLastLoops = state.Looping;
                    if (entered || _actionObservedClip == null)
                        _actionObservedClip = CompanionUnityCalls.MotionClip(animator, useNext) ?? FindActionCompletionClip(animator);
                    // 若状态已经开始向待机混合，原动画可能永远到不了 1.0。
                    // 按观察到的进度续播真实片段，保证非循环动作的尾帧不会被吞掉。
                    if (!useNext && next.Hash != 0 && next.Hash == _baseStateHash &&
                        next.Hash != state.Hash && ContinueObservedClip(state.Progress)) return false;
                    if (state.Looping) {
                        if (voicePending || now < _resumeIdleAt) { _actionLoopEnd = -1f; return false; }
                        if (_actionLoopEnd < 0f) _actionLoopEnd = Math.Max(1f, (float)Math.Ceiling(state.Progress));
                        return state.Progress >= _actionLoopEnd;
                    }
                    if (state.Progress < 1f) return false;
                    // 非循环的死亡等动作只播一次：完成后冻结，不通过循环/重复触发拉长时间。
                    if (voicePending) {
                        if (CompanionUnityCalls.TryFreezeAnimator(animator, out _heldAnimatorSpeed)) {
                            _heldAnimator = animator;
                            _actionPoseHeld = true;
                            return true;
                        }
                        if (ContinueObservedClip(1f)) return false;
                    }
                    return !voicePending;
                }
                if (_actionSawState) {
                    // 已退出动作状态（包括低帧率错过过渡）；有实际片段就补完剩余部分。
                    if (ContinueObservedClip(_actionLastProgress)) return false;
                    WarnActionProgress("动作已退出原状态，无法取得片段续播");
                    return now >= Math.Max(_resumeIdleAt, _actionStartedAt + _actionLastLength);
                }
            }
            // 触发器需要至少一帧进入状态。控制器没有相应状态时使用确切的独立片段。
            if (now < _actionStartedAt + .75f) return false;
            _actionObservedClip = FindActionCompletionClip(animator);
            if (_actionObservedClip != null) {
                _actionLastLoops = CompanionUnityCalls.ClipLoops(_actionObservedClip);
                if (ContinueObservedClip(0f)) return false;
            }
            WarnActionProgress("无法读取动作状态或实际片段，使用原有时长等待");
            return now >= _resumeIdleAt;
        }

        private void WarnActionProgress(string message) {
            if (_actionProgressWarned) return;
            _actionProgressWarned = true;
            SdkLog.Warn("StarCompanion", _runningClip + "：" + message);
        }
    }
}
