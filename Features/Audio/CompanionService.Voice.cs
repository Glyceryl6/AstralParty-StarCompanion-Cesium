#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Core;
using CesiumLoader.SDK.Logging;
using Cysharp.Threading.Tasks;
using FairyGUI;
using UnityEngine;
using UI;
using Tools;

namespace StarCompanion.Features {
    /// <summary>
    /// 使用游戏自己的 CharacterVoiceConfigure + Wwise Event，不替换系统语音通道。
    /// 只停止本 Mod 持有的 playing ID；音频 Bank 引用也只释放本 Mod 自己获取的那一份。
    /// </summary>
    internal sealed partial class CompanionService {
        private bool _voiceEnabled = true;  // 总开关
        private bool _individualVoiceEnabled = true;
        private bool CanPlayIndividualVoice() => _voiceEnabled && _individualVoiceEnabled;

        private void SetIndividualVoiceEnabled(bool enabled) {
            if (_individualVoiceEnabled == enabled) return;
            _individualVoiceEnabled = enabled;
            if (!enabled) ResetVoiceForSelection();
            SyncAnimationSoundFilter();
            PersistProfile(profile => profile.VoiceEnabled = enabled);
        }

        private void ApplyIndividualVoiceFromConfig() {
            if (_profile == null) return;
            bool enabled = _profile.VoiceEnabled;
            if (enabled == _individualVoiceEnabled) return;
            _individualVoiceEnabled = enabled;
            if (!enabled) ResetVoiceForSelection();
            SyncAnimationSoundFilter();
        }
        private readonly System.Random _voiceRandom = new System.Random();
        private int _voiceGeneration;
        private int _voiceLoadedBank;
        private int _voiceLoadingBank;
        private bool _nativeVoiceBankAttempted;
        private float _nativeVoiceBankDeadline;
        private int _voicePendingEvent;
        private bool _voicePendingAutomaticEntrance;
        private uint _voicePlayingId;
        // 每次播放独立保存回调数据，停止旧动作后的迟到回调不会影响新动作。
        private sealed class ActionVoicePlayback {
            internal volatile bool Ended;
            internal volatile float EstimatedSeconds;
            internal uint PlayingId;
            internal float PostedAt;
            internal float NextQueryAt;
            internal bool SawPlaying;
            internal int MissingQueries;
            internal bool QueryUnavailable;
            internal bool DurationLogged;
            internal bool Special;
            // 只有裁判诊断需要区分同一 Wwise 事件中的不同音频素材。
            internal bool TraceMedia;
            internal int TraceConfigId;
            internal uint TraceEventId;
            internal string TraceEventName = "";
            internal string TraceClip = "";
            internal readonly object MediaGate = new object();
            internal List<ulong>? MediaPairs;
            internal int MediaLogged;
        }
        private ActionVoicePlayback? _actionVoice;
        private float _voiceBankDeadline;
        private const float VoiceBankTimeout = 20f;
        private const float VoiceCallbackTimeout = 120f;

        private void AwaitActionVoice() {
            _actionVoice = new ActionVoicePlayback();
            _voiceBankDeadline = Realtime() + VoiceBankTimeout;
        }

        private bool IsActionVoicePending(float now) {
            ActionVoicePlayback? voice = _actionVoice;
            if (voice == null) return false;
            if (voice.PlayingId == 0u) {
                if (_voicePendingEvent != 0 && now < _voiceBankDeadline) return true;
                if (_voicePendingEvent != 0) {
                    SdkLog.Warn("StarCompanion", "动作语音资源加载超时，取消本次语音。");
                    _voiceGeneration++;
                    _voiceLoadingBank = 0;
                    _voicePendingEvent = 0;
                    _voicePendingAutomaticEntrance = false;
                }
                _actionVoice = null;
                return false;
            }
            LogVoiceMedia(voice);
            // EndOfEvent 表示整个事件结束；Duration 只是当前声音的估算时长，
            // 随机台词、延迟和多个音源不能仅按它提前结束。
            if (voice.Ended) {
                if (_voicePlayingId == voice.PlayingId) _voicePlayingId = 0u;
                _actionVoice = null;
                return false;
            }
            float duration = voice.EstimatedSeconds;
            if (duration > 0f && !voice.DurationLogged) {
                voice.DurationLogged = true;
                SdkLog.Info("StarCompanion", "动作语音预计时长：" + duration.ToString("0.00") + " 秒");
            }
            if (!voice.QueryUnavailable && now >= voice.NextQueryAt) {
                voice.NextQueryAt = now + .20f;
                try {
                    if (RawPlayingEvent(voice.PlayingId) != 0u) {
                        voice.SawPlaying = true;
                        voice.MissingQueries = 0;
                    } else if (++voice.MissingQueries >= 2 && (voice.SawPlaying ||
                        (duration > 0f && now >= voice.PostedAt + Math.Max(.5f, duration) + .4f))) {
                        if (_voicePlayingId == voice.PlayingId) _voicePlayingId = 0u;
                        _actionVoice = null;
                        return false;
                    }
                } catch (Exception) { voice.QueryUnavailable = true; }
            }
            // 只有结束通知和查询均无法确认时才使用看门狗；不把估算时长当作结束通知。
            // 已确认仍在播放的长语音继续等待，未知事件则在异常超时后停止自己的 ID。
            if (voice.Special && now >= voice.PostedAt + Math.Max(VoiceCallbackTimeout, duration + 10f)) {
                StopOwnVoice();
                return false;
            }
            if ((!voice.SawPlaying || voice.QueryUnavailable) &&
                now >= voice.PostedAt + Math.Max(VoiceCallbackTimeout, duration + 10f)) {
                SdkLog.Warn("StarCompanion", "动作语音未收到结束通知且无法确认播放状态，结束本次等待。");
                StopOwnVoice();
                return false;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static uint RawPlayingEvent(uint playingId) => AkSoundEngine.GetEventIDFromPlayingID(playingId);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float RawEstimatedDuration(AkCallbackInfo info) =>
            info is AkDurationCallbackInfo duration ? duration.fEstimatedDuration / 1000f : 0f;

        private static void OnTimedVoiceCallback(ActionVoicePlayback voice, AkCallbackType type, AkCallbackInfo info) {
            // 回调不调用 UI/Animator，也不保留 Wwise 复用的原生 info 对象。
            if ((uint)type == 1u) voice.Ended = true;
            else if ((uint)type == 8u) {
                try {
                    float seconds = RawEstimatedDuration(info);
                    if (seconds > 0f && !float.IsInfinity(seconds) && !float.IsNaN(seconds))
                        voice.EstimatedSeconds = Math.Max(voice.EstimatedSeconds, seconds);
                } catch (Exception) { /* EndOfEvent 仍然有效。 */ }
                if (voice.TraceMedia) CaptureVoiceMedia(voice, info);
            }
        }

        private static uint ReadDurationId(AkCallbackInfo info, string name) {
            // 只读取公开回调成员；部分游戏的 Wwise C# 包装层没有暴露这两个字段。
            var type = info.GetType();
            object? value = type.GetProperty(name)?.GetValue(info, null) ?? type.GetField(name)?.GetValue(info);
            return value is uint id ? id : 0u;
        }

        private static void CaptureVoiceMedia(ActionVoicePlayback voice, AkCallbackInfo info) {
            try {
                uint node = ReadDurationId(info, "audioNodeID");
                uint media = ReadDurationId(info, "mediaID");
                if (node == 0u && media == 0u) return;
                ulong pair = ((ulong)node << 32) | media;
                // 回调只复制数值，不保存 Wwise 原生对象，也不调用游戏 UI 或日志接口。
                lock (voice.MediaGate) {
                    if (voice.MediaPairs == null) voice.MediaPairs = new List<ulong>();
                    if (voice.MediaPairs.Count < 64 && !voice.MediaPairs.Contains(pair)) voice.MediaPairs.Add(pair);
                }
            } catch {}
        }

        private void SyncRefereeMediaCollection() {
            CompanionService root = _rootCompanion ?? this;
            bool enabled = root._config?.GetBool("companion.collectRefereeVoiceMedia", false) ?? false;
            RefereeMediaCatalog.ConfigureCollection(root._rosterStore?.FilePath, enabled);
        }

        private void LogVoiceMedia(ActionVoicePlayback voice) {
            if (!voice.TraceMedia || voice.PlayingId == 0u) return;
            List<ulong>? pending = null;
            lock (voice.MediaGate) {
                if (voice.MediaPairs != null && voice.MediaLogged < voice.MediaPairs.Count) {
                    pending = voice.MediaPairs.GetRange(voice.MediaLogged, voice.MediaPairs.Count - voice.MediaLogged);
                    voice.MediaLogged = voice.MediaPairs.Count;
                }
            }
            if (pending == null) return;
            SyncRefereeMediaCollection();
            foreach (ulong pair in pending) {
                uint node = (uint)(pair >> 32);
                uint media = (uint)(pair & uint.MaxValue);
                RefereeMediaCatalog.Observe(new RefereeMediaCatalog.Line(voice.TraceConfigId,
                    voice.TraceEventId, node, media), voice.TraceEventName, LogActionVoiceIds);
                if (LogActionVoiceIds) {
                    SdkLog.Info("StarCompanion", "裁判实际音频素材：动作=" + voice.TraceClip + "，" +
                        DescribeAudioEvent(voice.TraceConfigId) + "，PlayingID=" + voice.PlayingId +
                        "，AudioNodeID=" + node + "，MediaID=" + media);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static uint RawPostTimedVoice(uint eventId, GameObject target, ActionVoicePlayback voice) =>
            AkSoundEngine.PostEvent(eventId, target, 1u | 8u,
                (_, type, info) => OnTimedVoiceCallback(voice, type, info), null);

        private static uint PostActionVoice(int configId, GameObject target, ActionVoicePlayback voice) {
            // 保留原版 AudioManager 的配表及天使模式过滤。其回调重载会丢失回调类型和时长，
            // 所以只有这里需要直接使用相同的 Wwise PostEvent 重载。
            if (!StaticConfigure.Audio.EventDict.TryGetValue(configId, out var config) ||
                (GameSettings.angelMode && config.IsBlock)) return 0u;
            if (voice.TraceMedia) {
                voice.TraceEventId = config.EventID;
                voice.TraceEventName = config.EventName;
            }
            try { return RawPostTimedVoice(config.EventID, target, voice); }
            catch (Exception) {
                // 部分 HybridCLR 版本可能不支持时长回调，优先保留原版结束回调。
                try {
                    return SimpleSingletonProvider<Core.AudioManager>.inst.SendEvent(configId, target, 1u,
                        (_, __) => voice.Ended = true);
                } catch (Exception) {
                    return SimpleSingletonProvider<Core.AudioManager>.inst.SendEvent(configId, target);
                }
            }
        }
        private bool _voiceWarned;

        private bool LogActionVoiceIds => _config?.GetBool("companion.logActionVoiceIds", true) ?? true;

        private static string DescribeAudioEvent(int configId) {
            try {
                if (StaticConfigure.Audio.EventDict.TryGetValue(configId, out var audio) && audio != null) {
                    return "配置ID=" + configId + "，Wwise EventID=" + audio.EventID + "，EventName=" + audio.EventName;
                }
            } catch {}
            return "配置ID=" + configId + "（未找到音频配置）";
        }

        private void SetVoiceEnabled(bool enabled) {
            if (_voiceEnabled == enabled) return;
            ApplyVoiceToAllCompanions(enabled);
            try {
                if (_config != null) {
                    _config.Set("companion.voiceEnabled", enabled);
                    _config.SaveIfDirty();
                }
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "保存语音设置失败：" + ex.Message);
            }
        }

        // 角色、皮肤切换 / 退出首页时取消过时的异步请求并立即中止之前的台词。
        private void ResetVoiceForSelection() {
            _voiceGeneration++;
            StopOwnVoice();
            ClearRefereeActionAudio();
            ReleaseRefereeBanks();
            ClearBattleEffectAudio();
            ReleaseBattleEffectBanks();
            _voicePendingEvent = 0;
            _voicePendingAutomaticEntrance = false;
            _voiceLoadingBank = 0;
            int bank = _voiceLoadedBank;
            _voiceLoadedBank = 0;
            if (bank != 0) {
                try { SimpleSingletonProvider<Core.AudioManager>.inst.UnloadBank(bank); }
                catch (Exception ex) { WarnVoiceOnce("释放角色语音资源失败：" + ex.Message); }
            }
        }

        private void StopOwnVoice() {
            StopRefereeAudition();
            // 停止旧声后其迟到的结束回调不得完成新动作的等待。
            if (_actionVoice != null) LogVoiceMedia(_actionVoice);
            _actionVoice = null;
            _voiceBankDeadline = 0f;
            _nativeVoiceBankAttempted = false;
            _nativeVoiceBankDeadline = 0f;
            _voiceGeneration++;
            _voiceLoadingBank = 0;
            _voicePendingEvent = 0;
            _voicePendingAutomaticEntrance = false;
            uint id = _voicePlayingId;
            _voicePlayingId = 0;
            if (id == 0u) return;
            try {
                // AudioManager.StopPlayingBGM 实际封装 AkSoundEngine.StopPlayingID，
                // 对单个声音实例生效，不会停止背景音乐或其他事件。
                SimpleSingletonProvider<Core.AudioManager>.inst.StopPlayingBGM(id);
            } catch (Exception ex) { WarnVoiceOnce("停止角色语音失败：" + ex.Message); }
        }

        // 受伤、死亡等声音由 CharacterAnimationAudio.OnStateEnter 直接播放，
        // 不一定经过 RequestActionVoice。必须在进入状态前准备当前角色的语音 Bank。
        private bool EnsureNativeCharacterVoiceBank(float now) {
            if (_hero == null || _skin == null || !CanPlayIndividualVoice() || _home == null) return true;
            try {
                CharacterVoiceConfigure? config = _skin.Voice.GetVoiceConfigure();
                int bank = config?.SoundBank ?? 0;
                if (bank <= 0 || _voiceLoadedBank == bank) return true;
                if (_nativeVoiceBankAttempted) {
                    if (_voiceLoadingBank != bank) return true;
                    if (now < _nativeVoiceBankDeadline) return false;
                    // 超时后让动作继续；迟到的旧加载任务自行释放其引用。
                    _voiceGeneration++;
                    _voiceLoadingBank = 0;
                    WarnVoiceOnce("预加载角色语音资源超时，保留原版动作。");
                    return true;
                }
                _nativeVoiceBankAttempted = true;
                _nativeVoiceBankDeadline = now + VoiceBankTimeout;
                _voiceLoadingBank = bank;
                LoadVoiceBankAsync(_voiceGeneration, bank, preloadOnly: true).Forget();
                return _voiceLoadedBank == bank || _voiceLoadingBank != bank;
            } catch (Exception ex) {
                WarnVoiceOnce("预加载角色语音资源失败：" + ex.Message);
                return true;
            }
        }

        private void RequestActionVoice(string clip) {
            // 自动入场在多桌宠模式下绝不播放普通语音，也不打断已排好的联动台词。
            if (clip == "Show" && _automaticEntranceAction && IsMultipleCompanionsVisible()) return;
            StopOwnVoice();
            _voicePendingEvent = 0;
            _voicePendingAutomaticEntrance = false;
            // 怪物也可能在其 StandingPainting.Voice 中配置 Wwise 台词。
            // 有明确事件时按与角色相同的规则加载，没有事件则保持安静。
            if (!CanPlayIndividualVoice() || _skin == null || clip == "Idle") return;
            try {
                int voiceId = _skin.Voice;
                CharacterVoiceConfigure? config = voiceId.GetVoiceConfigure();
                if (config == null) return;
                int eventId = ResolveVoiceEvent(config, clip, out int bank);
                if (eventId <= 0) return;
                _voicePendingEvent = eventId;
                _voicePendingAutomaticEntrance = clip == "Show" && _automaticEntranceAction;
                AwaitActionVoice();
                if (IsReferee) {
                    _actionVoice!.TraceMedia = true;
                    _actionVoice.TraceConfigId = eventId;
                    _actionVoice.TraceClip = clip;
                }
                if (bank == 0 || bank == _voiceLoadedBank) {
                    PlayPendingVoice();
                } else if (_voiceLoadingBank != bank) {
                    _voiceLoadingBank = bank;
                    LoadVoiceBankAsync(_voiceGeneration, bank).Forget();
                }
            } catch (Exception ex) {
                _voicePendingEvent = 0;
                _actionVoice = null;
                WarnVoiceOnce("读取角色语音失败：" + ex.Message);
            }
        }

        // 由首页联动协调器选择专用事件；不再让每个角色自行随机挑一条普通入场语音。
        private void RequestLinkageVoice(int eventId, int bankId) {
            if (!CanPlayIndividualVoice() || !IsMultipleCompanionsVisible() || _home == null || eventId <= 0)
                return;
            ResetVoiceForSelection();
            _voicePendingEvent = eventId;
            _voicePendingAutomaticEntrance = false;
            if (bankId == 0 || bankId == _voiceLoadedBank) {
                PlayPendingVoice();
            } else {
                _voiceLoadingBank = bankId;
                LoadVoiceBankAsync(_voiceGeneration, bankId).Forget();
            }
        }

        private int ResolveVoiceEvent(CharacterVoiceConfigure config, string clip) =>
            ResolveVoiceEvent(config, clip, out _);

        private int ResolveVoiceEvent(CharacterVoiceConfigure config, string clip, out int bank) {
            bank = config.SoundBank;
            // 仅使用动作本身有明确游戏语音含义的字段，不再将通用事件音效
            // EventVoice、商店问候 ShopVoice 或防御语音 DefVoice 误当作受伤、
            // 吃礼物、闪避、死亡等动作的语音。没有专用语音的动作保持安静。
            switch (clip) {
                case "Show": return PickRandomShowVoice(config, out bank);
                case "Walk":
                case "Walk-Back": return config.MoveVoice;
                case "Attack": return config.AtkVoice;
                case "Talent": return config.SkillVoice;
                case "Cheer": return _cheerVoiceEvent > 0 ? _cheerVoiceEvent : config.WinVoice;
                // 原版 HeroVoiceType 没有死亡/闪避专用 Voice 项；
                // 不能以 KillVoice、DefVoice 或通用 EventVoice 冒充。
                case "Die": case "Dead": case "Dodge": return 0;
                default: return ResolveBattleVoiceEvent(config, clip);
            }
        }

        private int PickRandomShowVoice(CharacterVoiceConfigure config, out int bank) {
            // 先按在场对象选择联动语音；无匹配或禁用联动时回退普通入场。
            bank = config.SoundBank;
            if (TryPickPartnerShowVoice(config, out var chosen)) {
                bank = chosen.BankId;
                return chosen.EventId;
            }
            return config.ShowVoice != null && config.ShowVoice.TryGetValue(0, out int eventId)
                ? eventId : 0;
        }

        private async UniTaskVoid LoadVoiceBankAsync(int generation, int bankId, bool preloadOnly = false) {
            bool acquired = false;
            try {
                await SimpleSingletonProvider<Core.AudioManager>.inst.LoadBank(bankId);
                acquired = true;
                // 加载可能跨越换角色、关闭菜单、离开首页；旧 Bank 不得用于新角色。
                if (generation != _voiceGeneration || !CanPlayIndividualVoice() || _home == null ||
                    _voiceLoadingBank != bankId) return;
                _voiceLoadingBank = 0;
                int previousBank = _voiceLoadedBank;
                _voiceLoadedBank = bankId;
                if (previousBank != 0 && previousBank != bankId) {
                    try { SimpleSingletonProvider<Core.AudioManager>.inst.UnloadBank(previousBank); }
                    catch (Exception) { }
                }
                acquired = false; // 转交给服务持有，Detach/换角时再释放。
                if (!preloadOnly) {
                    PlayPendingVoice();
                } else if (LogActionVoiceIds) {
                    SdkLog.Info("StarCompanion", "角色语音资源预加载请求已完成：Bank=" + bankId);
                }
            } catch (Exception ex) {
                if (generation == _voiceGeneration && _voiceLoadingBank == bankId) {
                    _voiceLoadingBank = 0;
                    _voicePendingEvent = 0;
                    _actionVoice = null;
                    _voicePendingAutomaticEntrance = false;
                    WarnVoiceOnce("加载角色语音失败：" + ex.Message);
                }
            } finally {
                if (acquired) {
                    try { SimpleSingletonProvider<Core.AudioManager>.inst.UnloadBank(bankId); }
                    catch (Exception) { /* 异步返回后 UI 已关闭。 */ }
                }
            }
        }

        private void PlayPendingVoice() {
            int eventId = _voicePendingEvent;
            bool autoEntrance = _voicePendingAutomaticEntrance;
            _voicePendingEvent = 0;
            _voicePendingAutomaticEntrance = false;
            if (eventId == 0 || !CanPlayIndividualVoice() || _home == null ||
                (autoEntrance && IsMultipleCompanionsVisible())) {
                _actionVoice = null;
                return;
            }
            try {
                // 多桌宠不能共用 Stage 的同一个 Wwise GameObject：按角色实例播放，
                // 避免同一对象的声音实例限制使后进入首页的角色没有台词。
                GameObject target = _walkPreviewObject != null && _walkActive ? _walkPreviewObject :
                    _previewObject ?? Stage.inst.gameObject;
                ActionVoicePlayback? voice = _actionVoice;
                uint id;
                if (voice == null) {
                    // 首页联动台词不绑定到某一个动作。
                    id = SimpleSingletonProvider<Core.AudioManager>.inst.SendEvent(eventId, target);
                    if (id == 0u && target != Stage.inst.gameObject)
                        id = SimpleSingletonProvider<Core.AudioManager>.inst.SendEvent(eventId, Stage.inst.gameObject);
                } else {
                    voice.PostedAt = Realtime();
                    voice.NextQueryAt = voice.PostedAt + .5f;
                    id = PostActionVoice(eventId, target, voice);
                    if (id == 0u && target != Stage.inst.gameObject) {
                        // 上次失败的回调对象不能被复用。
                        voice = new ActionVoicePlayback {
                            PostedAt = Realtime(), NextQueryAt = Realtime() + .5f, Special = voice.Special,
                            TraceMedia = voice.TraceMedia, TraceConfigId = voice.TraceConfigId, TraceClip = voice.TraceClip
                        };
                        _actionVoice = voice;
                        id = PostActionVoice(eventId, Stage.inst.gameObject, voice);
                    }
                    voice.PlayingId = id;
                    if (id == 0u) _actionVoice = null;
                }
                _voicePlayingId = id;
                if (id != 0u && voice != null && !voice.Special && _hero != null && LogActionVoiceIds) {
                    SdkLog.Info("StarCompanion", "角色动作语音已提交：动作=" + _runningClip + "，" +
                        DescribeAudioEvent(eventId) + "，PlayingID=" + id);
                }
            } catch (Exception ex) {
                _actionVoice = null;
                WarnVoiceOnce("播放角色语音失败：" + ex.Message);
            }
        }

        private void WarnVoiceOnce(string reason) {
            if (_voiceWarned) return;
            _voiceWarned = true;
            SdkLog.Warn("StarCompanion", reason);
        }
    }
}
