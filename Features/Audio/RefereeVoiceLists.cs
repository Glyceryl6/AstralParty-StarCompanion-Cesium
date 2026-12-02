#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features {
    // 动作只维护原版 EventName，配置 ID 由游戏配表解析。
    internal static class RefereeVoiceLists {
        private static Dictionary<string, List<string>>? _lists;
        private static readonly HashSet<string> Warnings = new HashSet<string>(StringComparer.Ordinal);

        internal const string DeathEventName = "Voice_1061_selfBeenKo";
        private static readonly string[] DeathVoice = { DeathEventName };

        private static bool IsDeathAction(string action) =>
            action == "Die" || action == "Dead" || action == "Death";

        internal static bool UsesOriginalCandidates(string action) =>
            action == "ShowRed" || action == "ShowYellow";

        internal static bool IsFixedAction(string action) =>
            IsDeathAction(action) || UsesOriginalCandidates(action);

        // 名单使用原始动作名，不再从本地化键推导。
        // null / 未配置 = 配表候选；[] = 不主动播放名单语音。
        internal static IReadOnlyList<string>? Read(string action) {
            if (IsDeathAction(action)) return DeathVoice;
            if (UsesOriginalCandidates(action)) return null;
            if (_lists == null) _lists = Parse(CompiledRefereeVoices.Json);
            return _lists.TryGetValue(action, out var entries) ? entries : null;
        }

        internal static bool TryResolveConfigId(string eventName, out int configId) {
            configId = 0;
            var events = StaticConfigure.Audio?.EventDict;
            if (events == null) return false;
            foreach (var pair in events) {
                var audio = pair.Value;
                if (audio == null || !string.Equals(audio.EventName, eventName, StringComparison.Ordinal)) continue;
                if (pair.Key <= 0 || audio.Id != pair.Key || audio.EventID == 0u || configId != 0) {
                    configId = 0;
                    return false;
                }
                configId = pair.Key;
            }
            return configId > 0;
        }

        internal static IEnumerable<int> ConfigIds() {
            if (_lists == null) _lists = Parse(CompiledRefereeVoices.Json);
            var seen = new HashSet<int>();
            if (TryResolveConfigId(DeathEventName, out int deathId) && seen.Add(deathId)) yield return deathId;
            foreach (var list in _lists.Values) {
                foreach (string eventName in list) {
                    if (TryResolveConfigId(eventName, out int id)) {
                        if (seen.Add(id)) yield return id;
                    } else {
                        Warn("裁判名单事件不存在或不唯一：" + eventName);
                    }
                }
            }
        }

        private static Dictionary<string, List<string>> Parse(string json) {
            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            try {
                if (!CesiumJson.TryDeserialize(json, out object parsed) ||
                    !(parsed is Dictionary<string, object> source)) {
                    Warn("内嵌裁判语音名单无效，使用配表候选。");
                    return result;
                }
                foreach (var pair in source) {
                    string action = pair.Key;
                    if (IsFixedAction(action) || pair.Value == null) continue;
                    if (!(pair.Value is List<object> raw) || result.ContainsKey(action)) {
                        Warn("内嵌裁判语音名单格式错误或动作重复：" + action);
                        continue;
                    }
                    var entries = new List<string>();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (object value in raw) {
                        string? eventName = value as string;
                        // 兼容尚未迁移的旧版 { id, description }，不再需要维护说明字段。
                        if (value is Dictionary<string, object> old && old.TryGetValue("id", out object id) &&
                            id is double n && n >= 1 && n <= int.MaxValue && n == Math.Floor(n) &&
                            StaticConfigure.Audio.EventDict.TryGetValue((int)n, out var audio) && audio != null) {
                            eventName = audio.EventName;
                        }
                        if (string.IsNullOrWhiteSpace(eventName)) {
                            Warn("内嵌裁判语音名单含无效事件：" + action);
                            continue;
                        }
                        if (seen.Add(eventName!)) entries.Add(eventName!);
                    }
                    // 明确设置的名单不能因无效事件而扩大到其他自动候选。
                    result.Add(action, entries);
                }
            } catch (Exception ex) {
                Warn("解析内嵌裁判语音名单失败：" + ex.Message);
            }
            return result;
        }

        internal static List<object> CandidateNames(List<int> ids) {
            var names = new List<object>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (int id in ids) {
                if (StaticConfigure.Audio.EventDict.TryGetValue(id, out var audio) && audio != null &&
                    !string.IsNullOrWhiteSpace(audio.EventName) && seen.Add(audio.EventName)) {
                    names.Add(audio.EventName);
                }
            }
            return names;
        }

        internal static string FormatCandidates(string action, List<int> ids) {
            return CesiumJson.SerializePretty(new Dictionary<string, object> { { action, CandidateNames(ids) } });
        }

        private static void Warn(string message) {
            if (Warnings.Add(message)) SdkLog.Warn("StarCompanion", message);
        }
    }
}
