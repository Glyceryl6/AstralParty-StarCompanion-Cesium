#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;

namespace StarCompanion.Features {
    // 名单由开发者在源码中维护，编译后随 DLL 分发，不读写外部 JSON。
    internal static class RefereeVoiceLists {
        internal sealed class Entry {
            internal readonly int Id;
            internal readonly string Description;

            internal Entry(int id, string description) {
                Id = id;
                Description = description;
            }
        }

        private static Dictionary<string, List<Entry>>? _lists;
        private static readonly HashSet<string> Warnings = new HashSet<string>(StringComparer.Ordinal);

        internal static string ActionKey(string name) {
            string key = ActionLocalization.Normalize(name);
            // 配表也可能使用全小写、不带分隔符的旧名称。
            switch (key.Replace("_", "")) {
                case "commentarynormal": return "commentary_normal";
                case "commentaryhappy": return "commentary_happy";
                case "commentaryangry": return "commentary_angry";
                case "commentarysad": return "commentary_sad";
                case "showyellow": return "show_yellow";
                case "showred": return "show_red";
                case "dead":
                case "death": return "die";
                default: return key;
            }
        }

        // null / 未配置 = 配表候选；[] = 明确不主动播放名单语音；其他为经维护的白名单。
        internal static IReadOnlyList<Entry>? Read(string action) {
            if (_lists == null) _lists = Parse(CompiledRefereeVoices.Json);
            return _lists.TryGetValue(ActionKey(action), out var entries) ? entries : null;
        }

        internal static IEnumerable<int> ConfigIds() {
            if (_lists == null) _lists = Parse(CompiledRefereeVoices.Json);
            foreach (var list in _lists.Values) {
                foreach (Entry entry in list) {
                    yield return entry.Id;
                }
            }
        }

        private static Dictionary<string, List<Entry>> Parse(string json) {
            var result = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
            try {
                if (!CesiumJson.TryDeserialize(json, out object parsed) ||
                    !(parsed is Dictionary<string, object> source)) {
                    Warn("内嵌裁判语音名单无效，使用配表候选。");
                    return result;
                }
                foreach (var pair in source) {
                    if (pair.Value == null) continue;
                    string action = ActionKey(pair.Key);
                    if (!(pair.Value is List<object> raw)) {
                        Warn("内嵌裁判语音名单格式错误：" + action);
                        continue;
                    }
                    if (result.ContainsKey(action)) {
                        Warn("内嵌裁判语音名单存在重复动作：" + action);
                        continue;
                    }
                    var entries = new List<Entry>();
                    var seen = new HashSet<int>();
                    bool invalid = false;
                    foreach (object value in raw) {
                        if (!(value is Dictionary<string, object> item) ||
                            !item.TryGetValue("id", out object id) || !(id is double n) ||
                            n < 1 || n > int.MaxValue || n != Math.Floor(n)) {
                            invalid = true;
                            continue;
                        }
                        int configId = (int)n;
                        string note = item.TryGetValue("description", out object description) && description is string text
                            ? text : "";
                        if (seen.Add(configId)) entries.Add(new Entry(configId, note));
                    }
                    if (invalid) Warn("内嵌裁判语音名单含无效条目：" + action);
                    // 非空但全无效的条目不要误当作人工设置的空名单。
                    if (raw.Count == 0 || entries.Count > 0) result.Add(action, entries);
                }
            } catch (Exception ex) {
                Warn("解析内嵌裁判语音名单失败：" + ex.Message);
            }
            return result;
        }

        // 仅供开发者从日志复制到源码清单；不在玩家的本地数据目录生成文件。
        internal static string FormatCandidates(string action, List<int> ids) {
            var entries = new List<object>();
            foreach (int id in ids) {
                entries.Add(new Dictionary<string, object> { { "id", id } });
            }
            return CesiumJson.SerializePretty(new Dictionary<string, object> { { ActionKey(action), entries } });
        }

        private static void Warn(string message) {
            if (Warnings.Add(message)) SdkLog.Warn("StarCompanion", message);
        }
    }
}
