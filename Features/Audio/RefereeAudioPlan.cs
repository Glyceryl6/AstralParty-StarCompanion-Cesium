#nullable enable
using System;
using System.Collections.Generic;

namespace StarCompanion.Features {
    // 一个 Wwise 事件可能在 Audio.Event 中拥有多个 ID；按实际事件去重。
    internal sealed class RefereeAudioPlan {
        internal readonly struct Cue {
            internal readonly int ConfigId;
            internal readonly uint EventId;
            internal readonly float Delay;
            internal readonly bool Voice;

            internal Cue(int configId, uint eventId, float delay, bool voice) {
                ConfigId = configId;
                EventId = eventId;
                Delay = Math.Max(0f, delay);
                Voice = voice;
            }
        }

        private readonly Dictionary<uint, Cue> _voices = new Dictionary<uint, Cue>();
        private readonly Dictionary<uint, Cue> _effects = new Dictionary<uint, Cue>();

        internal int VoiceCount => _voices.Count;

        internal void Add(int configId, uint eventId, float delay, bool voice) {
            if (configId <= 0 || eventId == 0u || float.IsNaN(delay) || float.IsInfinity(delay) || delay > 120f) return;
            var cue = new Cue(configId, eventId, delay, voice);
            if (voice) {
                _effects.Remove(eventId);
                AddEarliest(_voices, cue);
            } else if (!_voices.ContainsKey(eventId)) {
                AddEarliest(_effects, cue);
            }
        }

        private static void AddEarliest(Dictionary<uint, Cue> target, Cue cue) {
            if (!target.TryGetValue(cue.EventId, out Cue previous) || cue.Delay < previous.Delay) {
                target[cue.EventId] = cue;
            }
        }

        internal List<Cue> Select(Random random, out HashSet<uint> replacedEvents) {
            var result = new List<Cue>(_effects.Values);
            replacedEvents = new HashSet<uint>(_effects.Keys);
            if (_voices.Count > 0) {
                var candidates = new List<Cue>(_voices.Values);
                result.Add(candidates[random.Next(candidates.Count)]);
                // 原生状态如也绑定了其他候选语音，不让它们与选中的一句同时播放。
                replacedEvents.UnionWith(_voices.Keys);
            }
            result.Sort((a, b) => a.Delay.CompareTo(b.Delay));
            return result;
        }
    }
}
