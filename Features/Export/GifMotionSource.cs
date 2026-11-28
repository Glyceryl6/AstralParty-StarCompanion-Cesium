#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace StarCompanion.Features {
    // 预览和离屏导出共用同一个动作来源；没有独立 Clip 的动作保留原版控制器状态，
    // 不再从混合状态中任意挑一张主片段来代替完整的实际姿态。
    internal sealed class GifMotionSource {
        internal readonly AnimationClip? Clip;
        internal bool PreferDirectSample;
        internal readonly float Duration;
        private readonly RuntimeAnimatorController? _controller;
        private readonly Layer[] _layers;
        private readonly Parameter[] _parameters;

        private struct Layer {
            internal int Index, Hash;
            internal float Start, Length, Speed, Weight;
            internal bool Loop;
        }
        private struct Parameter {
            internal string Name;
            internal AnimatorControllerParameterType Type;
            internal float Float;
            internal int Int;
            internal bool Bool;
        }

        private GifMotionSource(AnimationClip? clip, float duration, RuntimeAnimatorController? controller,
            Layer[] layers, Parameter[] parameters) {
            Clip = clip; Duration = duration; _controller = controller; _layers = layers; _parameters = parameters;
        }

        internal static GifMotionSource FromClip(AnimationClip clip, float fallback) =>
            new GifMotionSource(clip, ValidDuration(CompanionIdlePortraitRenderer.GifClipLength(clip), fallback),
                null, Array.Empty<Layer>(), Array.Empty<Parameter>());

        private static float ValidDuration(float duration, float fallback) {
            // 静态/无时长的有效动作使用短周期，不因缺少片段长度拒绝导出。
            if (!(duration > 0f) || float.IsInfinity(duration))
                duration = fallback > 0f && !float.IsInfinity(fallback) ? fallback : 1f;
            if (duration > 120f) throw new ArgumentException("动画超过120秒的安全导出限制");
            return duration;
        }

        internal static GifMotionSource? FromController(Animator animator, CompanionUnityCalls.MotionState primary,
            float fallback) {
            if (primary.Hash == 0) return null;
            try {
                RuntimeAnimatorController? controller = RawController(animator);
                if (controller == null) return null;
                float speed = Math.Abs(primary.Speed);
                float duration = ValidDuration(speed > .0001f ? primary.Length / speed : primary.Length, fallback);
                float phase = speed <= .0001f ? primary.Progress : primary.Speed < 0f ? .999999f : 0f;
                var layers = new List<Layer> { new Layer { Index = 0, Hash = primary.Hash,
                    Start = phase, Length = duration, Speed = speed <= .0001f ? 0f : Math.Sign(primary.Speed), Weight = 1f, Loop = primary.Looping } };
                // 额外层保留当前状态和混合权重；单个额外层接口不可用不阻止基础层导出。
                int count = 1;
                try { count = RawLayerCount(animator); } catch (Exception) { }
                for (int i = 1; i < count; i++) {
                    try {
                        Layer layer = RawReadLayer(animator, i);
                        if (layer.Hash != 0) layers.Add(layer);
                    } catch (Exception) { }
                }
                var parameters = new List<Parameter>();
                foreach (AnimatorControllerParameter param in CompanionUnityCalls.Parameters(animator)) {
                    try {
                        var value = new Parameter { Name = param.name, Type = param.type };
                        switch (param.type) {
                            case AnimatorControllerParameterType.Bool: value.Bool = RawGetBool(animator, param.name); break;
                            case AnimatorControllerParameterType.Float: value.Float = RawGetFloat(animator, param.name); break;
                            case AnimatorControllerParameterType.Int: value.Int = RawGetInteger(animator, param.name); break;
                            default: continue; // Trigger 已用于进入当前状态，不重复触发。
                        }
                        parameters.Add(value);
                    } catch (Exception) { }
                }
                return new GifMotionSource(null, duration, controller, layers.ToArray(), parameters.ToArray());
            } catch (Exception) { return null; }
        }

        internal bool IsController => _controller != null;
        internal bool PrepareController(Animator animator, bool bind) {
            if (_controller == null) return false;
            if (bind && !CompanionUnityCalls.SetController(animator, _controller)) return false;
            if (bind) CompanionUnityCalls.Rebind(animator);
            if (!CompanionUnityCalls.TryFreezeAnimator(animator,out _)) return false;
            foreach (Parameter value in _parameters) {
                try {
                    switch (value.Type) {
                        case AnimatorControllerParameterType.Bool: CompanionUnityCalls.SetBool(animator, value.Name, value.Bool); break;
                        case AnimatorControllerParameterType.Float: RawSetFloat(animator, value.Name, value.Float); break;
                        case AnimatorControllerParameterType.Int: RawSetInteger(animator, value.Name, value.Int); break;
                    }
                } catch (Exception) { }
            }
            foreach (Layer layer in _layers) if (layer.Index != 0) {
                try { RawSetLayerWeight(animator, layer.Index, layer.Weight); } catch (Exception) { }
            }
            return SampleController(animator, 0);
        }

        internal bool SampleController(Animator animator, double seconds) {
            if (_controller == null || _layers.Length == 0) return false;
            try {
                CompanionUnityCalls.RestoreAnimatorSpeed(animator, 0f);
                foreach (Layer layer in _layers) {
                    double phase = layer.Start + (layer.Length > .0001f ? seconds * layer.Speed / layer.Length : 0d);
                    if (double.IsNaN(phase)||double.IsInfinity(phase)) phase=0d;
                    if (layer.Loop) phase -= Math.Floor(phase);
                    else phase = Math.Max(0d, Math.Min(.999999d, phase));
                    try { RawPlayLayer(animator, layer.Hash, layer.Index, (float)phase); }
                    catch (Exception) { if (layer.Index == 0) return false; }
                }
                RawEvaluate(animator);
                return true;
            } catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)] private static RuntimeAnimatorController? RawController(Animator animator) => animator.runtimeAnimatorController;
        [MethodImpl(MethodImplOptions.NoInlining)] private static int RawLayerCount(Animator animator) => animator.layerCount;
        [MethodImpl(MethodImplOptions.NoInlining)] private static Layer RawReadLayer(Animator animator, int i) {
            var state = animator.GetCurrentAnimatorStateInfo(i);
            return new Layer { Index = i, Hash = state.fullPathHash, Start = state.normalizedTime,
                Length = state.length, Speed = state.speed * state.speedMultiplier, Weight = animator.GetLayerWeight(i), Loop = state.loop };
        }
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RawGetBool(Animator animator, string name) => animator.GetBool(name);
        [MethodImpl(MethodImplOptions.NoInlining)] private static float RawGetFloat(Animator animator, string name) => animator.GetFloat(name);
        [MethodImpl(MethodImplOptions.NoInlining)] private static int RawGetInteger(Animator animator, string name) => animator.GetInteger(name);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetFloat(Animator animator, string name, float value) => animator.SetFloat(name, value);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetInteger(Animator animator, string name, int value) => animator.SetInteger(name, value);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawSetLayerWeight(Animator animator, int layer, float weight) => animator.SetLayerWeight(layer, weight);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawPlayLayer(Animator animator, int hash, int layer, float normalized) => animator.Play(hash, layer, normalized);
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RawEvaluate(Animator animator) => animator.Update(0f);
    }
}
