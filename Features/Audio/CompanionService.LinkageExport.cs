#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using Tools;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private bool _heroLinkageExported;
        private float _nextHeroLinkageExport;

        private void TryExportHeroLinkage() {
            if (_config == null || !_config.GetBool("companion.exportHeroLinkage", false)) {
                _heroLinkageExported = false;
                return;
            }
            if (_heroLinkageExported || _home == null || _rosterStore == null ||
                Realtime() < _nextHeroLinkageExport) return;
            _nextHeroLinkageExport = Realtime() + 2f;
            try {
                var relations = new Dictionary<string, object>();
                int voiceCount = 0;
                foreach (var hero in AvailableHeroes()) {
                    var partners = new Dictionary<string, object>();
                    foreach (var skin in AvailableSkins(hero)) {
                        var voice = skin.Voice.GetVoiceConfigure();
                        if (voice == null || voice.ShowVoice == null) continue;
                        voiceCount++;
                        voice.ShowVoice.TryGetValue(0, out int ordinary);
                        foreach (var pair in voice.ShowVoice) {
                            if (pair.Key <= 0 || pair.Key == hero.HeroId || pair.Value <= 0 || pair.Value == ordinary) continue;
                            string partner = VoiceExportKey(pair.Key);
                            if (!partners.TryGetValue(partner, out var rawRule)) {
                                rawRule = new Dictionary<string, object> {
                                    { "byVoiceConfigId", new Dictionary<string, object>() }
                                };
                                partners[partner] = rawRule;
                            }
                            var rule = (Dictionary<string, object>)rawRule;
                            var byVoice = (Dictionary<string, object>)rule["byVoiceConfigId"];
                            byVoice[VoiceExportKey(skin.Voice)] = new Dictionary<string, object> {
                                { "audioConfigId", pair.Value }
                            };
                        }
                    }
                    if (partners.Count > 0) relations[VoiceExportKey(hero.HeroId)] = partners;
                }
                if (voiceCount == 0) return; // 游戏配表未就绪，不覆盖已有导出文件。
                string directory = Path.GetDirectoryName(_rosterStore.FilePath)!;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "hero_linkage_export.json");
                var data = new Dictionary<string, object> { { "schemaVersion", 2 }, { "relations", relations } };
                File.WriteAllText(path, CesiumJson.SerializePretty(data), new UTF8Encoding(false));
                _heroLinkageExported = true;
                SdkLog.Info("StarCompanion", "角色联动名单已导出：" + path);
            } catch (Exception ex) {
                _heroLinkageExported = true; // 关闭并重新开启配置可重试，避免重复输出日志。
                SdkLog.Warn("StarCompanion", "角色联动名单导出失败：" + ex.Message);
            }
        }
    }
}
