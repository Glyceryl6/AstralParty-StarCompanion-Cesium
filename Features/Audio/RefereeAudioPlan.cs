#nullable enable
using System;
using System.Collections.Generic;

namespace StarCompanion.Features {
    // 语音按 Wwise 事件去重；技能音效独立保留。候选来源仅供诊断，不参与随机权重。
    internal sealed class RefereeAudioPlan {
        internal readonly struct Cue {
            internal readonly int ConfigId;
            internal readonly uint EventId;
            internal readonly float Delay;
            internal readonly bool Voice;
            internal readonly string Source;

            internal Cue(int configId, uint eventId, float delay, bool voice, string source) {
                ConfigId = configId;
                EventId = eventId;
                Delay = Math.Max(0f, delay);
                Voice = voice;
                Source = source;
            }
        }

        private readonly Dictionary<uint, Cue> _voices = new Dictionary<uint, Cue>();
        private readonly Dictionary<uint, Cue> _effects = new Dictionary<uint, Cue>();
        private readonly List<Cue> _discovered = new List<Cue>();

        internal IReadOnlyList<Cue> Discovered => _discovered;

        internal List<int> DefaultVoiceIds() {
            var ids = new List<int>();
            foreach (Cue cue in _voices.Values) ids.Add(cue.ConfigId);
            ids.Sort();
            return ids;
        }

        internal void Add(int configId, uint eventId, float delay, bool voice, string source) {
            if (configId <= 0 || eventId == 0u || float.IsNaN(delay) || float.IsInfinity(delay) || delay > 120f) return;
            var cue = new Cue(configId, eventId, delay, voice, source);
            _discovered.Add(cue);
            if (voice) {
                _effects.Remove(eventId);
                AddEarliest(_voices, cue);
            } else if (!_voices.ContainsKey(eventId)) {
                AddEarliest(_effects, cue);
            }
        }

        internal float GetDelay(uint eventId) {
            if (_voices.TryGetValue(eventId, out Cue voice)) return voice.Delay;
            if (_effects.TryGetValue(eventId, out Cue effect)) return effect.Delay;
            return 0f;
        }

        private static void AddEarliest(Dictionary<uint, Cue> target, Cue cue) {
            if (!target.TryGetValue(cue.EventId, out Cue previous) || cue.Delay < previous.Delay) {
                target[cue.EventId] = cue;
            }
        }

        // null = 使用原版配表候选；空名单 = 明确不播放该动作的语音，技能音效照常。
        internal List<Cue> Select(Random random, IReadOnlyList<Cue>? voiceList,
            out HashSet<uint> replacedEvents, out int voiceCount) {
            var voices = new Dictionary<uint, Cue>();
            if (voiceList == null) {
                foreach (var pair in _voices) voices.Add(pair.Key, pair.Value);
            } else {
                foreach (Cue cue in voiceList) AddEarliest(voices, cue);
            }
            // 即使候选被名单排除，也屏蔽对应的原生重复台词，不能让其绕过名单。
            replacedEvents = new HashSet<uint>(_voices.Keys);
            replacedEvents.UnionWith(voices.Keys);
            var result = new List<Cue>();
            foreach (Cue cue in _effects.Values) {
                replacedEvents.Add(cue.EventId);
                if (!voices.ContainsKey(cue.EventId)) result.Add(cue);
            }
            voiceCount = voices.Count;
            if (voiceCount > 0) {
                var candidates = new List<Cue>(voices.Values);
                result.Add(candidates[random.Next(candidates.Count)]);
            }
            result.Sort((a, b) => a.Delay.CompareTo(b.Delay));
            return result;
        }
    }
}
