#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private sealed class CompanionAction {
            internal string Clip = "";
            internal string Name = "";
            internal string TranslationKey = "";
            internal bool TranslationMissing;
            internal float Duration;
        }

        // v0.1.16 的中文动作名只用于显示，播放仍使用真实 Clip 名称。
        // Fight* 是对局使用的另一组动作，与同名的普通动作区分显示。
        private static string LegacyActionTitle(string clipName) {
            if (clipName.StartsWith("Fight", StringComparison.OrdinalIgnoreCase)) {
                string suffix = clipName.Substring(5).TrimStart('_', '-');
                if (suffix.Length == 0) return "战斗动作（Fight）";
                return "战斗·" + LocalizedActionTitle(suffix);
            }
            return LocalizedActionTitle(clipName);
        }

        private static string LocalizedActionTitle(string clipName) {
            return clipName switch {
                "Idle" => "待机",
                "Show" => "入场",
                "Walk" => "走路",
                "Walk-Back" => "后退",
                "Hit" => "受伤",
                "Hit_01" => "受伤 01",
                "Hit_02" => "受伤 02",
                "Attack" => "攻击",
                "Dodge" => "闪避",
                "Die" => "死亡",
                "Dead" => "死亡（Dead）",
                "Death" => "死亡（Death）",
                "Talent" => "使用技能",
                "Talenting" => "使用技能（持续）",
                "Cheer" => "欢呼",
                "Eat" => "进食",
                "Cry" => "失落（Cry）",
                "Lose" => "失落（Lose）",
                "Hospitalized" => "住院",
                "Sleep" => "睡眠",
                "Electricshock" => "触电",
                _ => clipName
            };
        }

        private List<CompanionAction> AvailableActions() {
            var list = new List<CompanionAction>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Animator? animator = _previewAnimator?.animator;
            if (animator == null || _activeRoleAsset == null) return list;
            var clips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
            foreach (AnimationClip clip in CompanionUnityCalls.Clips(animator)) {
                if (clip != null && !string.IsNullOrEmpty(CompanionUnityCalls.Name(clip)))
                    clips[CompanionUnityCalls.Name(clip)] = clip;
            }
            if (_activeRoleAsset.animationClips != null) {
                foreach (AnimationClip clip in _activeRoleAsset.animationClips) {
                    if (clip != null && !string.IsNullOrEmpty(CompanionUnityCalls.Name(clip)))
                        clips[CompanionUnityCalls.Name(clip)] = clip;
                }
            }
            var paramsByName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AnimatorControllerParameter param in CompanionUnityCalls.Parameters(animator)) {
                if (param.type == AnimatorControllerParameterType.Bool ||
                    param.type == AnimatorControllerParameterType.Trigger)
                    paramsByName.Add(param.name);
            }
            bool IsPresent(string name) => paramsByName.Contains(name) || clips.ContainsKey(name) ||
                CompanionUnityCalls.FindState(animator, name) != 0;
            void Add(string name, float defaultDuration = 1.8f, bool force = false) {
                // 睡眠仅从确切的动画片段中识别：某些通用控制器虽含 Sleep
                // 参数，但该角色实际并未配置专属睡眠片段。
                if (name.Equals("Vomit", StringComparison.OrdinalIgnoreCase) ||
                    name.IndexOf("Vomit", StringComparison.OrdinalIgnoreCase) >= 0) return;
                if (name == "Sleep") {
                    bool hasSleepClip = false;
                    foreach (string assetName in clips.Keys) {
                        if (assetName.IndexOf("Sleep", StringComparison.OrdinalIgnoreCase) >= 0) {
                            hasSleepClip = true;
                            break;
                        }
                    }
                    if (!hasSleepClip) return;
                }
                if (!force && !IsPresent(name)) return;
                if (!seen.Add(name)) return;
                float duration = clips.TryGetValue(name, out AnimationClip value) ?
                    Math.Max(0.3f, CompanionUnityCalls.ClipLength(value)) : defaultDuration;
                // 名称恢复为易读的动作名，但不同片段保留区别；
                // UI 的中文名不参与资源查找，真正播放使用原始 Clip。
                string title = ActionLocalization.Resolve(name, _hero?.HeroId ?? 0,
                    _monster?.Id ?? 0, _skin?.ItemID ?? 0, out string key, out bool missing);
                if (missing && title == name && Core.GameSettings.languageType == LanguageType.SimplifiedChinese)
                    title = LegacyActionTitle(name);
                list.Add(new CompanionAction { Clip = name, Name = title,
                    TranslationKey = key, TranslationMissing = missing, Duration = duration });
            }

            // 仅展示控制器、独立动画片段或当前皮肤战斗资源确实提供的动作。
            Add("Idle", 0f);
            Add("Show");
            Add("Walk", 2f);
            string[] known = { "Walk-Back", "Attack", "Dodge", "Hit", "Hit_01", "Hit_02",
                "Die", "Dead", "Talent", "Talenting", "Cheer", "Eat", "Cry", "Lose",
                "Hospitalized", "Sleep", "Electricshock" };
            foreach (string name in known) {
                bool battle = (name == "Attack" || name == "Dodge" || name == "Hit" ||
                    name == "Die") && FindBattleAnimation(name) != null;
                Add(name, 1.8f, battle);
            }
            // 直接片段也可通过独立 PlayableGraph 播放；不把没有实际资源的动作硬塞进列表。
            var extras = new List<string>(clips.Keys);
            extras.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string name in extras) {
                if (name.Length == 0 || name.StartsWith("__", StringComparison.Ordinal)) continue;
                Add(name);
            }
            // 对应角色本身的 Bool/Trigger 动作；排除引擎默认的基础状态控制参数。
            foreach (string name in paramsByName) {
                if (name == "Speed" || name == "Moving" || name == "IsGrounded" ||
                    name.IndexOf("Vomit", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                Add(name);
            }
            // 可选导出只记录实际访问的动作，不扫描或提前加载全部角色资源。
            if (_config?.GetBool("companion.exportMissingActionTranslations", false) == true) {
                var missing = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (CompanionAction action in list)
                    if (action.TranslationMissing) missing[action.TranslationKey] = action.Clip;
                ActionLocalization.ExportMissing((_rootCompanion ?? this)._rosterStore?.FilePath, missing);
            }
            return list;
        }

        private bool TryPlayStandaloneClip(string name) {
            if (_activeRoleAsset == null || _previewAnimator?.animator == null) return false;
            AnimationClip? clip = null;
            foreach (AnimationClip item in CompanionUnityCalls.Clips(_previewAnimator.animator)) {
                if (item != null && string.Equals(CompanionUnityCalls.Name(item), name,
                    StringComparison.OrdinalIgnoreCase)) { clip = item; break; }
            }
            if (clip == null && _activeRoleAsset.animationClips != null) {
                foreach (AnimationClip item in _activeRoleAsset.animationClips) {
                    if (item != null && string.Equals(CompanionUnityCalls.Name(item), name,
                        StringComparison.OrdinalIgnoreCase)) { clip = item; break; }
                }
            }
            if (clip == null) return false;
            return PlayCharacterClip(clip, name);
        }
    }
}
