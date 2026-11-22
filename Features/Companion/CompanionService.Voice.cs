#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Logging;
using Cysharp.Threading.Tasks;
using FairyGUI;
using UI;
using Tools;

namespace StarCompanion.Features.Companion {
    /// <summary>
    /// 使用游戏自己的 CharacterVoiceConfigure + Wwise Event，不替换系统语音通道。
    /// 只停止本 Mod 持有的 playing ID；音频 Bank 引用也只释放本 Mod 自己获取的那一份。
    /// </summary>
    internal sealed partial class CompanionService {
        private bool _voiceEnabled = true;
        private readonly System.Random _voiceRandom = new System.Random();
        private int _voiceGeneration;
        private int _voiceLoadedBank;
        private int _voiceLoadingBank;
        private int _voicePendingEvent;
        private uint _voicePlayingId;
        private bool _voiceWarned;

        private void SetVoiceEnabled(bool enabled) {
            if (_voiceEnabled == enabled) return;
            _voiceEnabled = enabled;
            if (!enabled) ResetVoiceForSelection();
            SyncAnimationSoundFilter();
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
            _voicePendingEvent = 0;
            _voiceLoadingBank = 0;
            int bank = _voiceLoadedBank;
            _voiceLoadedBank = 0;
            if (bank != 0) {
                try { SimpleSingletonProvider<Core.AudioManager>.inst.UnloadBank(bank); }
                catch (Exception ex) { WarnVoiceOnce("释放角色语音资源失败：" + ex.Message); }
            }
        }

        private void StopOwnVoice() {
            uint id = _voicePlayingId;
            _voicePlayingId = 0;
            if (id == 0u) return;
            try {
                // AudioManager.StopPlayingBGM 实际封装 AkSoundEngine.StopPlayingID，
                // 对单个声音实例生效，不会停止背景音乐或其他事件。
                SimpleSingletonProvider<Core.AudioManager>.inst.StopPlayingBGM(id);
            } catch (Exception ex) { WarnVoiceOnce("停止角色语音失败：" + ex.Message); }
        }

        private void RequestActionVoice(string clip) {
            StopOwnVoice();
            _voicePendingEvent = 0;
            if (!_voiceEnabled || _skin == null || clip == "Idle") return;
            try {
                int voiceId = _skin.Voice;
                CharacterVoiceConfigure? config = voiceId.GetVoiceConfigure();
                if (config == null) return;
                int eventId = ResolveVoiceEvent(config, clip);
                if (eventId <= 0) return;
                _voicePendingEvent = eventId;
                int bank = config.SoundBank;
                if (bank == 0 || bank == _voiceLoadedBank) {
                    PlayPendingVoice();
                } else if (_voiceLoadingBank != bank) {
                    _voiceLoadingBank = bank;
                    LoadVoiceBankAsync(_voiceGeneration, bank).Forget();
                }
            } catch (Exception ex) { WarnVoiceOnce("读取角色语音失败：" + ex.Message); }
        }

        private int ResolveVoiceEvent(CharacterVoiceConfigure config, string clip) {
            switch (clip) {
                case "Show": return PickRandomShowVoice(config);
                case "Walk":
                case "Walk-Back": return config.MoveVoice;
                case "Attack": return config.AtkVoice;
                case "Dodge":
                case "Hit": return config.DefVoice;
                case "Talent": return config.SkillVoice;
                case "Cheer": return config.WinVoice;
                case "Die":
                case "Cry":
                case "Hospitalized":
                case "Electricshock":
                case "Vomit": return config.EventVoice;
                case "Eat": return config.ShopVoice != 0 ? config.ShopVoice : config.EventVoice;
                // 没有对应原生语音配置的动作保持安静，绝不播放其他角色的台词。
                default: return 0;
            }
        }

        private int PickRandomShowVoice(CharacterVoiceConfigure config) {
            var candidates = new List<int>();
            var seen = new HashSet<int>();
            // ShowVoice 是按对手角色等场景索引的映射；桌宠不在对局里，
            // 从当前角色自己的非零入场语音中随机选一条，避免访问对局房间状态。
            foreach (int voiceId in config.ShowVoice.Values) {
                if (voiceId > 0 && seen.Add(voiceId)) candidates.Add(voiceId);
            }
            if (candidates.Count == 0) return config.SelectVoice;
            return candidates[_voiceRandom.Next(candidates.Count)];
        }

        private async UniTaskVoid LoadVoiceBankAsync(int generation, int bankId) {
            bool acquired = false;
            try {
                await SimpleSingletonProvider<Core.AudioManager>.inst.LoadBank(bankId);
                acquired = true;
                // 加载可能跨越换角色、关闭菜单、离开首页；旧 Bank 不得用于新角色。
                if (generation != _voiceGeneration || !_voiceEnabled || _home == null ||
                    _voiceLoadingBank != bankId) return;
                _voiceLoadingBank = 0;
                _voiceLoadedBank = bankId;
                acquired = false; // 转交给服务持有，Detach/换角时再释放。
                PlayPendingVoice();
            } catch (Exception ex) {
                if (generation == _voiceGeneration) {
                    _voiceLoadingBank = 0;
                    _voicePendingEvent = 0;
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
            _voicePendingEvent = 0;
            if (eventId == 0 || !_voiceEnabled || _home == null) return;
            try {
                _voicePlayingId = SimpleSingletonProvider<Core.AudioManager>.inst.SendEvent(
                    eventId, Stage.inst.gameObject);
            } catch (Exception ex) { WarnVoiceOnce("播放角色语音失败：" + ex.Message); }
        }

        private void WarnVoiceOnce(string reason) {
            if (_voiceWarned) return;
            _voiceWarned = true;
            SdkLog.Warn("StarCompanion", reason);
        }
    }
}
