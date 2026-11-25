#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Audio;
using CesiumLoader.SDK.Logging;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 只记录当前桌宠 Animator 上 CharacterAnimationAudio 的音效配置 ID。
        // 包括死亡等状态的原版音效，启用语音时不得无条件拦截。
        // 语音开关关闭时，在本次动作的短时间窗口内过滤这些事件。
        // 这与 RequestActionVoice 的 Wwise 语音是两条独立播放路径。
        private readonly HashSet<int> _ownAnimationSfxIds = new HashSet<int>();
        private bool _soundHooked;
        private float _muteAnimationSfxUntil;
        private float _muteUnmatchedSfxUntil;

        private void SyncAnimationSfxIds(Animator animator) {
            _ownAnimationSfxIds.Clear();
            foreach (CharacterAnimationAudio behaviour in CompanionUnityCalls.AnimationSounds(animator)) {
                if (behaviour != null && !behaviour.Debut && behaviour.audioEventID > 0)
                    _ownAnimationSfxIds.Add(behaviour.audioEventID);
            }
            SyncAnimationSoundFilter();
        }

        private void ArmAnimationSfxMute(float seconds) {
            if (CanPlayIndividualVoice()) return;
            _muteAnimationSfxUntil = Math.Max(_muteAnimationSfxUntil,
                Realtime() + Math.Max(0.6f, seconds + 0.45f));
        }

        private void ArmUnmatchedAnimationSfxMute(float seconds) {
            _muteUnmatchedSfxUntil = Math.Max(_muteUnmatchedSfxUntil,
                Realtime() + Math.Max(0.6f, seconds + 0.25f));
            SyncAnimationSoundFilter();
        }

        private void ClearUnmatchedAnimationSfxMute() {
            _muteUnmatchedSfxUntil = 0f;
            SyncAnimationSoundFilter();
        }

        private void SyncAnimationSoundFilter() {
            bool shouldHook = (!CanPlayIndividualVoice() || Realtime() <= _muteUnmatchedSfxUntil) &&
                _previewAnimator != null &&
                _ownAnimationSfxIds.Count > 0 && _home != null;
            if (shouldHook == _soundHooked) return;
            try {
                if (shouldHook) {
                    AudioEvents.BeforeSoundPlay += OnBeforeCompanionSound;
                    // 首次播放可能早于 SDK 的定时自动安装，立即尝试绑定 Stage。
                    AudioEvents.EnsureHooked();
                } else AudioEvents.BeforeSoundPlay -= OnBeforeCompanionSound;
                _soundHooked = shouldHook;
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "桌宠动画音效过滤不可用：" + ex.Message);
            }
        }

        private void OnBeforeCompanionSound(object? sender, SoundPlayEventArgs e) {
            bool unmatchedAction = Realtime() <= _muteUnmatchedSfxUntil;
            if ((CanPlayIndividualVoice() && !unmatchedAction) || _previewAnimator == null ||
                _home == null || (!unmatchedAction && Realtime() > _muteAnimationSfxUntil)) return;
            if (_ownAnimationSfxIds.Contains(e.EventConfigId)) e.Cancel = true;
        }

        private void ClearAnimationSoundFilter() {
            _ownAnimationSfxIds.Clear();
            _muteAnimationSfxUntil = 0f;
            _muteUnmatchedSfxUntil = 0f;
            if (!_soundHooked) return;
            try { AudioEvents.BeforeSoundPlay -= OnBeforeCompanionSound; }
            catch (Exception) { /* SDK 已被游戏卸载。 */ }
            _soundHooked = false;
        }
    }
}
