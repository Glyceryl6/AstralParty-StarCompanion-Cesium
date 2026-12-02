#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.Configuration;
using Core;

namespace StarCompanion.Features {
    /// <summary>只翻译 UI 显示名称；原动画片段、状态、语音事件均保持原始名称。</summary>
    internal static class ActionLocalization {
        private const string Prefix = "animation.star_companion.";
        private const string LegacyPrefix = "animation.starcompanion.";
        private static string? _lastLocale;
        private static bool _exportWarning;

        private static string Locale() {
            LanguageType language = GameSettings.languageType;
            if (language == LanguageType.None) language = GameSettings.GetLanguagesType();
            string locale = language switch {
                LanguageType.TraditionalChinese => "zh_tw",
                LanguageType.English => "en_us",
                LanguageType.Japanese => "ja_jp",
                LanguageType.Korean => "ko_kr",
                _ => "zh_cn"
            };
            if (_lastLocale != locale) {
                _lastLocale = locale;
                SdkLog.Info("StarCompanion", "动作本地化：" + locale +
                    (locale == "en_us" ? "（使用原始名称）" : "（DLL 编译内嵌翻译，Idle=" +
                        (CompiledActionLanguages.Find(locale, Prefix + "idle") ?? "缺失") + "）"));
            }
            return locale;
        }

        // CamelCase、缩写、数字和原有分隔符统一成 snake_case；连续分隔符只生成一个下划线。
        internal static string Normalize(string name) {
            var result = new StringBuilder(name.Length + 8);
            bool separator = false;
            for (int i = 0; i < name.Length; i++) {
                char c = name[i];
                if (!char.IsLetterOrDigit(c)) { separator = result.Length > 0; continue; }
                if (result.Length > 0 && i > 0) {
                    char prev = name[i - 1];
                    bool boundary = char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev) ||
                        (char.IsUpper(prev) && i + 1 < name.Length && char.IsLower(name[i + 1]))) ||
                        (char.IsDigit(c) && char.IsLetter(prev));
                    if (separator || boundary) result.Append('_');
                }
                result.Append(char.ToLowerInvariant(c));
                separator = false;
            }
            return result.Length > 0 ? result.ToString() : "unnamed";
        }

        private static bool Find(string locale, string[] keys, out string key, out string value) {
            foreach (string candidate in keys) {
                string? translation = CompiledActionLanguages.Find(locale, candidate);
                // 兼容尚未迁移的自定义翻译；新键始终优先。
                if (string.IsNullOrWhiteSpace(translation) && candidate.StartsWith(Prefix, StringComparison.Ordinal)) {
                    translation = CompiledActionLanguages.Find(locale, LegacyPrefix + candidate.Substring(Prefix.Length));
                }
                if (!string.IsNullOrWhiteSpace(translation)) {
                    key = candidate;
                    value = translation!;
                    return true;
                }
            }
            key = "";
            value = "";
            return false;
        }

        internal static string Resolve(string clip, int characterId, int monsterId, int skinId,
            out string key, out bool missing) {
            string suffix = Normalize(clip);
            string generic = Prefix + suffix;
            string? subject = monsterId > 0 ? Prefix + "Monster" + monsterId.ToString(CultureInfo.InvariantCulture) :
                characterId > 0 ? Prefix + "Character" + characterId.ToString(CultureInfo.InvariantCulture) : null;
            string? character = subject == null ? null : subject + "." + suffix;
            // 默认外观的 Skin0 也是可用的专属覆盖键；怪物通常没有皮肤。
            string? skin = subject != null && (monsterId <= 0 || skinId > 0) ?
                subject + ".Skin" + skinId.ToString(CultureInfo.InvariantCulture) + "." + suffix : null;
            var keys = new List<string>(3);
            if (skin != null) keys.Add(skin);
            if (character != null) keys.Add(character);
            keys.Add(generic);
            string[] candidates = keys.ToArray();
            string locale = Locale();
            if (locale != "en_us" && Find(locale, candidates, out key, out string translated)) {
                missing = false;
                return translated;
            }
            key = skin ?? character ?? generic;
            missing = locale != "en_us";
            return clip;
        }

        // 裁判现有台词为中文。台词本身不跟随 UI 语言切换，不编造缺失的翻译。
        internal static string ResolveRefereeVoice(string key, string legacyKey) {
            string? text = CompiledActionLanguages.Find("zh_cn", key);
            if (string.IsNullOrWhiteSpace(text)) {
                text = CompiledActionLanguages.Find("zh_cn", legacyKey);
            }
            return string.IsNullOrWhiteSpace(text)
                ? CompiledActionLanguages.Find("zh_cn", "voice.star_companion.pending_text") ?? "台词待补充"
                : text!;
        }

        // 仅开发者主动开启时导出模板，运行时不读取此文件，也不覆盖维护者已经填好的翻译。
        internal static void ExportMissing(string? rosterPath, Dictionary<string, string> missing) {
            if (Locale() == "en_us" || string.IsNullOrEmpty(rosterPath) || missing.Count == 0) return;
            try {
                string? root = Path.GetDirectoryName(rosterPath);
                if (string.IsNullOrEmpty(root)) return;
                string dir = Path.Combine(root, "ActionLocalization");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "missing_" + Locale() + ".json");
                var entries = new Dictionary<string, object>(StringComparer.Ordinal);
                bool changed = !File.Exists(path);
                if (File.Exists(path)) {
                    if (!CesiumJson.TryDeserialize(File.ReadAllText(path, Encoding.UTF8), out object parsed) ||
                        !(parsed is Dictionary<string, object> existing))
                        throw new FormatException("待翻译 JSON 损坏，保留原文件");
                    foreach (var pair in existing) {
                        if (!pair.Key.StartsWith(LegacyPrefix, StringComparison.Ordinal)) entries[pair.Key] = pair.Value;
                    }
                    foreach (var pair in existing) {
                        if (!pair.Key.StartsWith(LegacyPrefix, StringComparison.Ordinal)) continue;
                        string key = Prefix + pair.Key.Substring(LegacyPrefix.Length);
                        if (!entries.ContainsKey(key)) entries[key] = pair.Value;
                        changed = true;
                    }
                }
                // 迁移旧导出文件中已经填写的条目，不覆盖已有 JSON 翻译。
                string legacy = Path.Combine(dir, "missing_" + Locale() + ".lang");
                if (File.Exists(legacy)) {
                    foreach (string line in File.ReadAllText(legacy, Encoding.UTF8).Split('\n')) {
                        int split = line.IndexOf('=');
                        if (split <= 0 || line.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                        string k = line.Substring(0, split).Trim();
                        if (k.StartsWith(LegacyPrefix, StringComparison.Ordinal)) k = Prefix + k.Substring(LegacyPrefix.Length);
                        if (k.StartsWith(Prefix, StringComparison.Ordinal) && !entries.ContainsKey(k)) {
                            entries[k] = line.Substring(split + 1).TrimEnd('\r');
                            changed = true;
                        }
                    }
                }
                var sorted = new List<string>(missing.Keys);
                sorted.Sort(StringComparer.Ordinal);
                foreach (string k in sorted) {
                    if (entries.ContainsKey(k)) continue;
                    entries[k] = missing[k]; changed = true;
                }
                if (changed) File.WriteAllText(path, CesiumJson.SerializePretty(entries), new UTF8Encoding(false));
            } catch (Exception ex) {
                if (!_exportWarning) {
                    _exportWarning = true;
                    SdkLog.Warn("StarCompanion", "导出待翻译动作失败：" + ex.Message);
                }
            }
        }
    }
}
