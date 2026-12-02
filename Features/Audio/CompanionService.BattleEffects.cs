#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
using Tools;
using UI;
using UnityEngine;
using UnityEngine.Timeline;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 只读当前皮肤的攻击 Timeline；不实例化特效，不运行战斗导播或其他轨道。
        private sealed class BattleEffectCue {
            internal int ConfigId;
            internal uint EventId;
            internal float Delay;
            internal float StopAt = -1f;
            internal string Source = "";
        }

        private sealed class BattleEffectPlayback {
            internal ActionVoicePlayback Sound = new ActionVoicePlayback();
            internal float StopAt = -1f;
        }

        private readonly List<BattleEffectCue> _battleEffectCues = new List<BattleEffectCue>();
        private readonly List<BattleEffectPlayback> _battleEffectPlaying = new List<BattleEffectPlayback>();
        private readonly HashSet<string> _battleEffectBanks = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _battleEffectWarnings = new HashSet<string>(StringComparer.Ordinal);
        private string _battleEffectPreparedAction = "";
        private string _battleEffectTimelineName = "";
        private int _battleEffectBankGeneration;
        private bool _battleEffectBanksReady;
        private bool _battleEffectBanksLoading;
        private float _battleEffectBankDeadline;
        private bool _battleEffectActive;
        private float _battleEffectStart;
        private int _battleEffectNext;
        private const float BattleEffectBankTimeout = 20f;
        private const float BattleEffectPlaybackTimeout = 15f;
        private const double BattleEffectLead = .25;
        private const double BattleEffectTail = .35;

        // 请求动作期间先准备音效与资源；等待 Bank 不会重复解析整个 Timeline。
        private bool PrepareBattleEffectAudio(string action) {
            if (_hero == null || _skin == null || !CanPlayIndividualVoice() || _home == null || action == "Idle") return true;
            if (_battleEffectPreparedAction != action) {
                ClearBattleEffectAudio();
                _battleEffectPreparedAction = action;
                try {
                    if (TryFindBattleEffectSource(action, out var timeline, out var actorPart) &&
                        timeline != null && actorPart != null) {
                        _battleEffectTimelineName = timeline.name;
                        CollectBattleEffectCues(timeline, actorPart);
                    }
                } catch (Exception ex) {
                    _battleEffectCues.Clear();
                    WarnBattleEffect("读取角色攻击音效失败：" + ex.Message);
                }
                if (LogActionVoiceIds && ContainsAny(action, "attack")) {
                    SdkLog.Info("StarCompanion", "角色攻击音效计划：角色=" + (_hero?.HeroId ?? 0) +
                        "，皮肤=" + (_skin?.ItemID ?? 0) + "，动作=" + action +
                        "，Timeline=" + (_battleEffectTimelineName.Length == 0 ? "未唯一匹配" : _battleEffectTimelineName) +
                        "，音效数量=" + _battleEffectCues.Count);
                }
            }
            if (_battleEffectCues.Count == 0) return true;
            return EnsureBattleEffectBanks();
        }

        private bool TryFindBattleEffectSource(string action, out TimelineAsset? timeline,
            out TimelineClip? actorPart) {
            timeline = null;
            actorPart = null;
            if (_skin == null || _activeRoleAsset?.timelineAssets == null) return false;
            if (action == "Attack") {
                // 与 TryPlayBattleTail 使用同一资源选择和片段提取方式，而非猜测第一个音效轨道。
                FindBattleAnimation(action, out timeline, out actorPart);
                return timeline != null && actorPart != null;
            }
            string key = ActionLocalization.Normalize(action);
            if (ContainsAny(key, "idle", "stand", "move", "defense", "defence", "dodge", "hurt", "die", "dead") ||
                key == "hit" || key.StartsWith("hit_", StringComparison.Ordinal) ||
                key.StartsWith("fight_hit", StringComparison.Ordinal)) return false;
            BattleResourceInfoConfigure? battle = _skin.CharacterBattlleRes.GetTimelineAssetName();
            if (battle == null) return false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in battle.Attack) {
                if (!string.IsNullOrEmpty(pair.Value)) names.Add(pair.Value);
            }
            var overrides = BattleTimelineHandle.GetOverRideConfigure(battle);
            if (overrides != null) {
                foreach (var item in overrides.BattleResourceOverRideConfigureItems) {
                    if (item != null && !string.IsNullOrEmpty(item.Attack)) names.Add(item.Attack);
                }
            }
            // 独立攻击片段（包括攻击特效片段）必须与某条当前皮肤的攻击 Timeline 精确匹配。
            // 多条攻击资源共用片段时没有真实骰点/Buff 条件，不能合并这些资源的声音。
            foreach (TimelineAsset candidate in _activeRoleAsset.timelineAssets) {
                if (candidate == null || !names.Contains(candidate.name)) continue;
                foreach (TrackAsset track in candidate.GetOutputTracks()) {
                    if (!(track is AnimationTrack) || track.muted || ContainsAny(track.name ?? "", "Camera", "Background", "CutIn")) continue;
                    foreach (TimelineClip part in track.GetClips()) {
                        if (!(part.asset is AnimationPlayableAsset playable) || playable.clip == null ||
                            !string.Equals(CompanionUnityCalls.Name(playable.clip), action, StringComparison.OrdinalIgnoreCase)) continue;
                        if (timeline != null && (timeline != candidate || actorPart != part)) {
                            if (LogActionVoiceIds) WarnBattleEffect("攻击片段关联多个演出，保留原生声音：" + action);
                            timeline = null;
                            actorPart = null;
                            return false;
                        }
                        timeline = candidate;
                        actorPart = part;
                    }
                }
            }
            return timeline != null && actorPart != null;
        }

        private HashSet<uint> CurrentSkinVoiceEvents() {
            var events = new HashSet<uint>();
            CharacterVoiceConfigure? voice = _skin == null ? null : _skin.Voice.GetVoiceConfigure();
            if (voice == null) return events;
            void Add(int id) {
                if (StaticConfigure.Audio.EventDict.TryGetValue(id, out var audio) && audio != null) events.Add(audio.EventID);
            }
            foreach (int id in new[] { voice.AchieveVoice, voice.AtkVoice, voice.CardVoice, voice.DefVoice,
                voice.EventVoice, voice.KillVoice, voice.LvUpVoice, voice.MoveVoice, voice.SelectVoice,
                voice.ShopVoice, voice.SkillVoice, voice.WinVoice, voice.AwakeVoice, voice.FanfareVoice }) {
                Add(id);
            }
            if (voice.ShowVoice != null) {
                foreach (var pair in voice.ShowVoice) Add(pair.Value);
            }
            return events;
        }

        private void CollectBattleEffectCues(TimelineAsset timeline, TimelineClip actorPart) {
            var voiceEvents = CurrentSkinVoiceEvents();
            // 原桌宠独立播放完整 AnimationClip，换算 Timeline 时刻到原始动画片段时刻。
            double scale = actorPart.timeScale;
            if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0) return;
            double LocalTime(double t) => (t - actorPart.start) * scale + actorPart.clipIn;
            if (!(actorPart.asset is AnimationPlayableAsset actor) || actor.clip == null) return;
            float clipLength = CompanionUnityCalls.ClipLength(actor.clip);
            if (float.IsNaN(clipLength) || float.IsInfinity(clipLength) || clipLength <= 0f) return;
            foreach (TrackAsset track in timeline.GetOutputTracks()) {
                if (track == null || track.muted) continue;
                foreach (TimelineClip part in track.GetClips()) {
                    try {
                        if (part.asset is WwiseAudioClip audio && audio.template != null) {
                            AddCue(audio.template.playId, part.start,
                                audio.template.stopId > 0 ? part.end : -1, "WwiseAudioTrack");
                        } else if (part.asset is EffectObjClip effect && effect.template != null) {
                            // GameEffect.PlayEffectSound 使用 audioDelayTime 和 audioEventID；不生成 GameEffect 实例。
                            GameEffect? prefab = ReadBattleEffectPrefab(effect.template);
                            if (prefab != null) {
                                AddCue(prefab.audioEventID, part.start + Math.Max(0f, prefab.audioDelayTime), -1,
                                    "EffectObjTrack/GameEffect");
                            }
                        }
                    } catch (Exception ex) {
                        WarnBattleEffect("读取攻击音效片段失败：" + ex.Message);
                    }
                }
            }
            _battleEffectCues.Sort((a, b) => a.Delay.CompareTo(b.Delay));

            void AddCue(int id, double time, double stopTime, string source) {
                if (!TryRefereeEvent(id, out var audio) || RefereeVoiceName(audio.EventName) || voiceEvents.Contains(audio.EventID)) return;
                // 排除未播放的前置/后续过场声音；保留攻击附近的短前导和尾音。
                if (double.IsNaN(time) || double.IsInfinity(time) || time < actorPart.start - BattleEffectLead ||
                    time > actorPart.end + BattleEffectTail) return;
                double delay = Math.Max(0, LocalTime(time));
                if (double.IsNaN(delay) || double.IsInfinity(delay) || delay > clipLength + BattleEffectTail) return;
                double stop = stopTime < 0 ? -1 : LocalTime(stopTime);
                if (stopTime >= 0 && (double.IsNaN(stop) || double.IsInfinity(stop) || stop <= delay)) return;
                // 同一个事件在近似相同时刻来自两种轨道时只播一次；连击不按 ID 全局去重。
                foreach (var existing in _battleEffectCues) {
                    if (existing.EventId != audio.EventID || Math.Abs(existing.Delay - delay) > .03) continue;
                    // 显式停止时机优先，避免重复轨道的长音效留在首页。
                    if (stop >= 0 && (existing.StopAt < 0 || stop < existing.StopAt)) existing.StopAt = (float)stop;
                    return;
                }
                _battleEffectCues.Add(new BattleEffectCue {
                    ConfigId = id, EventId = audio.EventID, Delay = (float)delay,
                    StopAt = (float)stop, Source = source
                });
            }
        }

        private GameEffect? ReadBattleEffectPrefab(EffectObjBehaviour behaviour) {
            try {
                var field = typeof(EffectObjBehaviour).GetField("_effectObj", BindingFlags.Instance | BindingFlags.NonPublic);
                if (field != null) return field.GetValue(behaviour) as GameEffect;
                WarnBattleEffect("未找到攻击特效引用字段，仅使用可读取的声音轨道。");
            } catch (Exception ex) {
                WarnBattleEffect("攻击特效资源读取不兼容，仅使用可读取的声音轨道：" + ex.Message);
            }
            return null;
        }

        private bool EnsureBattleEffectBanks() {
            if (_battleEffectBanksReady) return true;
            if (_battleEffectBanksLoading) {
                if (Realtime() < _battleEffectBankDeadline) return false;
                ReleaseBattleEffectBanks();
                _battleEffectBanksReady = true;
                WarnBattleEffect("攻击音效资源加载超时，继续预览动作。");
                return true;
            }
            try {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                AddRefereeBankKey(keys, StaticGlobalData.AUDIO_BANK_BGM_ROLE_COMMON);
                if (_skin != null) {
                    foreach (int id in _skin.Soundbankid) {
                        if (id != StaticGlobalData.AUDIO_BGM_FIGHT) AddRefereeBankKey(keys, id);
                    }
                    CharacterVoiceConfigure? voice = _skin.Voice.GetVoiceConfigure();
                    if (voice != null) AddRefereeBankKey(keys, voice.SoundBank);
                }
                _battleEffectBanksLoading = true;
                _battleEffectBankDeadline = Realtime() + BattleEffectBankTimeout;
                LoadBattleEffectBanksAsync(++_battleEffectBankGeneration, keys).Forget();
                return _battleEffectBanksReady;
            } catch (Exception ex) {
                _battleEffectBanksLoading = false;
                _battleEffectBanksReady = true;
                WarnBattleEffect("读取攻击音效 Bank 失败：" + ex.Message);
                return true;
            }
        }

        private async UniTaskVoid LoadBattleEffectBanksAsync(int generation, HashSet<string> keys) {
            try {
                foreach (string key in keys) {
                    if (generation != _battleEffectBankGeneration || _hero == null || _home == null || !CanPlayIndividualVoice()) return;
                    bool acquired = false;
                    try {
                        await SimpleSingletonProvider<Core.AudioManager>.inst.LoadBank(key);
                        acquired = true;
                        if (generation != _battleEffectBankGeneration || _hero == null || _home == null || !CanPlayIndividualVoice()) return;
                        _battleEffectBanks.Add(key);
                        acquired = false;
                    } catch (Exception ex) {
                        WarnBattleEffect("攻击音效 Bank 加载失败：" + key + "，" + ex.Message);
                    } finally {
                        if (acquired) ReleaseBattleEffectBank(key);
                    }
                }
            } finally {
                if (generation == _battleEffectBankGeneration) {
                    _battleEffectBanksLoading = false;
                    _battleEffectBanksReady = true;
                }
            }
        }

        private void ReleaseBattleEffectBanks() {
            _battleEffectBankGeneration++;
            _battleEffectBanksLoading = false;
            _battleEffectBanksReady = false;
            _battleEffectBankDeadline = 0f;
            foreach (string key in _battleEffectBanks) ReleaseBattleEffectBank(key);
            _battleEffectBanks.Clear();
        }

        private void ReleaseBattleEffectBank(string key) {
            try { SimpleSingletonProvider<Core.AudioManager>.inst.UnloadBank(key); }
            catch (Exception ex) { WarnBattleEffect("释放攻击音效 Bank 失败：" + ex.Message); }
        }

        private void BeginBattleEffectAudio(float now) {
            if (_battleEffectCues.Count == 0 || !CanPlayIndividualVoice()) return;
            // 通用 Attack 若退回地图 Animator，不播放未实际采用的战斗 Timeline 音效。
            if (_battleEffectPreparedAction == "Attack" && !_battleClipPlaying) {
                ClearBattleEffectAudio();
                return;
            }
            if (!string.Equals(_runningClip, _battleEffectPreparedAction, StringComparison.OrdinalIgnoreCase)) {
                ClearBattleEffectAudio();
                return;
            }
            // 真实 Animator 状态自带的相同事件由原版播放，不另外重播，不注册全局拦截规则。
            if (!_battleClipPlaying && _previewAnimator?.animator != null) {
                try {
                    Animator animator = _previewAnimator.animator;
                    int hash = CompanionUnityCalls.FindState(animator, _runningClip);
                    var nativeEvents = new HashSet<uint>();
                    foreach (CharacterAnimationAudio native in CompanionUnityCalls.StateAnimationSounds(animator, hash)) {
                        if (native != null && !native.Debut && StaticConfigure.Audio.EventDict.TryGetValue(native.audioEventID, out var audio) && audio != null) {
                            nativeEvents.Add(audio.EventID);
                        }
                    }
                    _battleEffectCues.RemoveAll(cue => nativeEvents.Contains(cue.EventId));
                } catch (Exception ex) {
                    WarnBattleEffect("无法核对原生攻击声音，保留原生声音：" + ex.Message);
                    ClearBattleEffectAudio();
                    return;
                }
            }
            if (_battleEffectCues.Count == 0) return;
            _battleEffectStart = now;
            _battleEffectNext = 0;
            _battleEffectActive = true;
            UpdateBattleEffectAudio(now);
        }

        private bool UpdateBattleEffectAudio(float now) {
            if (!_battleEffectActive) return false;
            if (_hero == null || _home == null || !CanPlayIndividualVoice()) {
                ClearBattleEffectAudio();
                return false;
            }
            float elapsed = now - _battleEffectStart;
            while (_battleEffectNext < _battleEffectCues.Count && elapsed >= _battleEffectCues[_battleEffectNext].Delay) {
                BattleEffectCue cue = _battleEffectCues[_battleEffectNext++];
                if (cue.StopAt >= 0f && elapsed >= cue.StopAt) continue;
                PlayBattleEffect(cue, now);
            }
            for (int i = _battleEffectPlaying.Count - 1; i >= 0; i--) {
                BattleEffectPlayback item = _battleEffectPlaying[i];
                ActionVoicePlayback sound = item.Sound;
                if (sound.Ended) {
                    _battleEffectPlaying.RemoveAt(i);
                    continue;
                }
                if ((item.StopAt >= 0f && elapsed >= item.StopAt) ||
                    now >= sound.PostedAt + Math.Max(BattleEffectPlaybackTimeout, sound.EstimatedSeconds + 2f)) {
                    StopBattleEffect(sound.PlayingId);
                    _battleEffectPlaying.RemoveAt(i);
                    continue;
                }
                if (!sound.QueryUnavailable && now >= sound.NextQueryAt) {
                    sound.NextQueryAt = now + .2f;
                    try {
                        if (RawPlayingEvent(sound.PlayingId) != 0u) {
                            sound.SawPlaying = true;
                            sound.MissingQueries = 0;
                        } else if (++sound.MissingQueries >= 2 && (sound.SawPlaying ||
                            (sound.EstimatedSeconds > 0f && now >= sound.PostedAt + sound.EstimatedSeconds + .5f))) {
                            _battleEffectPlaying.RemoveAt(i);
                        }
                    } catch (Exception) { sound.QueryUnavailable = true; }
                }
            }
            bool pending = _battleEffectNext < _battleEffectCues.Count || _battleEffectPlaying.Count > 0;
            if (!pending) _battleEffectActive = false;
            return pending;
        }

        private void PlayBattleEffect(BattleEffectCue cue, float now) {
            try {
                var sound = new ActionVoicePlayback { PostedAt = now, NextQueryAt = now + .5f };
                // 与裁判音效一样，独立跟踪实际 PlayingID，不占用角色语音的播放状态。
                // GameEffect 原版通过 Stage 播放，WwiseAudioTrack 原版挂在导播对象上。
                GameObject target = cue.Source == "EffectObjTrack/GameEffect" ? FairyGUI.Stage.inst.gameObject :
                    (_previewObject ?? FairyGUI.Stage.inst.gameObject);
                uint id = PostActionVoice(cue.ConfigId, target, sound);
                if (id == 0u && target != FairyGUI.Stage.inst.gameObject) {
                    sound = new ActionVoicePlayback { PostedAt = now, NextQueryAt = now + .5f };
                    id = PostActionVoice(cue.ConfigId, FairyGUI.Stage.inst.gameObject, sound);
                }
                if (id == 0u) {
                    WarnBattleEffect("攻击音效未能播放：" + DescribeAudioEvent(cue.ConfigId));
                    return;
                }
                sound.PlayingId = id;
                _battleEffectPlaying.Add(new BattleEffectPlayback { Sound = sound, StopAt = cue.StopAt });
                if (LogActionVoiceIds) {
                    SdkLog.Info("StarCompanion", "角色攻击音效：角色=" + (_hero?.HeroId ?? 0) +
                        "，皮肤=" + (_skin?.ItemID ?? 0) + "，动作=" + _battleEffectPreparedAction +
                        "，Timeline=" + _battleEffectTimelineName + "，来源=" + cue.Source + "，" + DescribeAudioEvent(cue.ConfigId) +
                        "，延时=" + cue.Delay.ToString("0.###") + "秒，PlayingID=" + id);
                }
            } catch (Exception ex) { WarnBattleEffect("播放角色攻击音效失败：" + ex.Message); }
        }

        private void StopBattleEffect(uint playingId) {
            if (playingId == 0u) return;
            try { SimpleSingletonProvider<Core.AudioManager>.inst.StopPlayingBGM(playingId); }
            catch (Exception ex) { WarnBattleEffect("停止角色攻击音效失败：" + ex.Message); }
        }

        private void ClearBattleEffectAudio() {
            _battleEffectActive = false;
            _battleEffectPreparedAction = "";
            _battleEffectTimelineName = "";
            _battleEffectCues.Clear();
            _battleEffectNext = 0;
            foreach (var item in _battleEffectPlaying) {
                if (!item.Sound.Ended) StopBattleEffect(item.Sound.PlayingId);
            }
            _battleEffectPlaying.Clear();
        }

        private void WarnBattleEffect(string message) {
            if (_battleEffectWarnings.Add(message)) SdkLog.Warn("StarCompanion", message);
        }
    }
}
