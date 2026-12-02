#nullable enable
using System;
using Core.Unit;
using CesiumLoader.SDK.Logging;
using Tools;
using UI;
using UnityEngine.Timeline;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private enum BattleVoiceRole { None, Attacker, Defender }

        private int ResolveBattleVoiceEvent(CharacterVoiceConfigure voice, string clip) {
            if (_hero == null) return 0;
            BattleVoiceRole role = BattleVoiceRole.None;
            try {
                role = ClassifyBattleVoice(clip);
            } catch (Exception ex) {
                WarnVoiceOnce("读取角色战斗语音配置失败：" + ex.Message);
            }
            if (role == BattleVoiceRole.None) return 0;
            int id = role == BattleVoiceRole.Attacker ? voice.AtkVoice : voice.DefVoice;
            if (LogActionVoiceIds) {
                SdkLog.Info("StarCompanion", "角色战斗语音：动作=" + clip + "，字段=" +
                    (role == BattleVoiceRole.Attacker ? "AtkVoice" : "DefVoice") + "，" + DescribeAudioEvent(id));
            }
            return id;
        }

        private BattleVoiceRole ClassifyBattleVoice(string clip) {
            // 这些原始片段名已出现在本项目的动作本地化中；同时兼容原版战斗配置命名。
            // ATK/DEF 台词在投骰及确认防御/闪避时触发，准备动作不需要真正开始攻击才配音。
            string key = ActionLocalization.Normalize(clip).Replace("_", "");
            switch (key) {
                case "fightidleattack":
                case "battleidleattack":
                case "fightidlemove":
                case "battleidlemove":
                case "fightmove":
                case "battlemove":
                case "fightmovestart":
                case "battlemovestart":
                case "fightattack":
                case "battleattack":
                case "fightattacklite":
                case "fightattackhard":
                    return BattleVoiceRole.Attacker;
                case "fightidledefense":
                case "battleidledefense":
                case "fightidledefence":
                case "battleidledefence":
                case "fightidledefend":
                    return BattleVoiceRole.Defender;
                case "idle":
                case "fightidle":
                case "battleidle":
                case "hit":
                case "fightattackeffect":
                case "fighthit":
                case "fighthit01":
                case "fighthit02":
                case "fightdodge":
                case "fightdie":
                case "fightdead":
                case "fightdeath":
                case "fightidleattackend":
                case "battleidleattackend":
                case "dodge":
                case "die":
                case "dead":
                case "death":
                    return BattleVoiceRole.None;
            }
            if (_skin == null || _activeRoleAsset?.timelineAssets == null) return BattleVoiceRole.None;
            BattleResourceInfoConfigure? battle = _skin.CharacterBattlleRes.GetTimelineAssetName();
            if (battle == null) return BattleVoiceRole.None;
            bool Matches(string name) => BattleTimelineHasVoiceClip(name, clip);
            bool attacker = Matches(battle.BattleIdleAttack) || Matches(battle.Movestart) || Matches(battle.Move);
            bool defender = Matches(battle.BattleIdleDefense);
            bool other = Matches(battle.BattleIdleattackEnd) || Matches(battle.Hurt) ||
                Matches(battle.Dodge) || Matches(battle.Dead) || Matches(battle.Win);
            foreach (var pair in battle.Attack) {
                if (Matches(pair.Value)) attacker = true;
            }
            // 皮肤还可能按骰点、Buff 等切换战斗资源。首页没有真实战斗条件，
            // 只从实际选择的片段判断它属于哪一类，不模拟战斗属性或选择覆盖条件。
            var overrides = BattleTimelineHandle.GetOverRideConfigure(battle);
            if (overrides != null) {
                foreach (var item in overrides.BattleResourceOverRideConfigureItems) {
                    if (item == null) continue;
                    attacker |= Matches(item.BattleIdleAttack) || Matches(item.Movestart) ||
                        Matches(item.Move) || Matches(item.Attack);
                    defender |= Matches(item.BattleIdleDefense);
                    other |= Matches(item.BattleIdleattackEnd) || Matches(item.Hurt) ||
                        Matches(item.Dodge) || Matches(item.Dead) || Matches(item.Win);
                }
            }
            // 共用片段和收尾/受伤片段不强行选择攻击或防御台词。
            if (other || attacker == defender) return BattleVoiceRole.None;
            return attacker ? BattleVoiceRole.Attacker : BattleVoiceRole.Defender;
        }

        private bool BattleTimelineHasVoiceClip(string timelineName, string clip) {
            if (string.IsNullOrEmpty(timelineName) || _activeRoleAsset?.timelineAssets == null) return false;
            foreach (TimelineAsset timeline in _activeRoleAsset.timelineAssets) {
                if (timeline == null || !string.Equals(timeline.name, timelineName, StringComparison.Ordinal)) continue;
                if (string.Equals(timeline.name, clip, StringComparison.OrdinalIgnoreCase)) return true;
                foreach (TrackAsset track in timeline.GetOutputTracks()) {
                    if (!(track is AnimationTrack) || ContainsAny(track.name ?? "", "Camera", "Effect", "Background", "CutIn")) continue;
                    foreach (TimelineClip part in track.GetClips()) {
                        if (part.asset is AnimationPlayableAsset playable && playable.clip != null &&
                            string.Equals(CompanionUnityCalls.Name(playable.clip), clip, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
            }
            return false;
        }
    }
}
