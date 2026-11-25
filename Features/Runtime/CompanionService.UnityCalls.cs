#nullable enable
using System;
using System.Runtime.CompilerServices;
using Core.Unit;
using FairyGUI;
using UnityEngine;
using UnityEngine.Playables;

namespace StarCompanion.Features {
    /// <summary>
    /// 让 IL2CPP/HybridCLR 对 Unity 原生调用的 JIT 检查只发生在禁止内联的方法中。
    /// 每个 Raw 方法只接触一项 Unity API；上层方法只负责捕获错误并安全降级。
    /// 参见 CesiumLoader 的 SDK-UnityInterop 约定。
    /// </summary>
    internal static class CompanionUnityCalls {
        // 取动画待机帧的静态精灵，不对贴图做 ReadPixels，也不假设贴图可读。
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Sprite? RawSampleIdleSprite(GameObject objectCopy, AnimationClip clip) {
            clip.SampleAnimation(objectCopy, Math.Min(0.04f, Math.Max(0f, clip.length * 0.08f)));
            SpriteRenderer[] sprites = objectCopy.GetComponentsInChildren<SpriteRenderer>(true);
            foreach (SpriteRenderer sprite in sprites) {
                if (sprite != null && sprite.sprite != null) return sprite.sprite;
            }
            return null;
        }

        internal static Sprite? SampleIdleSprite(GameObject copy, AnimationClip clip) {
            try { return RawSampleIdleSprite(copy, clip); }
            catch (Exception) { return null; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static NTexture RawSpriteTexture(Sprite sprite) => new NTexture(sprite) {
            destroyMethod = DestroyMethod.None
        };

        internal static NTexture? SpriteTexture(Sprite sprite) {
            try { return RawSpriteTexture(sprite); }
            catch (Exception) { return null; }
        }

        // Unity Transform 的访问与写入隔离在非内联方法，符合 IL2CPP ECall 限制。
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawSetFacing(GameObject target, bool left) {
            // 对局预览预制体根节点可能不是实际承载 SpriteRenderer 的节点。
            // 只翻转 CharacterAnimator 所在节点，不同时翻转父节点造成双重反向。
            CharacterAnimator character = target.GetComponentInChildren<CharacterAnimator>();
            Transform transform = character != null ? character.transform : target.transform;
            Vector3 scale = transform.localScale;
            // 当前游戏资源默认朝左：正 X 为左，负 X 为右。
            scale.x = Math.Abs(scale.x) * (left ? 1f : -1f);
            transform.localScale = scale;
        }

        internal static void SetFacing(GameObject? target, bool left) {
            if (target == null) return;
            try { RawSetFacing(target, left); }
            catch (Exception) { /* 新预览资源可能在切换过程中释放。 */ }
        }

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

        // 从战斗 Timeline 提取出来的角色 AnimationClip 单独放到临时图上播放。
        // 结束时销毁图，原 Animator 控制器即可恢复，不保留大型战斗 CutIn。
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawPlayBattleClip(Animator animator, AnimationClip clip,
            out PlayableGraph graph) {
            AnimationPlayableUtilities.PlayClip(animator, clip, out graph);
        }

        internal static bool PlayBattleClip(Animator animator, AnimationClip clip,
            out PlayableGraph graph) {
            graph = default;
            try { RawPlayBattleClip(animator, clip, out graph); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawDestroyBattleGraph(PlayableGraph graph) {
            if (graph.IsValid()) graph.Destroy();
        }

        internal static void DestroyBattleGraph(PlayableGraph graph) {
            try { RawDestroyBattleGraph(graph); } catch (Exception) { }
        }

        internal static float ClipLength(AnimationClip clip) {
            try { return RawClipLength(clip); } catch (Exception) { return 1.6f; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawSetController(Animator animator, RuntimeAnimatorController controller) =>
            animator.runtimeAnimatorController = controller;

        internal static bool SetController(Animator animator, RuntimeAnimatorController controller) {
            try { RawSetController(animator, controller); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawClearController(Animator animator) =>
            animator.runtimeAnimatorController = null;

        internal static void ClearController(Animator animator) {
            try { RawClearController(animator); }
            catch (Exception) { /* 已释放的原生角色会在销毁时清理。 */ }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawRebind(Animator animator) => animator.Rebind();

        internal static bool Rebind(Animator animator) {
            try { RawRebind(animator); return true; }
            catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static CharacterAnimationAudio[] RawAnimationSounds(Animator animator) =>
            animator.GetBehaviours<CharacterAnimationAudio>();

        internal static CharacterAnimationAudio[] AnimationSounds(Animator animator) {
            try { return RawAnimationSounds(animator) ?? Array.Empty<CharacterAnimationAudio>(); }
            catch (Exception) { return Array.Empty<CharacterAnimationAudio>(); }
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static SpriteRenderer[] RawSprites(GameObject obj) =>
            obj.GetComponentsInChildren<SpriteRenderer>(true);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Bounds RawBounds(SpriteRenderer sprite) => sprite.bounds;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Vector3 RawInverse(Transform relative, Vector3 point) =>
            relative.InverseTransformPoint(point);

        // 以 FairyGUI 宿主为坐标基准，把 Unity 精灵的世界包围盒换算成 UI 点击区域。
        internal static bool TrySpriteRect(GameObject obj, Transform relative, out Rect rect) {
            rect = default;
            try {
                SpriteRenderer[] sprites = RawSprites(obj);
                float xMin = float.MaxValue, yMin = float.MaxValue;
                float xMax = float.MinValue, yMax = float.MinValue;
                foreach (SpriteRenderer sprite in sprites) {
                    if (sprite == null || !sprite.enabled || sprite.sprite == null ||
                        !sprite.gameObject.activeInHierarchy) continue;
                    Bounds b = RawBounds(sprite);
                    if (b.size.x < 0.001f || b.size.y < 0.001f) continue;
                    Vector3 v = RawInverse(relative, new Vector3(b.min.x, b.min.y, b.center.z));
                    xMin = Math.Min(xMin, v.x); xMax = Math.Max(xMax, v.x);
                    yMin = Math.Min(yMin, -v.y); yMax = Math.Max(yMax, -v.y);
                    v = RawInverse(relative, new Vector3(b.max.x, b.max.y, b.center.z));
                    xMin = Math.Min(xMin, v.x); xMax = Math.Max(xMax, v.x);
                    yMin = Math.Min(yMin, -v.y); yMax = Math.Max(yMax, -v.y);
                    v = RawInverse(relative, new Vector3(b.min.x, b.max.y, b.center.z));
                    xMin = Math.Min(xMin, v.x); xMax = Math.Max(xMax, v.x);
                    yMin = Math.Min(yMin, -v.y); yMax = Math.Max(yMax, -v.y);
                    v = RawInverse(relative, new Vector3(b.max.x, b.min.y, b.center.z));
                    xMin = Math.Min(xMin, v.x); xMax = Math.Max(xMax, v.x);
                    yMin = Math.Min(yMin, -v.y); yMax = Math.Max(yMax, -v.y);
                }
                if (xMax <= xMin || yMax <= yMin) return false;
                rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
                return true;
            } catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawCrossFade(Animator animator, int hash, float seconds) =>
            animator.CrossFadeInFixedTime(hash, seconds, 0, 0f);

        internal static bool CrossFade(Animator animator, int hash, float seconds = 0.14f) {
            if (hash == 0) return false;
            try { RawCrossFade(animator, hash, seconds); return true; }
            catch (Exception) { return false; }
        }

        internal static int FindState(Animator animator, string name) {
            string[] candidates = { "Base Layer." + name, name };
            foreach (string candidate in candidates) {
                int hash = Hash(candidate);
                if (hash == 0) continue;
                try { if (RawHasState(animator, hash)) return hash; }
                catch (Exception) { /* 兼容个别裁剪后的动画控制器。 */ }
            }
            return 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AnimatorStateInfo RawStateInfo(Animator animator) =>
            animator.GetCurrentAnimatorStateInfo(0);

        internal static bool TryActionProgress(Animator animator, string clip,
            out bool looping, out float normalized) {
            looping = false;
            normalized = 0f;
            try {
                AnimatorStateInfo state = RawStateInfo(animator);
                if (!state.IsName(clip) && !state.IsName("Base Layer." + clip))
                    return false;
                looping = state.loop;
                normalized = state.normalizedTime;
                return true;
            } catch (Exception) { return false; }
        }

        internal static bool TryNonLoopingState(Animator animator,
            out int stateHash, out float progress) {
            stateHash = 0;
            progress = 0f;
            try {
                AnimatorStateInfo state = RawStateInfo(animator);
                stateHash = state.fullPathHash;
                progress = state.normalizedTime;
                return !state.loop;
            } catch (Exception) { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RawCurrentState(Animator animator) =>
            animator.GetCurrentAnimatorStateInfo(0).fullPathHash;

        internal static int CurrentState(Animator animator) {
            try { return RawCurrentState(animator); }
            catch (Exception) { return 0; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float RawClipLength(AnimationClip clip) => clip.length;

        internal static float Duration(Animator animator, string name, float requested) {
            try {
                foreach (AnimationClip clip in Clips(animator)) {
                    if (clip != null && string.Equals(Name(clip), name, StringComparison.OrdinalIgnoreCase))
                        return Math.Max(requested, RawClipLength(clip));
                }
            } catch (Exception) { /* 使用菜单中给出的缺省时长。 */ }
            return requested;
        }
    }
}
