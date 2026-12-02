#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features {
    // 有向关系：说话者 HeroId -> 可匹配的对象 HeroId。具体语音仍由当前皮肤的 ShowVoice 决定。
    // 未列出的角色从游戏配置补全；显式空列表表示禁止该说话者的联动。
    internal static class HeroLinkageCatalog {
        private static Dictionary<int, HashSet<int>>? _overrides;
        internal static bool Allows(int speakerId, int partnerId) {
            if (speakerId <= 0 || partnerId <= 0 || speakerId == partnerId) return false;
            if (_overrides == null) _overrides = Parse();
            return !_overrides.TryGetValue(speakerId, out var partners) || partners.Contains(partnerId);
        }

        private static Dictionary<int, HashSet<int>> Parse() {
            var result = new Dictionary<int, HashSet<int>>();
            try {
                if (!CesiumJson.TryDeserialize(CompiledHeroLinkage.Json, out object parsed) ||
                    !(parsed is Dictionary<string, object> root) || !root.TryGetValue("relations", out var raw) ||
                    !(raw is Dictionary<string, object> relations)) throw new FormatException("relations 格式错误");
                foreach (var pair in relations) {
                    if (!int.TryParse(pair.Key, NumberStyles.None, CultureInfo.InvariantCulture, out int speaker) || speaker <= 0 ||
                        !(pair.Value is List<object> values)) continue;
                    var partners = new HashSet<int>();
                    foreach (var value in values) {
                        if (value is double number && number > 0 && number <= int.MaxValue && number == Math.Floor(number) &&
                            (int)number != speaker) partners.Add((int)number);
                    }
                    result[speaker] = partners;
                }
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "角色联动名单读取失败，使用游戏配表：" + ex.Message);
            }
            return result;
        }
    }
}
