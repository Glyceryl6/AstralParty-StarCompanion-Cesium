#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using Core;
using UI;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 文件与 config.json 同目录，读取时机是动作请求，不进行逐帧磁盘访问。
        private string? _actionSoundText;
        private Dictionary<string, object> _actionSoundMap = new Dictionary<string, object>(StringComparer.Ordinal);
        private string? _actionSoundError;
        private int _mappedActionEvent, _mappedActionBank;
        private bool _mappedSoundArmed;
        private readonly HashSet<int> _mappedNativeSoundIds = new HashSet<int>();
        private readonly HashSet<string> _invalidSoundRules = new HashSet<string>(StringComparer.Ordinal);

        private string? ActionSoundMapPath() {
            string? configPath = (_rootCompanion ?? this)._config?.Path;
            string? directory = string.IsNullOrEmpty(configPath) ? null : Path.GetDirectoryName(configPath);
            return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, "action_sounds.json");
        }

        private void EnsureActionSoundMap() {
            if (_slotIndex != 0) return;
            try {
                string? path = ActionSoundMapPath();
                if (path == null || File.Exists(path)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "{}\n", new UTF8Encoding(false));
            } catch (Exception ex) { WarnActionSoundMap(ex.Message); }
        }

        private void WarnActionSoundMap(string message) {
            if (_actionSoundError == message) return;
            _actionSoundError = message;
            SdkLog.Warn("StarCompanion", "动作音效映射：" + message);
        }

        private Dictionary<string, object> ReadActionSoundMap() {
            CompanionService root = _rootCompanion ?? this;
            try {
                string? path = root.ActionSoundMapPath();
                if (path == null || !File.Exists(path)) {
                    root._actionSoundText = null;
                    root._actionSoundMap.Clear();
                    return root._actionSoundMap;
                }
                string text = File.ReadAllText(path, Encoding.UTF8);
                if (text == root._actionSoundText) return root._actionSoundMap;
                root._actionSoundText = text;
                if (!CesiumJson.TryDeserialize(text, out object parsed) || !(parsed is Dictionary<string, object> map)) {
                    root.WarnActionSoundMap("JSON 无效，保留上次成功读取的映射");
                    return root._actionSoundMap;
                }
                root._actionSoundMap = map;
                root._actionSoundError = null;
                root._invalidSoundRules.Clear();
            } catch (Exception ex) { root.WarnActionSoundMap(ex.Message); }
            return root._actionSoundMap;
        }

        private static bool TryPositiveId(object? raw, out int id) {
            // CesiumJson 的数字节点为 double；拒绝小数、负数和越界值。
            id = 0;
            if (raw is double n && n >= 0 && n <= int.MaxValue && Math.Floor(n) == n) { id = (int)n; return true; }
            return raw is string text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id >= 0;
        }

        private bool TryReadSoundRule(object rule, out int eventId, out int bankId) {
            eventId = bankId = 0;
            object? eventValue = rule;
            string? eventName = null;
            if (rule is Dictionary<string, object> map) {
                map.TryGetValue("eventId", out eventValue);
                if (map.TryGetValue("eventName", out object name)) eventName = name as string;
                if (map.TryGetValue("bankId", out object bank) && !TryPositiveId(bank, out bankId)) return false;
            }
            if (!TryPositiveId(eventValue, out eventId)) {
                if (eventValue != null && !(eventValue is string)) return false;
                eventName = eventName ?? eventValue as string;
                if (string.IsNullOrWhiteSpace(eventName)) return false;
                // 名称必须唯一对应配表事件，不猜测 Wwise 哈希或 Bank。
                foreach (var pair in StaticConfigure.Audio.EventDict) {
                    if (!string.Equals(pair.Value.EventName, eventName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (eventId != 0 && eventId != pair.Key) return false;
                    eventId = pair.Key;
                }
            }
            if (eventId <= 0 || !StaticConfigure.Audio.EventDict.TryGetValue(eventId, out var entry) || entry.EventID == 0u)
                return false;
            if (bankId != 0 && !StaticConfigure.Audio.BankDict.ContainsKey(bankId)) return false;
            return true;
        }

        private void ResolveMappedActionSound(string originalClip, string actualClip) {
            ClearMappedActionSound();
            if (!CanPlayIndividualVoice()) return;
            try {
                var map = ReadActionSoundMap();
                string? subject = _monster != null ? "Monster" + _monster.Id.ToString(CultureInfo.InvariantCulture) :
                    _hero != null ? "Character" + _hero.HeroId.ToString(CultureInfo.InvariantCulture) : null;
                if (subject == null) return;
                string[] actions = { ActionLocalization.Normalize(originalClip), ActionLocalization.Normalize(actualClip) };
                foreach (string action in actions) {
                    var keys = new List<string>();
                    if (_hero != null && _skin != null)
                        keys.Add(subject + ".Skin" + _skin.ItemID.ToString(CultureInfo.InvariantCulture) + "." + action);
                    keys.Add(subject + "." + action);
                    foreach (string key in keys) {
                        if (!map.TryGetValue(key, out object rule)) continue;
                        if (TryReadSoundRule(rule, out int eventId, out int bankId)) {
                            // 遵循原游戏和谐模式；禁止该映射事件，保留原来的合法播放逻辑。
                            if (!GameSettings.angelMode || !StaticConfigure.Audio.EventDict[eventId].IsBlock) {
                                _mappedActionEvent = eventId; _mappedActionBank = bankId;
                            }
                            return;
                        }
                        CompanionService root = _rootCompanion ?? this;
                        if (root._invalidSoundRules.Add(key))
                            SdkLog.Warn("StarCompanion", "动作音效映射无效：" + key + "（检查 Audio.Event / Audio.Bank 配表）");
                        return; // 配错时保留原动作音效及默认语音，不使用其他角色映射。
                    }
                }
            } catch (Exception ex) { (_rootCompanion ?? this).WarnActionSoundMap(ex.Message); }
        }

        private void ArmMappedActionSound(string clip) {
            _mappedNativeSoundIds.Clear();
            _mappedSoundArmed = _mappedActionEvent > 0;
            if (!_mappedSoundArmed || clip == "Idle") return;
            try {
                var animator = _previewAnimator?.animator;
                if (animator == null || !StaticConfigure.Audio.EventDict.TryGetValue(_mappedActionEvent, out var mapped)) return;
                int hash = CompanionUnityCalls.FindState(animator, clip);
                foreach (CharacterAnimationAudio audio in CompanionUnityCalls.StateAnimationSounds(animator, hash)) {
                    if (audio != null && !audio.Debut && StaticConfigure.Audio.EventDict.TryGetValue(audio.audioEventID, out var native) &&
                        native.EventID == mapped.EventID) _mappedNativeSoundIds.Add(audio.audioEventID);
                }
                SyncAnimationSoundFilter();
            } catch (Exception ex) { WarnActionSoundMap("重复事件检查失败：" + ex.Message); }
        }

        private void ClearMappedActionSound() {
            bool hadHook = _mappedNativeSoundIds.Count > 0;
            _mappedNativeSoundIds.Clear();
            _mappedActionEvent = _mappedActionBank = 0;
            _mappedSoundArmed = false;
            if (hadHook) SyncAnimationSoundFilter();
        }

        // 可选开发导出：只读游戏配表，不扫描音频资源、不播放声音。
        private void ExportActionSoundCatalog() {
            CompanionService root = _rootCompanion ?? this;
            if (root._config?.GetBool("companion.exportActionSoundCatalog", false) != true) return;
            try {
                string? path = root.ActionSoundMapPath();
                if (path == null) return;
                string output = Path.Combine(Path.GetDirectoryName(path)!, "action_sound_catalog.json");
                var events = new Dictionary<string, object>();
                foreach (var pair in StaticConfigure.Audio.EventDict)
                    events[pair.Key.ToString(CultureInfo.InvariantCulture)] = pair.Value.EventName;
                var banks = new Dictionary<string, object>();
                foreach (var pair in StaticConfigure.Audio.BankDict)
                    banks[pair.Key.ToString(CultureInfo.InvariantCulture)] = pair.Value.BankName;
                var catalog = new Dictionary<string, object> { ["events"] = events, ["banks"] = banks };
                string json = CesiumJson.SerializePretty(catalog);
                if (!File.Exists(output) || File.ReadAllText(output, Encoding.UTF8) != json)
                    File.WriteAllText(output, json, new UTF8Encoding(false));
            } catch (Exception ex) { root.WarnActionSoundMap("导出音效目录失败：" + ex.Message); }
        }
    }
}
