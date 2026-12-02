#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using Tools;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private bool _heroVoiceDataExported;
        private float _nextHeroVoiceDataExport;

        // 只在主桌宠的 Tick 中运行；不播放语音，不加载音频 Bank，也不修改游戏配置。
        private void TryExportHeroVoiceData() {
            if (_config == null || !_config.GetBool("companion.exportHeroVoiceData", false)) {
                _heroVoiceDataExported = false;
                _nextHeroVoiceDataExport = 0f;
                return;
            }
            if (_heroVoiceDataExported || _rosterStore == null || !UIManager.hasInstance ||
                !(UIManager.inst.currentPanel is HomePanel) || Realtime() < _nextHeroVoiceDataExport) return;
            _nextHeroVoiceDataExport = Realtime() + 2f;
            try {
                var character = StaticConfigure.Character;
                var skinConfig = StaticConfigure.Skin;
                var audio = StaticConfigure.Audio;
                var textConfig = StaticConfigure.STRVoice;
                if (character == null || skinConfig == null || audio == null || character.InfoDict.Count == 0 ||
                    character.VoiceDict.Count == 0 || skinConfig.StandingPaintingDict.Count == 0 ||
                    audio.EventDict.Count == 0 || audio.BankDict.Count == 0) return;

                var heroes = new Dictionary<string, object>();
                foreach (var entry in character.InfoDict) {
                    var hero = entry.Value;
                    if (hero == null) continue;
                    var skins = new List<object>();
                    if (skinConfig.StandingPaintingDict.TryGetValue(hero.StandingPainting, out var group) && group != null) {
                        foreach (var skin in group.SkinStandingPaintingConfigureItems) {
                            if (skin == null) continue;
                            skins.Add(new Dictionary<string, object> {
                                { "skinItemId", skin.ItemID }, { "skinName", SkinName(skin) },
                                { "isDefault", skin.IsDefault }, { "voiceConfigId", skin.Voice },
                                { "voiceConfigFound", character.VoiceDict.ContainsKey(skin.Voice) }
                            });
                        }
                    }
                    heroes[VoiceExportKey(entry.Key)] = new Dictionary<string, object> {
                        { "heroId", entry.Key }, { "name", hero.NameID.GetLocal(UIStringType.Character) },
                        { "nameTextId", hero.NameID }, { "standingPaintingId", hero.StandingPainting },
                        { "skins", skins }
                    };
                }

                // 所有语音配置（包括未关联到某个英雄皮肤的行），原样保留零值和 ShowVoice 的全部键。
                var voiceConfigs = new Dictionary<string, object>();
                foreach (var entry in character.VoiceDict) {
                    var voice = entry.Value;
                    if (voice == null) continue;
                    var show = new Dictionary<string, object>();
                    foreach (var pair in voice.ShowVoice) show[VoiceExportKey(pair.Key)] = pair.Value;
                    voiceConfigs[VoiceExportKey(entry.Key)] = new Dictionary<string, object> {
                        { "voiceConfigId", entry.Key }, { "rowId", voice.Id }, { "soundBankId", voice.SoundBank },
                        { "AchieveVoice", voice.AchieveVoice }, { "AtkVoice", voice.AtkVoice },
                        { "CardVoice", voice.CardVoice }, { "DefVoice", voice.DefVoice },
                        { "EventVoice", voice.EventVoice }, { "KillVoice", voice.KillVoice },
                        { "LvUpVoice", voice.LvUpVoice }, { "MoveVoice", voice.MoveVoice },
                        { "SelectVoice", voice.SelectVoice }, { "ShopVoice", voice.ShopVoice },
                        { "SkillVoice", voice.SkillVoice }, { "WinVoice", voice.WinVoice },
                        { "AwakeVoice", voice.AwakeVoice }, { "FanfareVoice", voice.FanfareVoice },
                        { "ShowVoice", show }
                    };
                }

                // EventDict 还包括音效等非语音事件：不按名称猜测是否为角色语音。
                // 单独的索引使未被 CharacterVoiceConfigure 引用的候选也可以查找。
                var events = new Dictionary<string, object>();
                foreach (var entry in audio.EventDict) {
                    var evt = entry.Value;
                    if (evt == null) continue;
                    events[VoiceExportKey(entry.Key)] = new Dictionary<string, object> {
                        { "audioConfigId", entry.Key }, { "rowId", evt.Id },
                        { "wwiseEventId", evt.EventID }, { "eventName", evt.EventName }, { "isBlock", evt.IsBlock }
                    };
                }
                var banks = new Dictionary<string, object>();
                foreach (var entry in audio.BankDict) {
                    var bank = entry.Value;
                    if (bank == null) continue;
                    banks[VoiceExportKey(entry.Key)] = new Dictionary<string, object> {
                        { "soundBankId", entry.Key }, { "rowId", bank.Id }, { "bankName", bank.BankName },
                        { "loadKey", bank.LoadKey }, { "playEventId", bank.PlayEventId }, { "stopEventId", bank.StopEventId }
                    };
                }
                // STRVoice 的文本 ID 未证实与 Audio.EventDict 的 ID 一一对应，故独立列出，不猜测台词归属。
                var texts = new Dictionary<string, object>();
                if (textConfig != null) {
                    foreach (var entry in textConfig.LocalDict) {
                        var text = entry.Value;
                        if (text == null) continue;
                        texts[VoiceExportKey(entry.Key)] = new Dictionary<string, object> {
                            { "textId", entry.Key }, { "rowId", text.Id }, { "simplified", text.Simplified },
                            { "traditional", text.Traditional }, { "english", text.English },
                            { "japanese", text.Japanese }, { "korean", text.Korean }
                        };
                    }
                }
                var data = new Dictionary<string, object> {
                    { "schemaVersion", 1 }, { "playbackMethod", "Core.AudioManager.SendEvent(int configId, GameObject attached)" },
                    { "playbackArgument", "audioConfigId (Audio.EventDict key)" },
                    { "voiceTextTableAvailable", textConfig != null },
                    { "heroes", heroes }, { "voiceConfigs", voiceConfigs }, { "audioEvents", events },
                    { "soundBanks", banks }, { "voiceTexts", texts }
                };
                string directory = Path.GetDirectoryName(_rosterStore.FilePath)!;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "hero_voice_data_export.json");
                File.WriteAllText(path, CesiumJson.SerializePretty(data), new UTF8Encoding(false));
                _heroVoiceDataExported = true;
                SdkLog.Info("StarCompanion", "角色语音数据已导出：" + path + "；角色=" + heroes.Count +
                    "，语音配置=" + voiceConfigs.Count + "，音频事件=" + events.Count + "，文本=" + texts.Count);
            } catch (Exception ex) {
                _heroVoiceDataExported = true;
                SdkLog.Warn("StarCompanion", "角色语音数据导出失败（关闭并重新开启配置可重试）：" + ex.Message);
            }
        }

        private static string VoiceExportKey(int id) => id.ToString(CultureInfo.InvariantCulture);
    }
}
