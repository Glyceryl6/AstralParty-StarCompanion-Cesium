#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Audio;
using UI;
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
        private readonly HashSet<int> _cheerNativeVoiceIds = new HashSet<int>();
        private int _cheerVoiceEvent;

        // 原版 CharacterAnimationAudio 通过 Stage 播放，桌宠又会主动播放 WinVoice。
        // 只过滤当前角色控制器中可明确识别为欢呼台词的事件，不屏蔽脚步、UI 等普通音效。
        // 同一个 Wwise Event 可能具有多个配表 ID，按 EventID 去重。
        private void PrepareCheerVoice() {
            ClearCheerVoice();
            if (!CanPlayIndividualVoice() || _skin == null) return;
            try {
                CharacterVoiceConfigure? voice = _skin.Voice.GetVoiceConfigure();
                if (voice == null) return;
                StaticConfigure.Audio.EventDict.TryGetValue(voice.WinVoice, out var win);
                var stateIds = new HashSet<int>();
                Animator? animator = _previewAnimator?.animator;
                if (animator != null) {
                    int hash = CompanionUnityCalls.FindState(animator, "Cheer");
                    foreach (CharacterAnimationAudio audio in CompanionUnityCalls.StateAnimationSounds(animator, hash)) {
                        if (audio != null && !audio.Debut && audio.audioEventID > 0)
                            stateIds.Add(audio.audioEventID);
                    }
                }
                var voiceIds = new HashSet<int> { voice.WinVoice, voice.AchieveVoice, voice.AtkVoice,
                    voice.CardVoice, voice.DefVoice, voice.EventVoice, voice.KillVoice, voice.LvUpVoice,
                    voice.MoveVoice, voice.SelectVoice, voice.ShopVoice, voice.SkillVoice, voice.AwakeVoice,
                    voice.FanfareVoice };
                var alternatives = new List<int>();
                var eventIds = new HashSet<uint>();
                var candidates = new HashSet<int>(_ownAnimationSfxIds);
                candidates.UnionWith(stateIds);
                foreach (int id in candidates) {
                    if (!StaticConfigure.Audio.EventDict.TryGetValue(id, out var audio) || audio.EventID == 0u)
                        continue;
                    string name = audio.EventName.ToLowerInvariant();
                    bool same = id == voice.WinVoice || (win != null && win.EventID == audio.EventID);
                    bool voiceName = !name.Contains("stop") &&
                        (name.Contains("voice") || name.Contains("_vo_") || name.StartsWith("vo_", StringComparison.Ordinal));
                    bool bound = stateIds.Contains(id) && (voiceIds.Contains(id) || voiceName);
                    bool named = stateIds.Count == 0 && voiceName && (name.Contains("cheer") || name.Contains("win"));
                    if (!same && !bound && !named) continue;
                    _cheerNativeVoiceIds.Add(id);
                    if (!Core.GameSettings.angelMode || !audio.IsBlock) {
                        if (eventIds.Add(audio.EventID)) alternatives.Add(id);
                    }
                }
                // 多个明确的台词事件只选一个；同一随机容器只提交一次，让 Wwise 自行选择其变体。
                _cheerVoiceEvent = alternatives.Count > 0 ? alternatives[_voiceRandom.Next(alternatives.Count)] : voice.WinVoice;
                SyncAnimationSoundFilter();
            } catch (Exception ex) {
                ClearCheerVoice();
                WarnVoiceOnce("读取欢呼语音失败：" + ex.Message);
            }
        }

        private void ClearCheerVoice() {
            if (_cheerNativeVoiceIds.Count == 0 && _cheerVoiceEvent == 0) return;
            _cheerNativeVoiceIds.Clear();
            _cheerVoiceEvent = 0;
            SyncAnimationSoundFilter();
        }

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
            bool shouldHook = (!CanPlayIndividualVoice() || Realtime() <= _muteUnmatchedSfxUntil ||
                _cheerNativeVoiceIds.Count > 0 || _mappedNativeSoundIds.Count > 0) &&
                _previewAnimator != null &&
                (_ownAnimationSfxIds.Count > 0 || _cheerNativeVoiceIds.Count > 0 || _mappedNativeSoundIds.Count > 0) && _home != null;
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
            if (_home != null && _previewAnimator != null && _desiredClip == "Cheer" &&
                _cheerNativeVoiceIds.Contains(e.EventConfigId)) {
                // 主动的 Wwise PostEvent 不经过 Stage；仅取消动画触发的重复台词。
                e.Cancel = true;
                return;
            }
            if (_home != null && _mappedSoundArmed && _mappedNativeSoundIds.Contains(e.EventConfigId)) {
                e.Cancel = true;
                return;
            }
            bool unmatchedAction = Realtime() <= _muteUnmatchedSfxUntil;
            if ((CanPlayIndividualVoice() && !unmatchedAction) || _previewAnimator == null ||
                _home == null || (!unmatchedAction && Realtime() > _muteAnimationSfxUntil)) return;
            if (_ownAnimationSfxIds.Contains(e.EventConfigId)) e.Cancel = true;
        }

        private void ClearAnimationSoundFilter() {
            _ownAnimationSfxIds.Clear();
            _mappedNativeSoundIds.Clear();
            _mappedActionEvent = _mappedActionBank = 0;
            _mappedSoundArmed = false;
            _cheerNativeVoiceIds.Clear();
            _cheerVoiceEvent = 0;
            _muteAnimationSfxUntil = 0f;
            _muteUnmatchedSfxUntil = 0f;
            if (!_soundHooked) return;
            try { AudioEvents.BeforeSoundPlay -= OnBeforeCompanionSound; }
            catch (Exception) { /* SDK 已被游戏卸载。 */ }
            _soundHooked = false;
        }
    }
}
