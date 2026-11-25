#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private sealed class CompanionAction {
            internal string Clip = "";
            internal string Name = "";
            internal float Duration;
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
                // 显示动画原始名称，避免把 Hit / Hit_01 / Hit_02 全翻成
                // “受伤”导致重复且无法分辨实际资源。
                list.Add(new CompanionAction { Clip = name,
                    Name = name, Duration = duration });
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
