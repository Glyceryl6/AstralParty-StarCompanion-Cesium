#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Logging;
using Core;
using FairyGUI;
using Tools;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private RefereeMediaCatalog.Line? _pendingRefereeAudition;
        private RefereeMediaCatalog.Line? _currentRefereeAudition;
        private ActionVoicePlayback? _refereeAuditionPlayback;
        private RefereeNodePlayback? _refereeAuditionSequence;
        private int _refereeAuditionChecked;
        private bool _refereeAuditionVerified;
        private const float RefereeAuditionVerificationTimeout = 8f;
        private const float RefereeAuditionTimeout = 120f;

        private bool CanAuditionReferee() => IsReferee && CanPlayIndividualVoice() &&
            _home != null && UIManager.hasInstance && ReferenceEquals(UIManager.inst.currentPanel, _home) &&
            RefereeVoiceMenuAlive() && !_gifExporting && !_gifCaptureInProgress;

        private void RequestRefereeAudition(RefereeMediaCatalog.Line line) {
            StopRefereeAudition();
            if (!CanAuditionReferee()) {
                SetRefereeVoiceStatus("请先启用裁判桌宠的语音。", true);
                return;
            }
            if (!TryRefereeEvent(line.ConfigId, out var audio) || audio.EventID != line.EventId ||
                (!string.IsNullOrWhiteSpace(line.EventName) && !string.Equals(audio.EventName, line.EventName, StringComparison.Ordinal)) ||
                RefereeEffectName(audio.EventName)) {
                SetRefereeVoiceStatus("语音配置不可用或已被游戏设置过滤。", true);
                return;
            }
            if (line.MediaId != 0u) {
                if (!RefereeMediaCatalog.CanSelect(line)) {
                    SetRefereeVoiceStatus("该素材缺少唯一的音频节点，不能精确试听。", true);
                    return;
                }
                if (RefereeNodePlayback.Get(out string reason) == null) {
                    SetRefereeVoiceStatus("当前 Wwise 不支持单条试听：" + reason, true);
                    return;
                }
            }
            // 结束正在预览的动作及本桌宠的旧声音；不影响其他桌宠或游戏音乐。
            RequestAnimation("Idle", 0f);
            StopOwnVoice();
            ClearRefereeActionAudio();
            _pendingRefereeAudition = line;
            SetRefereeVoiceStatus("正在准备语音资源…");
        }

        private void TickRefereeAudition(float now) {
            if (!_pendingRefereeAudition.HasValue && _refereeAuditionPlayback == null) return;
            if (!CanAuditionReferee()) {
                StopRefereeAudition();
                return;
            }
            try {
                if (_pendingRefereeAudition.HasValue) {
                    if (!EnsureRefereeBanks()) return;
                    var line = _pendingRefereeAudition.Value;
                    _pendingRefereeAudition = null;
                    StartRefereeAudition(line, now);
                }
                ActionVoicePlayback? voice = _refereeAuditionPlayback;
                if (voice == null || !_currentRefereeAudition.HasValue) return;
                var current = _currentRefereeAudition.Value;
                if (_refereeAuditionSequence != null) {
                    // 序列的 Duration 回调报告实际素材。即使节点播放成功，也不能假定媒体相同。
                    List<ulong>? pairs = null;
                    lock (voice.MediaGate) {
                        if (voice.MediaPairs != null && _refereeAuditionChecked < voice.MediaPairs.Count) {
                            pairs = voice.MediaPairs.GetRange(_refereeAuditionChecked,
                                voice.MediaPairs.Count - _refereeAuditionChecked);
                            _refereeAuditionChecked = voice.MediaPairs.Count;
                        }
                    }
                    if (pairs != null) {
                        foreach (ulong pair in pairs) {
                            uint node = (uint)(pair >> 32);
                            uint media = (uint)(pair & uint.MaxValue);
                            if (media == 0u) continue;
                            if (media != current.MediaId) {
                                StopRefereeAudition();
                                SetRefereeVoiceStatus("素材校验不一致，已停止；实际 MediaID=" + media, true);
                                return;
                            }
                            if (!_refereeAuditionVerified) {
                                _refereeAuditionVerified = true;
                                SetRefereeVoiceStatus("正在播放 " + media + "（已核对素材）");
                                if (LogActionVoiceIds) SdkLog.Info("StarCompanion", "裁判单条语音已确认：" +
                                    DescribeAudioEvent(current.ConfigId) + "，AudioNodeID=" + node + "，MediaID=" + media);
                            }
                        }
                    }
                    if (!_refereeAuditionVerified && (voice.Ended || now >= voice.PostedAt + RefereeAuditionVerificationTimeout)) {
                        StopRefereeAudition();
                        SetRefereeVoiceStatus("未收到对应素材的确认，无法验证单条试听。", true);
                        return;
                    }
                } else {
                    LogVoiceMedia(voice);
                    if (!voice.Ended && !voice.QueryUnavailable && now >= voice.NextQueryAt) {
                        voice.NextQueryAt = now + .2f;
                        try {
                            if (RawPlayingEvent(voice.PlayingId) != 0u) {
                                voice.SawPlaying = true;
                                voice.MissingQueries = 0;
                            } else if (++voice.MissingQueries >= 2 && (voice.SawPlaying ||
                                (voice.EstimatedSeconds > 0f && now >= voice.PostedAt + voice.EstimatedSeconds + .5f))) {
                                voice.Ended = true;
                            }
                        } catch (Exception) { voice.QueryUnavailable = true; }
                    }
                }
                if (voice.Ended) {
                    bool exact = _refereeAuditionSequence != null;
                    bool observed;
                    lock (voice.MediaGate) {
                        observed = voice.MediaPairs?.Exists(pair => (uint)(pair & uint.MaxValue) != 0u) == true;
                    }
                    StopRefereeAudition(false);
                    SetRefereeVoiceStatus(exact ? "单条语音播放结束。" : observed
                        ? "随机试听结束，素材已记录。" : "随机试听结束，未返回素材编号。");
                    return;
                }
                if (now >= voice.PostedAt + RefereeAuditionTimeout) {
                    StopRefereeAudition();
                    SetRefereeVoiceStatus("试听超时，已停止。", true);
                }
            } catch (Exception ex) {
                StopRefereeAudition();
                SetRefereeVoiceStatus("裁判语音试听失败：" + ex.GetBaseException().Message, true);
            }
        }

        private void StartRefereeAudition(RefereeMediaCatalog.Line line, float now) {
            if (!TryRefereeEvent(line.ConfigId, out var audio) || audio.EventID != line.EventId ||
                (!string.IsNullOrWhiteSpace(line.EventName) && !string.Equals(audio.EventName, line.EventName, StringComparison.Ordinal)) ||
                RefereeEffectName(audio.EventName)) {
                SetRefereeVoiceStatus("音频配置已变化，未播放。", true);
                return;
            }
            var voice = new ActionVoicePlayback {
                PostedAt = now, NextQueryAt = now + .5f, TraceMedia = true, TraceConfigId = line.ConfigId,
                TraceEventId = line.EventId, TraceEventName = audio.EventName, TraceClip = "voice_menu"
            };
            GameObject target = _previewObject ?? Stage.inst.gameObject;
            if (line.MediaId == 0u) {
                // 随机试听显式独立于 MediaID 按钮，仅用于收集素材。
                voice.PlayingId = PostActionVoice(line.ConfigId, target, voice);
                if (voice.PlayingId == 0u && target != Stage.inst.gameObject) {
                    voice = new ActionVoicePlayback {
                        PostedAt = now, NextQueryAt = now + .5f, TraceMedia = true,
                        TraceConfigId = line.ConfigId, TraceEventId = line.EventId, TraceEventName = audio.EventName, TraceClip = "voice_menu"
                    };
                    voice.PlayingId = PostActionVoice(line.ConfigId, Stage.inst.gameObject, voice);
                }
                if (voice.PlayingId == 0u) {
                    SetRefereeVoiceStatus("事件未能播放，请检查音频资源。", true);
                    return;
                }
                SetRefereeVoiceStatus("正在随机试听 " + audio.EventName);
            } else {
                if (!RefereeMediaCatalog.CanSelect(line)) {
                    SetRefereeVoiceStatus("该音频节点不能唯一定位素材。", true);
                    return;
                }
                RefereeNodePlayback? sequence = RefereeNodePlayback.Get(out string error);
                if (sequence == null || !sequence.TryStart(target, line.AudioNodeId, (type, info) => {
                    OnTimedVoiceCallback(voice, type, info);
                    if ((uint)type == 2u) voice.Ended = true;
                }, out voice.PlayingId, out error)) {
                    SetRefereeVoiceStatus("单条试听不可用：" + error, true);
                    return;
                }
                _refereeAuditionSequence = sequence;
                SetRefereeVoiceStatus("正在校验 MediaID " + line.MediaId + "…");
            }
            _currentRefereeAudition = line;
            _refereeAuditionPlayback = voice;
            _refereeAuditionChecked = 0;
            _refereeAuditionVerified = false;
        }

        private void StopRefereeAudition(bool stop = true) {
            _pendingRefereeAudition = null;
            var voice = _refereeAuditionPlayback;
            var sequence = _refereeAuditionSequence;
            _refereeAuditionPlayback = null;
            _refereeAuditionSequence = null;
            _currentRefereeAudition = null;
            _refereeAuditionChecked = 0;
            _refereeAuditionVerified = false;
            if (voice == null || voice.PlayingId == 0u) return;
            if (sequence != null) {
                sequence.Close(voice.PlayingId, stop);
            } else {
                // 先停止本次事件，再收集已经到达的回调，迟到的回调不会污染下一次试听。
                try {
                    if (stop) SimpleSingletonProvider<Core.AudioManager>.inst.StopPlayingBGM(voice.PlayingId);
                } catch (Exception ex) {
                    WarnRefereeAudio("停止裁判试听失败：" + ex.Message);
                }
                try { LogVoiceMedia(voice); } catch (Exception) { /* 不影响资源释放。 */ }
            }
        }
    }
}
