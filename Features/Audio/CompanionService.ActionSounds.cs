#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using CesiumLoader.SDK.Configuration;
using Core;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using Tools;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private const int RefereeMonsterId = 1061;
        private static readonly int[] RefereeSkillIds = { 106101, 106102, 106112 };
        private const float RefereeBankTimeout = 20f;
        private const float RefereeEffectTimeout = 15f;
        private readonly HashSet<string> _refereeBanks = new HashSet<string>(StringComparer.Ordinal);
        private int _refereeBankGeneration;
        private bool _refereeBanksLoading;
        private bool _refereeBanksReady;
        private float _refereeBankDeadline;
        private readonly List<RefereeAudioPlan.Cue> _refereeCues = new List<RefereeAudioPlan.Cue>();
        private readonly List<ActionVoicePlayback> _refereeEffects = new List<ActionVoicePlayback>();
        private readonly HashSet<int> _refereeNativeSoundIds = new HashSet<int>();
        private readonly HashSet<string> _refereeAudioWarnings = new HashSet<string>(StringComparer.Ordinal);
        // 有名单（包括空名单）时也由专属流程管理语音，不走通用语音回退。
        private bool _refereeHasVoice;
        private string _refereeAudioClip = "";
        private readonly HashSet<string> _loggedRefereeCandidates = new HashSet<string>(StringComparer.Ordinal);
        private bool _refereeActionActive;
        private float _refereeActionStart;
        private int _refereeNextCue;

        private bool IsReferee => _monster?.Id == RefereeMonsterId;

        // BattleSceneController.LoadAudioBank 加载 NPC 和通用战斗音效 Bank；
        // 首页不一定加载这些资源。仅裁判需要补充，绝不加载战斗 BGM。
        private bool EnsureRefereeBanks() {
            if (!IsReferee || !CanPlayIndividualVoice() || _refereeBanksReady) return true;
            if (_refereeBanksLoading) {
                if (Realtime() < _refereeBankDeadline) return false;
                ReleaseRefereeBanks();
                _refereeBanksReady = true;
                WarnRefereeAudio("裁判音频资源加载超时，继续播放动作。");
                return true;
            }
            try {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                AddRefereeBankKey(keys, StaticGlobalData.AUDIO_BANK_Npc_01);
                AddRefereeBankKey(keys, StaticGlobalData.AUDIO_BANK_BGM_ROLE_COMMON);
                if (_skin != null && _skin.Voice > 0) {
                    CharacterVoiceConfigure? voice = _skin.Voice.GetVoiceConfigure();
                    if (voice != null) AddRefereeBankKey(keys, voice.SoundBank);
                }
                if (keys.Count == 0) WarnRefereeAudio("未找到裁判音频 Bank 配置，继续尝试原生声音。");
                _refereeBanksLoading = true;
                _refereeBankDeadline = Realtime() + RefereeBankTimeout;
                LoadRefereeBanksAsync(++_refereeBankGeneration, keys).Forget();
                return _refereeBanksReady;
            } catch (Exception ex) {
                _refereeBanksLoading = false;
                _refereeBanksReady = true;
                WarnRefereeAudio("读取裁判音频资源失败：" + ex.Message);
                return true;
            }
        }

        private static void AddRefereeBankKey(HashSet<string> keys, int bankId) {
            if (bankId > 0 && StaticConfigure.Audio.BankDict.TryGetValue(bankId, out var bank) &&
                bank != null && !string.IsNullOrWhiteSpace(bank.LoadKey)) {
                keys.Add(bank.LoadKey);
            }
        }

        private async UniTaskVoid LoadRefereeBanksAsync(int generation, HashSet<string> keys) {
            try {
                foreach (string key in keys) {
                    if (generation != _refereeBankGeneration || !IsReferee || _home == null ||
                        !CanPlayIndividualVoice()) return;
                    bool acquired = false;
                    try {
                        await SimpleSingletonProvider<Core.AudioManager>.inst.LoadBank(key);
                        acquired = true;
                        if (generation != _refereeBankGeneration || !IsReferee || _home == null ||
                            !CanPlayIndividualVoice()) return;
                        _refereeBanks.Add(key);
                        acquired = false; // 引用由本桌宠持有，换角或关闭时释放。
                    } catch (Exception ex) {
                        WarnRefereeAudio("裁判音频 Bank 加载失败：" + key + "，" + ex.Message);
                    } finally {
                        if (acquired) ReleaseRefereeBank(key);
                    }
                }
            } finally {
                if (generation == _refereeBankGeneration) {
                    _refereeBanksLoading = false;
                    _refereeBanksReady = true;
                }
            }
        }

        private void ReleaseRefereeBanks() {
            _refereeBankGeneration++;
            _refereeBanksLoading = false;
            _refereeBanksReady = false;
            _refereeBankDeadline = 0f;
            foreach (string key in _refereeBanks) ReleaseRefereeBank(key);
            _refereeBanks.Clear();
        }

        private void ReleaseRefereeBank(string key) {
            try { SimpleSingletonProvider<Core.AudioManager>.inst.UnloadBank(key); }
            catch (Exception ex) { WarnRefereeAudio("释放裁判音频 Bank 失败：" + ex.Message); }
        }

        private static bool TryRefereeAnimation(PerformInfoConfigure perform, string action,
            out int start, out int end, out bool first) {
            start = int.MaxValue;
            end = int.MaxValue;
            first = true;
            if (perform.Animations == null) return false;
            foreach (var pair in perform.Animations) {
                if (string.Equals(pair.Key, action, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ActionLocalization.Normalize(pair.Key).Replace("_", ""),
                        ActionLocalization.Normalize(action).Replace("_", ""), StringComparison.Ordinal)) {
                    start = Math.Min(start, pair.Value);
                }
            }
            if (start == int.MaxValue) return false;
            foreach (var pair in perform.Animations) {
                if (pair.Value < start) first = false;
                if (pair.Value > start) end = Math.Min(end, pair.Value);
            }
            return true;
        }

        // AudioEvent 没有 Voice/SFX 类型字段。RefereeCall.Audio 是裁判解说的候选来源，
        // Skill.PerformSelf.Audio 是技能声音来源；名称中明确的标记优先，未知分类不跨动作猜测。
        private static bool RefereeEffectName(string name) {
            string key = "_" + ActionLocalization.Normalize(name) + "_";
            return key.Contains("_sfx_") || key.Contains("_se_") || key.Contains("_fx_") ||
                key.Contains("_effect_") || key.Contains("_sound_effect_");
        }

        private static bool RefereeVoiceName(string name) {
            string key = "_" + ActionLocalization.Normalize(name) + "_";
            return !RefereeEffectName(name) && (key.Contains("_voice_") || key.Contains("_vo_") ||
                key.Contains("_dialog_") || key.Contains("_dialogue_") || key.Contains("_commentary_"));
        }

        private static bool TryRefereeEvent(int id, out AudioEventConfigure audio, bool includeBlocked = false) {
            if (!StaticConfigure.Audio.EventDict.TryGetValue(id, out audio) || audio == null ||
                audio.EventID == 0u || (!includeBlocked && GameSettings.angelMode && audio.IsBlock)) return false;
            string name = "_" + ActionLocalization.Normalize(audio.EventName) + "_";
            return !name.Contains("_stop_") && !name.Contains("_bgm_") && !name.Contains("_music_");
        }

        private static float RefereeDelay(int time, long animationStart) =>
            (float)Math.Max(0L, (long)time - animationStart) / 1000f;

        private void AddRefereePerformAudio(RefereeAudioPlan plan, PerformInfoConfigure perform,
            string action, bool skill, string source) {
            if (!TryRefereeAnimation(perform, action, out int start, out int end, out bool first) ||
                perform.Audio == null) return;
            foreach (var pair in perform.Audio) {
                if ((!first && pair.Value < start) || pair.Value >= end ||
                    !TryRefereeEvent(pair.Key, out var audio, includeBlocked: true)) continue;
                bool voice = RefereeVoiceName(audio.EventName);
                // 非技能演出的明确语音也可作为候选；不把其他解说演出的未知音效叠加到预览。
                if (voice || (skill && !(GameSettings.angelMode && audio.IsBlock))) {
                    plan.Add(pair.Key, audio.EventID, RefereeDelay(pair.Value, start), voice, source);
                }
            }
        }

        // 仅收集配表及原生动画语音，不开始播放、不修改动作状态。
        private RefereeAudioPlan CollectRefereeAudioPlan(string clip, bool logUnclassified = false) {
            string action = clip;
            var plan = new RefereeAudioPlan();
            foreach (var pair in StaticConfigure.Perform.TriggerDict) {
                var trigger = pair.Value;
                if (trigger == null || trigger.PerformTriggerActionType != PerformTriggerActionType.RefereeCall ||
                    trigger.PerformTriggerActionParams == null || trigger.PerformTriggerActionParams.Count <= 1 ||
                    !StaticConfigure.Perform.InfoDict.TryGetValue(trigger.PerformTriggerActionParams[0], out var perform) ||
                    perform == null || !TryRefereeAnimation(perform, action, out int start, out _, out _)) continue;
                if (trigger.Audio != null) {
                    foreach (var entry in trigger.Audio) {
                        if (!TryRefereeEvent(entry.Key, out var audio, includeBlocked: true) || RefereeEffectName(audio.EventName)) continue;
                        // 原版 Audio 在 TimeDelay 之前安排；桌宠以动作开始为零点，提前的台词立即播放。
                        plan.Add(entry.Key, audio.EventID,
                            RefereeDelay(entry.Value, (long)trigger.TimeDelay + start), true,
                            "Trigger:" + pair.Key + "/Perform:" + perform.Id);
                    }
                }
                AddRefereePerformAudio(plan, perform, action, false,
                    "Trigger:" + pair.Key + "/Perform:" + perform.Id);
            }
            foreach (int skillId in RefereeSkillIds) {
                if (StaticConfigure.Skill.InfoDict.TryGetValue(skillId, out var skill) && skill != null &&
                    StaticConfigure.Perform.InfoDict.TryGetValue(skill.PerformSelf, out var perform) && perform != null) {
                    AddRefereePerformAudio(plan, perform, action, true,
                        "Skill:" + skillId + "/Perform:" + skill.PerformSelf);
                }
            }
            // 死亡等动作可能只在 Animator 的 CharacterAnimationAudio 中绑定语音。
            // 已明确的死亡语音由 RefereeVoiceLists 固定选择；这里仍收集原生候选用于去重。
            Animator? animator = _previewAnimator?.animator;
            if (animator != null) {
                int hash = CompanionUnityCalls.FindState(animator, clip);
                foreach (CharacterAnimationAudio native in CompanionUnityCalls.StateAnimationSounds(animator, hash)) {
                    if (native == null || native.Debut ||
                        !TryRefereeEvent(native.audioEventID, out var audio, includeBlocked: true)) continue;
                    if (RefereeVoiceName(audio.EventName)) {
                        plan.Add(native.audioEventID, audio.EventID, 0f, true, "Animator:" + clip);
                    } else if (logUnclassified && LogActionVoiceIds) {
                        string line = "裁判原生动作音频（未分类）：动作=" + clip + "，名单键=" + action +
                            "，" + DescribeAudioEvent(native.audioEventID);
                        if (_loggedRefereeCandidates.Add(line)) SdkLog.Info("StarCompanion", line);
                    }
                }
            }
            return plan;
        }

        // 导出在菜单挂载后的更新中独立执行，先消费请求，避免异常后每帧重试。
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ExportPendingRefereeVoiceCandidates() {
            var actions = _pendingRefereeVoiceExport;
            _pendingRefereeVoiceExport = null;
            if (actions == null || !IsReferee || _submenuKind != "action" ||
                _submenu == null || _submenu.isDisposed || _submenu.parent == null) return;
            ExportRefereeVoiceCandidates(actions);
        }

        // 开发用：导出实际动作的配表候选，不覆盖随 DLL 内嵌的人工名单。
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ExportRefereeVoiceCandidates(List<CompanionAction> actions) {
            CompanionService root = _rootCompanion ?? this;
            if (!IsReferee || actions.Count == 0 ||
                root._config?.GetBool("companion.exportRefereeVoiceLists", false) != true) return;
            try {
                string? rosterPath = root._rosterStore?.FilePath;
                if (string.IsNullOrEmpty(rosterPath)) return;
                string? directory = Path.GetDirectoryName(rosterPath);
                if (string.IsNullOrEmpty(directory)) return;
                var entries = new Dictionary<string, object>(StringComparer.Ordinal);
                // 使用项目已经广泛使用的 List/HashSet，避免引入新的 AOT 泛型集合。
                var clips = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var action in actions) {
                    if (action.Clip != "Idle" && !RefereeVoiceLists.IsFixedAction(action.Clip) && seen.Add(action.Clip)) {
                        clips.Add(action.Clip);
                    }
                }
                clips.Sort(StringComparer.Ordinal);
                foreach (string clip in clips) {
                    List<object> names = RefereeVoiceLists.CandidateNames(CollectRefereeAudioPlan(clip).DefaultVoiceIds());
                    entries.Add(clip, names.Count == 0 ? null! : names);
                }
                string json = CesiumJson.SerializePretty(entries);
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "referee_voices_export.json");
                File.WriteAllText(path, json, new UTF8Encoding(false));
                SdkLog.Info("StarCompanion", "裁判原名语音候选已导出：" + path + "\n" + json);
            } catch (Exception ex) {
                WarnRefereeAudio("导出裁判原名语音候选失败：" + ex.Message);
            }
        }

        private void PrepareRefereeActionAudio(string clip) {
            ClearRefereeActionAudio();
            if (!IsReferee || !CanPlayIndividualVoice() || _home == null || clip == "Idle" ||
                (clip == "Show" && _automaticEntranceAction && IsMultipleCompanionsVisible())) return;
            try {
                string action = clip;
                _refereeAudioClip = clip;
                RefereeAudioPlan plan = CollectRefereeAudioPlan(clip, true);
                // 动作名单使用原始动作名，和实际预览选择一致。
                List<int> defaults = plan.DefaultVoiceIds();
                if (LogActionVoiceIds) {
                    foreach (var cue in plan.Discovered) {
                        string line = "裁判音频候选：动作=" + clip + "，名单键=" + action + "，类别=" +
                            (cue.Voice ? "语音" : "技能音效（自动分类）") + "，" + DescribeAudioEvent(cue.ConfigId) +
                            "，来源=" + cue.Source + "，延时=" + cue.Delay.ToString("0.###") + "秒";
                        if (_loggedRefereeCandidates.Add(line)) SdkLog.Info("StarCompanion", line);
                    }
                }
                IReadOnlyList<string>? entries = RefereeVoiceLists.Read(action);
                var ids = new List<int>();
                if (entries != null) {
                    foreach (string eventName in entries) {
                        if (RefereeVoiceLists.TryResolveConfigId(eventName, out int id)) {
                            ids.Add(id);
                        } else {
                            WarnRefereeAudio("裁判名单事件不存在或不唯一：动作=" + action + "，EventName=" + eventName);
                        }
                    }
                } else {
                    ids.AddRange(defaults);
                    if (LogActionVoiceIds && defaults.Count > 0 && !RefereeVoiceLists.IsFixedAction(action)) {
                        string draft = "裁判内嵌名单候选（动作事件，台词另按素材编号维护）：" + RefereeVoiceLists.FormatCandidates(action, defaults);
                        if (_loggedRefereeCandidates.Add(draft)) SdkLog.Info("StarCompanion", draft);
                    }
                }
                List<RefereeAudioPlan.Cue>? voiceList = null;
                if (entries != null || defaults.Count > 0) {
                    voiceList = new List<RefereeAudioPlan.Cue>();
                    foreach (int id in ids) {
                        if (!TryRefereeEvent(id, out var audio, includeBlocked: true) || RefereeEffectName(audio.EventName)) {
                            WarnRefereeAudio("裁判名单语音不可用：动作=" + action + "，配置ID=" + id);
                            continue;
                        }
                        if (GameSettings.angelMode && audio.IsBlock) continue;
                        voiceList.Add(new RefereeAudioPlan.Cue(id, audio.EventID,
                            plan.GetDelay(audio.EventID), true, entries == null ? "自动候选:" + action : "动作名单:" + action));
                    }
                }
                _refereeCues.AddRange(plan.Select(_voiceRandom, voiceList, out var replacedEvents, out int voiceCount));
                _refereeHasVoice = voiceList != null || voiceCount > 0;
                if (LogActionVoiceIds) {
                    SdkLog.Info("StarCompanion", "裁判动作音频：" + clip + "，名单键=" + action +
                        "，来源=" + (entries == null ? "自动候选" : "内嵌名单") + "，语音候选=" + voiceCount +
                        "，技能音效=" + (_refereeCues.Count - (voiceCount > 0 ? 1 : 0)));
                    foreach (var cue in _refereeCues) {
                        if (cue.Voice) {
                            SdkLog.Info("StarCompanion", "裁判本次选中语音：动作=" + clip + "，" +
                                DescribeAudioEvent(cue.ConfigId));
                        }
                    }
                }
                foreach (int id in _ownAnimationSfxIds) {
                    if (StaticConfigure.Audio.EventDict.TryGetValue(id, out var native) && native != null &&
                        replacedEvents.Contains(native.EventID)) _refereeNativeSoundIds.Add(id);
                }
                SyncAnimationSoundFilter();
                if (entries == null && _refereeCues.Count == 0 && (action.StartsWith("Commentary", StringComparison.OrdinalIgnoreCase) ||
                    RefereeVoiceLists.UsesOriginalCandidates(action))) {
                    WarnRefereeAudio("裁判动作未匹配到演出声音：" + clip + "，保留原生音效。");
                }
            } catch (Exception ex) {
                ClearRefereeActionAudio();
                WarnRefereeAudio("读取裁判动作声音失败：" + ex.Message);
            }
        }

        private void BeginRefereeActionAudio(float now) {
            if (_refereeCues.Count == 0) return;
            _refereeActionStart = now;
            _refereeNextCue = 0;
            _refereeActionActive = true;
            UpdateRefereeActionAudio(now);
        }

        private bool UpdateRefereeActionAudio(float now) {
            if (!_refereeActionActive) return false;
            if (!IsReferee || !CanPlayIndividualVoice() || _home == null) {
                ClearRefereeActionAudio();
                return false;
            }
            while (_refereeNextCue < _refereeCues.Count &&
                now >= _refereeActionStart + _refereeCues[_refereeNextCue].Delay) {
                RefereeAudioPlan.Cue cue = _refereeCues[_refereeNextCue++];
                if (cue.Voice) {
                    _voicePendingEvent = cue.ConfigId;
                    AwaitActionVoice();
                    _actionVoice!.Special = true;
                    _actionVoice.TraceMedia = true;
                    _actionVoice.TraceConfigId = cue.ConfigId;
                    _actionVoice.TraceClip = _refereeAudioClip;
                    PlayPendingVoice();
                    if (_voicePlayingId == 0u) {
                        WarnRefereeAudio("裁判动作语音未能播放，事件 ID：" + cue.ConfigId);
                    } else if (LogActionVoiceIds) {
                        SdkLog.Info("StarCompanion", "裁判语音已提交：动作=" + _refereeAudioClip + "，" +
                            DescribeAudioEvent(cue.ConfigId) + "，PlayingID=" + _voicePlayingId);
                    }
                } else {
                    PlayRefereeEffect(cue.ConfigId, now);
                }
            }
            for (int i = _refereeEffects.Count - 1; i >= 0; i--) {
                ActionVoicePlayback effect = _refereeEffects[i];
                if (effect.Ended) {
                    _refereeEffects.RemoveAt(i);
                    continue;
                }
                if (!effect.QueryUnavailable && now >= effect.NextQueryAt) {
                    effect.NextQueryAt = now + .2f;
                    try {
                        if (RawPlayingEvent(effect.PlayingId) != 0u) {
                            effect.SawPlaying = true;
                            effect.MissingQueries = 0;
                        } else if (++effect.MissingQueries >= 2 && (effect.SawPlaying ||
                            (effect.EstimatedSeconds > 0f && now >= effect.PostedAt + effect.EstimatedSeconds + .5f))) {
                            _refereeEffects.RemoveAt(i);
                            continue;
                        }
                    } catch (Exception) { effect.QueryUnavailable = true; }
                }
                if (now >= effect.PostedAt + Math.Max(RefereeEffectTimeout, effect.EstimatedSeconds + 2f)) {
                    StopRefereeEffect(effect.PlayingId);
                    _refereeEffects.RemoveAt(i);
                }
            }
            return _refereeNextCue < _refereeCues.Count || _refereeEffects.Count > 0;
        }

        private void PlayRefereeEffect(int eventId, float now) {
            try {
                GameObject target = _previewObject ?? Stage.inst.gameObject;
                var playback = new ActionVoicePlayback { PostedAt = now, NextQueryAt = now + .5f };
                uint id = PostActionVoice(eventId, target, playback);
                if (id == 0u && target != Stage.inst.gameObject) {
                    playback = new ActionVoicePlayback { PostedAt = now, NextQueryAt = now + .5f };
                    id = PostActionVoice(eventId, Stage.inst.gameObject, playback);
                }
                if (id == 0u) {
                    WarnRefereeAudio("裁判技能音效未能播放，事件 ID：" + eventId);
                    return;
                }
                playback.PlayingId = id;
                _refereeEffects.Add(playback);
                if (LogActionVoiceIds) {
                    SdkLog.Info("StarCompanion", "裁判技能音效已提交：动作=" + _refereeAudioClip + "，" +
                        DescribeAudioEvent(eventId) + "，PlayingID=" + id);
                }
            } catch (Exception ex) { WarnRefereeAudio("播放裁判技能音效失败：" + ex.Message); }
        }

        private void StopRefereeEffect(uint playingId) {
            if (playingId == 0u) return;
            try { SimpleSingletonProvider<Core.AudioManager>.inst.StopPlayingBGM(playingId); }
            catch (Exception ex) { WarnRefereeAudio("停止裁判技能音效失败：" + ex.Message); }
        }

        private void ClearRefereeActionAudio() {
            bool hadFilter = _refereeNativeSoundIds.Count > 0;
            _refereeNativeSoundIds.Clear();
            _refereeActionActive = false;
            _refereeHasVoice = false;
            _refereeAudioClip = "";
            _refereeCues.Clear();
            _refereeNextCue = 0;
            if (_actionVoice?.Special == true) StopOwnVoice();
            foreach (var effect in _refereeEffects) {
                if (!effect.Ended) StopRefereeEffect(effect.PlayingId);
            }
            _refereeEffects.Clear();
            if (hadFilter) SyncAnimationSoundFilter();
        }

        private void WarnRefereeAudio(string message) {
            if (_refereeAudioWarnings.Add(message)) SdkLog.Warn("StarCompanion", message);
        }
    }
}
