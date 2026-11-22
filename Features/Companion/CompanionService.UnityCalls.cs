#nullable enable
using System;
using System.Runtime.CompilerServices;
using Core.Unit;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    /// <summary>
    /// 让 IL2CPP/HybridCLR 对 Unity 原生调用的 JIT 检查只发生在禁止内联的方法中。
    /// 每个 Raw 方法只接触一项 Unity API；上层方法只负责捕获错误并安全降级。
    /// 参见 CesiumLoader 的 SDK-UnityInterop 约定。
    /// </summary>
    internal static class CompanionUnityCalls {
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static GameObject RawInstantiate(GameObject source) =>
            UnityEngine.Object.Instantiate(source);

        internal static GameObject? Instantiate(GameObject source) {
            try { return RawInstantiate(source); }
            catch (Exception) { return null; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawDestroy(GameObject obj) => UnityEngine.Object.Destroy(obj);

        internal static void Destroy(GameObject? obj) {
            if (obj == null) return;
            try { RawDestroy(obj); } catch (Exception) { /* 游戏切换场景时实例可能先被销毁。 */ }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static CharacterAnimator? RawGetCharacter(GameObject obj) => obj.GetComponent<CharacterAnimator>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static CharacterAnimator? RawGetCharacterInChildren(GameObject obj) =>
            obj.GetComponentInChildren<CharacterAnimator>();

        internal static CharacterAnimator? Character(GameObject obj) {
            try { return RawGetCharacter(obj) ?? RawGetCharacterInChildren(obj); }
            catch (Exception) { return null; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawSetController(Animator animator, RuntimeAnimatorController controller) =>
            animator.runtimeAnimatorController = controller;

        internal static bool SetController(Animator animator, RuntimeAnimatorController controller) {
            try { RawSetController(animator, controller); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawRebind(Animator animator) => animator.Rebind();

        internal static bool Rebind(Animator animator) {
            try { RawRebind(animator); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AnimatorControllerParameter[] RawParameters(Animator animator) => animator.parameters;

        internal static AnimatorControllerParameter[] Parameters(Animator animator) {
            try { return RawParameters(animator) ?? Array.Empty<AnimatorControllerParameter>(); }
            catch (Exception) { return Array.Empty<AnimatorControllerParameter>(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawSetBool(Animator animator, string name, bool value) => animator.SetBool(name, value);

        internal static bool SetBool(Animator animator, string name, bool value) {
            try { RawSetBool(animator, name, value); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawTrigger(Animator animator, string name) => animator.SetTrigger(name);

        internal static bool Trigger(Animator animator, string name) {
            try { RawTrigger(animator, name); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RawHash(string name) => Animator.StringToHash(name);

        internal static int Hash(string name) {
            try { return RawHash(name); }
            catch (Exception) { return 0; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool RawHasState(Animator animator, int hash) => animator.HasState(0, hash);

        internal static bool HasState(Animator animator, string stateName) {
            int hash = Hash(stateName);
            if (hash == 0) return false;
            try { return RawHasState(animator, hash); }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawPlay(Animator animator, string clipName) => animator.Play(clipName, 0, 0f);

        internal static bool Play(Animator animator, string clipName) {
            try { RawPlay(animator, clipName); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string RawObjectName(UnityEngine.Object obj) => obj.name;

        internal static string Name(UnityEngine.Object obj) {
            try { return RawObjectName(obj) ?? ""; }
            catch (Exception) { return ""; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static RuntimeAnimatorController? RawController(Animator animator) => animator.runtimeAnimatorController;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AnimationClip[] RawClips(RuntimeAnimatorController controller) => controller.animationClips;

        internal static AnimationClip[] Clips(Animator animator) {
            try {
                RuntimeAnimatorController? controller = RawController(animator);
                if (controller == null) return Array.Empty<AnimationClip>();
                return RawClips(controller) ?? Array.Empty<AnimationClip>();
            } catch (Exception) { return Array.Empty<AnimationClip>(); }
        }
    }
}
