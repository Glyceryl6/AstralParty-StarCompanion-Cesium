#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using CesiumLoader.SDK.Logging;
using Core;

namespace StarCompanion.Features {
    /// <summary>只翻译 UI 显示名称；原动画片段、状态、语音事件均保持原始名称。</summary>
    internal static class ActionLocalization {
        private const string Prefix = "animation.starcompanion.";
        private const string ResourcePrefix = "StarCompanion.Localization.";
        private static readonly Dictionary<string, Dictionary<string, string>> Languages =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private static bool _resourceWarning, _exportWarning;

        private static string Locale() {
            return GameSettings.languageType switch {
                LanguageType.TraditionalChinese => "zh_tw",
                LanguageType.English => "en_us",
                LanguageType.Japanese => "ja_jp",
                LanguageType.Korean => "ko_kr",
                _ => "zh_cn"
            };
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Stream? OpenResource(string locale) =>
            typeof(ActionLocalization).Assembly.GetManifestResourceStream(ResourcePrefix + locale + ".lang");

        private static Dictionary<string, string> GetLanguage(string locale) {
            if (Languages.TryGetValue(locale, out var existing)) return existing;
            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            try {
                using Stream? stream = OpenResource(locale);
                if (stream == null) throw new InvalidOperationException("找不到内嵌语言资源 " + locale);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? line;
                while ((line = reader.ReadLine()) != null) {
                    string text = line.Trim();
                    if (text.Length == 0 || text[0] == '#') continue;
                    int split = text.IndexOf('=');
                    if (split <= 0) continue;
                    string key = text.Substring(0, split).Trim();
                    string value = text.Substring(split + 1).Trim();
                    if (key.StartsWith(Prefix, StringComparison.Ordinal) && value.Length > 0)
                        entries[key] = value;
                }
            } catch (Exception ex) {
                if (!_resourceWarning) {
                    _resourceWarning = true;
                    SdkLog.Warn("StarCompanion", "动作本地化资源暂不可用，使用原始动作名称：" + ex.Message);
                }
            }
            Languages[locale] = entries;
            return entries;
        }

        private static bool Find(Dictionary<string, string> table, string[] keys, out string key, out string value) {
            foreach (string candidate in keys) {
                if (table.TryGetValue(candidate, out string translation) && translation.Length > 0) {
                    key = candidate;
                    value = translation;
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
            if (Find(GetLanguage(locale), candidates, out key, out string translated)) {
                missing = false;
                return translated;
            }
            if (locale != "en_us" && Find(GetLanguage("en_us"), candidates, out key, out translated)) {
                // 导出目标语言缺少的同一键，而不是另造一条皮肤键。
                missing = true;
                return translated;
            }
            key = skin ?? character ?? generic;
            missing = true;
            return clip;
        }

        // 仅开发者主动开启时导出模板，运行时不读取此文件，也不覆盖维护者已经填好的翻译。
        internal static void ExportMissing(string? rosterPath, Dictionary<string, string> missing) {
            if (string.IsNullOrEmpty(rosterPath) || missing.Count == 0) return;
            try {
                string? root = Path.GetDirectoryName(rosterPath);
                if (string.IsNullOrEmpty(root)) return;
                string dir = Path.Combine(root, "ActionLocalization");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "missing_" + Locale() + ".lang");
                string old = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) :
                    "# Copy reviewed entries into Localization/lang/<locale>.lang and rebuild the DLL.\n";
                var existing = new HashSet<string>(StringComparer.Ordinal);
                foreach (string line in old.Split('\n')) {
                    int split = line.IndexOf('=');
                    if (split > 0 && !line.TrimStart().StartsWith("#", StringComparison.Ordinal))
                        existing.Add(line.Substring(0, split).Trim());
                }
                var output = new StringBuilder();
                if (!old.EndsWith("\n", StringComparison.Ordinal)) output.Append('\n');
                var sorted = new List<string>(missing.Keys);
                sorted.Sort(StringComparer.Ordinal);
                foreach (string key in sorted) {
                    if (!existing.Add(key)) continue;
                    output.Append(key).Append('=').Append(missing[key].Replace('\r', ' ').Replace('\n', ' ')).Append('\n');
                }
                if (output.Length > 0 && output.ToString().Trim().Length > 0)
                    File.WriteAllText(path, old + output.ToString(), new UTF8Encoding(false));
            } catch (Exception ex) {
                if (!_exportWarning) {
                    _exportWarning = true;
                    SdkLog.Warn("StarCompanion", "导出待翻译动作失败：" + ex.Message);
                }
            }
        }
    }
}
