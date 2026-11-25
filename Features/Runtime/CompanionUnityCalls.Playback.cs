#nullable enable
using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Playables;

namespace StarCompanion.Features {
    internal static partial class CompanionUnityCalls {
        internal struct MotionState {
            internal int Hash;
            internal bool Looping;
            internal float Progress;
            internal float Length;
            internal float Speed;
            internal bool Matches;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AnimatorStateInfo RawNextState(Animator animator) => animator.GetNextAnimatorStateInfo(0);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool RawInTransition(Animator animator) => animator.IsInTransition(0);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static MotionState RawDescribeState(AnimatorStateInfo state, string name) => new MotionState {
            Hash = state.fullPathHash, Looping = state.loop, Progress = state.normalizedTime,
            Length = state.length, Speed = state.speed * state.speedMultiplier,
            Matches = state.IsName(name) || state.IsName("Base Layer." + name)
        };
        internal static bool TryMotionStates(Animator animator, string name, out MotionState current,
            out MotionState next) {
            current = default; next = default;
            try { current = RawDescribeState(RawStateInfo(animator), name); }
            catch (Exception) { return false; }
            try {
                if (RawInTransition(animator)) next = RawDescribeState(RawNextState(animator), name);
            } catch (Exception) { }
            return current.Hash != 0 || next.Hash != 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AnimatorClipInfo[] RawCurrentClips(Animator animator) => animator.GetCurrentAnimatorClipInfo(0);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AnimatorClipInfo[] RawNextClips(Animator animator) => animator.GetNextAnimatorClipInfo(0);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AnimationClip? RawBestClip(AnimatorClipInfo[] infos) {
            AnimationClip? best = null;
            float weight = -1f;
            foreach (AnimatorClipInfo info in infos) {
                if (info.clip != null && info.weight > weight) { best = info.clip; weight = info.weight; }
            }
            return best;
        }
        internal static AnimationClip? MotionClip(Animator animator, bool next) {
            try { return RawBestClip(next ? RawNextClips(animator) : RawCurrentClips(animator)); }
            catch (Exception) { return null; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool RawClipLoops(AnimationClip clip) => clip.isLooping;
        internal static bool ClipLoops(AnimationClip clip, bool fallback = false) {
            try { return RawClipLoops(clip); } catch (Exception) { return fallback; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float RawAnimatorSpeed(Animator animator) => animator.speed;
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawSetAnimatorSpeed(Animator animator, float speed) => animator.speed = speed;
        internal static bool TryFreezeAnimator(Animator animator, out float oldSpeed) {
            oldSpeed = 1f;
            try { oldSpeed = RawAnimatorSpeed(animator); RawSetAnimatorSpeed(animator, 0f); return true; }
            catch (Exception) { return false; }
        }
        internal static void RestoreAnimatorSpeed(Animator animator, float speed) {
            try { RawSetAnimatorSpeed(animator, speed); } catch (Exception) { }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double RawGraphTime(PlayableGraph graph) => graph.GetRootPlayable(0).GetTime();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawGraphSeek(PlayableGraph graph, double seconds) => graph.GetRootPlayable(0).SetTime(seconds);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawGraphSpeed(PlayableGraph graph, double speed) => graph.GetRootPlayable(0).SetSpeed(speed);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawGraphEvaluate(PlayableGraph graph) => graph.Evaluate(0f);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawGraphStop(PlayableGraph graph) => graph.Stop();
        internal static bool TryGraphTime(PlayableGraph graph, out double seconds) {
            seconds = 0;
            try { seconds = RawGraphTime(graph); return !double.IsNaN(seconds) && !double.IsInfinity(seconds); }
            catch (Exception) { return false; }
        }
        internal static bool SeekGraph(PlayableGraph graph, double seconds) {
            try { RawGraphSeek(graph, seconds); RawGraphEvaluate(graph); return true; }
            catch (Exception) { return false; }
        }
        internal static bool HoldGraph(PlayableGraph graph, double seconds) {
            try {
                RawGraphSeek(graph, seconds);
                RawGraphSpeed(graph, 0);
                RawGraphEvaluate(graph);
                return true;
            } catch (Exception) {
                // Seek/SetSpeed 缺失时至少尝试停止原图继续推进。
                try { RawGraphStop(graph); } catch (Exception) { }
                return false;
            }
        }

        // 资源长度与图的实际播放时间是两个不同概念：慢速、暂停或游戏变速
        // 时，只有图真正到达末尾才算完成。循环动作等语音结束后收完当前轮。
        internal static bool PlaybackComplete(PlayableGraph graph, float length, bool loops,
            float elapsed, bool minimumElapsed, bool voicePending, ref double loopEnd, ref bool held) {
            if (held) return true;
            if (!TryGraphTime(graph, out double time)) time = Math.Max(0f, elapsed);
            double duration = Math.Max(.001, length);
            if (loops) {
                if (voicePending || !minimumElapsed) { loopEnd = -1; return false; }
                if (loopEnd < 0) loopEnd = Math.Max(1, Math.Ceiling(time / duration)) * duration;
                if (time < loopEnd) return false;
                // 循环资源在整周期处会采样到第一帧；取周期最后的有效姿态。
                HoldGraph(graph, Math.Max(0, loopEnd - Math.Min(.001, duration * .01)));
            } else {
                if (time < duration) return false;
                HoldGraph(graph, duration);
            }
            held = true;
            return true;
        }
    }
}
