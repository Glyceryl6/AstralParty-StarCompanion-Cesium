#nullable enable
using System;
using System.Collections.Generic;
using Tools;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 登录首页联动由主桌宠协调；新增桌宠和手动入场共用原版语音表。
        // ShowVoice[其他角色ID] 为联动语音，ShowVoice[0] 为普通入场语音。
        private bool _linkageVoiceEnabled = true;
        private bool _playLinkageOnHomeEnter;
        private bool _homeLinkageEvaluated;
        private CompanionService? _homeLinkageSpeaker;

        private struct LinkageVoiceCandidate {
            internal CompanionService Speaker;
            internal int EventId;
            internal int BankId;

            internal LinkageVoiceCandidate(CompanionService speaker, int eventId, int bankId) {
                Speaker = speaker;
                EventId = eventId;
                BankId = bankId;
            }
        }

        private bool TryPickPartnerShowVoice(CharacterVoiceConfigure voice, out LinkageVoiceCandidate chosen) {
            chosen = default;
            CompanionService root = _rootCompanion ?? this;
            if (_hero == null || _skin == null || !root._linkageVoiceEnabled || root._rosterStore == null) return false;
            // 直接使用当前皮肤的 Character.VoiceDict 配置（与完整语音数据导出同源）。
            var showVoices = voice.ShowVoice;
            var audio = StaticConfigure.Audio;
            int bankId = voice.SoundBank;
            if (showVoices == null || showVoices.Count == 0 || audio == null || bankId < 0 ||
                (bankId != 0 && (!audio.BankDict.TryGetValue(bankId, out var bank) || bank == null))) return false;

            var partners = new HashSet<int>();
            var candidates = new List<LinkageVoiceCandidate>();
            foreach (var profile in root._rosterStore.Profiles) {
                int partner = profile.HeroId;
                // 0 是默认语音键；怪物、说话者自身和重复角色不参与匹配。
                if (profile.Kind != "hero" || partner <= 0 || partner == _hero.HeroId || !partners.Add(partner)) continue;
                if (!showVoices.TryGetValue(partner, out int eventId) || eventId <= 0 ||
                    !audio.EventDict.TryGetValue(eventId, out var evt) || evt == null || evt.EventID == 0u) continue;
                candidates.Add(new LinkageVoiceCandidate(this, eventId, bankId));
            }
            // 每个对象等概率，即使两个对象使用同一语音也不合并候选。
            if (candidates.Count == 0) return false;
            chosen = candidates[_voiceRandom.Next(candidates.Count)];
            return true;
        }

        private void TryPlayHomeLinkageVoice() {
            if (_slotIndex != 0 || _home == null || !_shown || _host == null ||
                !UIManager.hasInstance || UIManager.inst.currentPanel != _home ||
                !ReferenceEquals(_loginEntranceHome, _home) ||
                _companionCount < 2 || _homeLinkageEvaluated ||
                _otherCompanions.Count != _companionCount - 1) return;

            // 等每位桌宠选好角色与皮肤再判断。空角色时暂时不作决定，
            // 防止首次进入首页的异步数据初始化遗漏角色组合。
            // 怪物不参与角色联动，但不应阻止同屏其他英雄匹配组合。
            var members = new List<CompanionService>();
            if (_skin == null || (_hero == null && _monster == null)) return;
            if (_hero != null) members.Add(this);
            foreach (CompanionService companion in _otherCompanions) {
                if (!companion._shown || companion._host == null ||
                    companion._home != _home || companion._skin == null ||
                    (companion._hero == null && companion._monster == null)) return;
                if (companion._hero != null) members.Add(companion);
            }
            _homeLinkageEvaluated = true;
            if (members.Count < 2 || !_voiceEnabled || !_linkageVoiceEnabled ||
                !_playLinkageOnHomeEnter) return;

            var matches = new List<LinkageVoiceCandidate>();
            foreach (CompanionService speaker in members) {
                if (!speaker.CanPlayIndividualVoice()) continue;
                CharacterVoiceConfigure? voice = speaker._skin!.Voice.GetVoiceConfigure();
                if (voice != null && speaker.TryPickPartnerShowVoice(voice, out var candidate))
                    matches.Add(candidate);
            }
            if (matches.Count == 0) return; // 没有可靠联动配置时，保持完全安静。

            // 本阶段只播一条，多个候选随机挑选，后续可为个别角色扩展有序对话。
            LinkageVoiceCandidate chosen = matches[_voiceRandom.Next(matches.Count)];
            _homeLinkageSpeaker = chosen.Speaker;
            chosen.Speaker.RequestLinkageVoice(chosen.EventId, chosen.BankId);
        }

        private void ForgetLinkageSpeakerOnManualAction() {
            CompanionService root = _rootCompanion ?? this;
            if (ReferenceEquals(root._homeLinkageSpeaker, this))
                root._homeLinkageSpeaker = null;
        }

        private void OnHomeRosterChanged() {
            CompanionService root = _rootCompanion ?? this;
            root.CancelHomeLinkageVoice();
            // 更改角色或数量不重新触发登录联动，新桌宠的入场由独立队列处理。
            // 下一次重新登录后的首次首页才重新评估联动。
            root._homeLinkageEvaluated = true;
            root.ResetVoiceForSelection();
            foreach (CompanionService pet in root._otherCompanions)
                pet.ResetVoiceForSelection();
        }

        private void CancelHomeLinkageVoice() {
            CompanionService root = _rootCompanion ?? this;
            CompanionService? speaker = root._homeLinkageSpeaker;
            root._homeLinkageSpeaker = null;
            if (speaker != null) speaker.ResetVoiceForSelection();
        }
    }
}
