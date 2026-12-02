#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features {
    // 有向关系：说话者 HeroId -> 对象 HeroId -> 指定语音。旧版整数数组仍可使用。
    internal static class HeroLinkageCatalog {
        private sealed class VoiceChoice {
            internal int AudioConfigId;
            internal int? SoundBankId;
        }
        private sealed class Rule {
            internal VoiceChoice? Default;
            internal readonly Dictionary<int, VoiceChoice> ByVoiceConfigId = new Dictionary<int, VoiceChoice>();
        }
        private static Dictionary<int, Dictionary<int, Rule>>? _overrides;
        private static readonly HashSet<string> Warnings = new HashSet<string>();

        internal static bool TryResolve(int speakerId, int partnerId, int voiceConfigId,
            CharacterVoiceConfigure voice, out int audioConfigId, out int bankId) {
            audioConfigId = 0;
            bankId = voice.SoundBank;
            if (speakerId <= 0 || partnerId <= 0 || speakerId == partnerId) return false;
            if (_overrides == null) _overrides = Parse();
            if (_overrides.TryGetValue(speakerId, out var partners)) {
                if (!partners.TryGetValue(partnerId, out var rule)) return false;
                if (rule.ByVoiceConfigId.TryGetValue(voiceConfigId, out var specific) &&
                    TryChoice(specific, speakerId, partnerId, voiceConfigId, voice.SoundBank,
                        out audioConfigId, out bankId)) return true;
                if (rule.Default != null && TryChoice(rule.Default, speakerId, partnerId, voiceConfigId,
                    voice.SoundBank, out audioConfigId, out bankId)) return true;
            }
            bankId = voice.SoundBank;
            // 未配置指定语音或指定配置失效：只回退同一对象的原版 ShowVoice。
            if (voice.ShowVoice == null) return false;
            voice.ShowVoice.TryGetValue(0, out int ordinary);
            if (!voice.ShowVoice.TryGetValue(partnerId, out int special) || special == ordinary ||
                !IsAvailable(special, voice.SoundBank)) return false;
            audioConfigId = special;
            return true;
        }

        private static bool TryChoice(VoiceChoice choice, int speakerId, int partnerId, int voiceConfigId,
            int defaultBank, out int audioConfigId, out int bankId) {
            bankId = choice.SoundBankId ?? defaultBank;
            audioConfigId = 0;
            if (IsAvailable(choice.AudioConfigId, bankId)) {
                audioConfigId = choice.AudioConfigId;
                return true;
            }
            Warn("联动语音配置不存在：角色=" + speakerId + "，对象=" + partnerId +
                "，语音配置=" + voiceConfigId + "，AudioConfigID=" + choice.AudioConfigId +
                "，SoundBankID=" + bankId + "；尝试备用语音配置。");
            return false;
        }

        private static bool IsAvailable(int configId, int bankId) {
            var audio = StaticConfigure.Audio;
            return configId > 0 && bankId >= 0 && audio != null &&
                audio.EventDict.TryGetValue(configId, out var evt) && evt != null && evt.EventID != 0u &&
                (bankId == 0 || audio.BankDict.TryGetValue(bankId, out var bank) && bank != null);
        }

        private static bool ReadId(string key, out int id) =>
            int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

        private static bool ReadNumber(object value, bool allowZero, out int id) {
            id = 0;
            if (!(value is double number) || number < (allowZero ? 0 : 1) ||
                number > int.MaxValue || number != Math.Floor(number)) return false;
            id = (int)number;
            return true;
        }

        private static VoiceChoice? ParseChoice(Dictionary<string, object> data, string path) {
            if (!data.TryGetValue("audioConfigId", out var rawId)) {
                if (data.ContainsKey("soundBankId")) Warn(path + "：soundBankId 必须和 audioConfigId 一起填写。");
                return null;
            }
            if (!ReadNumber(rawId, false, out int id)) {
                Warn(path + "：audioConfigId 必须是正整数。");
                return null;
            }
            var choice = new VoiceChoice { AudioConfigId = id };
            if (data.TryGetValue("soundBankId", out var rawBank)) {
                if (!ReadNumber(rawBank, true, out int bank)) {
                    Warn(path + "：soundBankId 必须是非负整数。");
                    return null;
                }
                choice.SoundBankId = bank;
            }
            return choice;
        }

        private static Dictionary<int, Dictionary<int, Rule>> Parse() {
            var result = new Dictionary<int, Dictionary<int, Rule>>();
            try {
                if (!CesiumJson.TryDeserialize(CompiledHeroLinkage.Json, out object parsed) ||
                    !(parsed is Dictionary<string, object> root) || !root.TryGetValue("relations", out var raw) ||
                    !(raw is Dictionary<string, object> relations)) throw new FormatException("relations 格式错误");
                foreach (var pair in relations) {
                    if (!ReadId(pair.Key, out int speaker)) { Warn("无效说话者 ID：" + pair.Key); continue; }
                    var partners = new Dictionary<int, Rule>();
                    if (pair.Value is List<object> legacy) {
                        foreach (var value in legacy) {
                            if (ReadNumber(value, false, out int partner) && partner != speaker)
                                partners[partner] = new Rule();
                        }
                    } else if (pair.Value is Dictionary<string, object> entries) {
                        foreach (var entry in entries) {
                            string path = "relations." + pair.Key + "." + entry.Key;
                            if (!ReadId(entry.Key, out int partner) || partner == speaker ||
                                !(entry.Value is Dictionary<string, object> data)) { Warn(path + "：无效联动对象或语音配置。"); continue; }
                            var rule = new Rule { Default = ParseChoice(data, path) };
                            if (data.TryGetValue("byVoiceConfigId", out var rawSpecific)) {
                                if (rawSpecific is Dictionary<string, object> specific) {
                                    foreach (var item in specific) {
                                        string itemPath = path + ".byVoiceConfigId." + item.Key;
                                        if (!ReadId(item.Key, out int id) || !(item.Value is Dictionary<string, object> values)) {
                                            Warn(itemPath + "：无效语音配置。"); continue;
                                        }
                                        VoiceChoice? choice = ParseChoice(values, itemPath);
                                        if (choice != null) rule.ByVoiceConfigId[id] = choice;
                                    }
                                } else Warn(path + "：byVoiceConfigId 必须是对象。");
                            }
                            partners[partner] = rule;
                        }
                    } else { Warn("relations." + pair.Key + "：必须是对象或旧版数组。"); continue; }
                    result[speaker] = partners;
                }
            } catch (Exception ex) {
                Warn("角色联动名单读取失败，使用游戏配表：" + ex.Message);
                result.Clear();
            }
            return result;
        }

        private static void Warn(string message) {
            if (Warnings.Add(message)) SdkLog.Warn("StarCompanion", message);
        }
    }
}
