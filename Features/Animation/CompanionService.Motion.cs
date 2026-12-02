#nullable enable
using System;
using System.Runtime.CompilerServices;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using Tools;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private int _animGeneration;
        private bool _animationLoading;
        private bool _animationDirty;
        private string _desiredClip = "Idle";
        // 只对「进入首页自动播放」的 Show 语音静音；手动选择动作仍遵循语音开关。
        private bool _automaticEntranceAction;
        private float _resumeIdleAt;
        private float _requestedActionDuration;
        private bool _actionSawState;
        private string _runningClip = "";
        private string _activeBool = "";
        private bool _awaitingAnimationReveal;
        private float _animationRevealDeadline;
        private int _baseStateHash;
        private bool _directState;
        private CharacterAnimator? _previewAnimator;
        private GameObject? _previewObject;
        private bool _hasPrefabHandle;
        private AsyncOperationHandle<UnityEngine.Object> _prefabHandle;
        private bool _hasRoleHandle;
        private AsyncOperationHandle<object> _roleHandle;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float RealtimeRaw() => Time.realtimeSinceStartup;
        private static float Realtime() {
            try { return RealtimeRaw(); }
            catch (Exception) { return 0f; }
        }

        private void InvalidateAnimation() {
            InvalidateGifSelection(false);
            _awaitingAnimationReveal = false;
            _animationRevealDeadline = 0f;
            _animGeneration++;
            _animationLoading = false;
            _animationDirty = true;
            _desiredClip = "Idle";
            _automaticEntranceAction = false;
            ClearRefereeActionAudio();
            ClearBattleEffectAudio();
            _runningClip = "";
            _resumeIdleAt = 0f;
            _requestedActionDuration = 0f;
            _actionSawState = false;
            ResetActionProgress();
            _baseStateHash = 0;
            _directState = false;
            StopBattleClip();
            ReleaseWalkPreview();
            ReleasePreview();
        }

        private void RequestAnimation(string clip, float seconds, bool automaticEntrance = false) {
            if (_skin == null) return;
            if (_gifSelectedMotion != null || _gifPendingAction != null) InvalidateGifSelection(true);
            // 不同动画资源可能将死亡命名为 Die、Dead 或 Death，统一按游戏
            // CharacterAnimator.Die 的状态驱动，避免选中别名却播放其它动作。
            if (clip == "Dead" || clip == "Death") clip = "Die";
            _automaticEntranceAction = automaticEntrance && clip == "Show";
            if (!automaticEntrance) ForgetLinkageSpeakerOnManualAction();
            // 游戏角色的 Die Animator 状态可以自带 CharacterAnimationAudio 音效。
            // 不要因为没有“死亡专属语音”就屏蔽原生动作音效。
            // 用户关闭桌宠语音时仍由 ArmAnimationSfxMute 按配置静音。
            ClearCheerVoice();
            ClearUnmatchedAnimationSfxMute();
            ArmAnimationSfxMute(seconds);
            // 切动作时中止上一个角色台词；只有动作真正启动才匹配并播放语音。
            StopOwnVoice();
            _voicePendingEvent = 0;
            ResetActionProgress();
            _resumeIdleAt = 0f;
            if (_walkActive) FinishWalkPreview();
            else if (_walkPreviewLoading) ReleaseWalkPreview();
            ClearRefereeActionAudio();
            ClearBattleEffectAudio();
            // 旧版能加载的独立 Walk 仍保留，控制器尚未就绪时也可直接播放。
            if (clip == "Walk" && _previewAnimator == null && StartWalkPreview(seconds)) {
                _desiredClip = "Idle";
                _animationDirty = false;
                return;
            }
            _desiredClip = clip;
            _resumeIdleAt = 0f;
            _requestedActionDuration = seconds;
            _actionSawState = false;
            _animationDirty = true;
            UpdateAnimation(Realtime());
        }

        private void UpdateAnimation(float now) {
            if (_muteUnmatchedSfxUntil > 0f && now >= _muteUnmatchedSfxUntil)
                ClearUnmatchedAnimationSfxMute();
            if ((_hero == null && _monster == null) || _skin == null ||
                _animation == null || _animation.isDisposed) {
                if (_hero == null && _monster == null && _host != null) PopulateInitialHero();
                return;
            }
            if (_animationLoading) return;
            if (_previewAnimator == null) {
                if (!_animationDirty) return;
                _animationDirty = false;
                _animationLoading = true;
                InitializePreviewAsync(_animGeneration, _animation, _skin).Forget();
                return;
            }
            if (!_animationDirty) return;
            // 裁判的语音和技能音效需要战斗 Bank；只在实际请求动作时等待资源。
            if (_desiredClip != "Idle" && !EnsureRefereeBanks()) return;
            if (_desiredClip != "Idle" && !EnsureNativeCharacterVoiceBank(now)) return;
            if (_desiredClip != "Idle" && !PrepareBattleEffectAudio(_desiredClip)) return;
            _animationDirty = false;
            if (_desiredClip == "Idle") {
                bool walk = _walkActive || _walkPreviewLoading;
                if (walk) return;
                RestoreControllerPose();
                return;
            }
            // 资源可能在请求后异步加载；触发真实动作前重新延长静音窗口。
            ArmAnimationSfxMute(_requestedActionDuration);
            ResetActionProgress();
            _actionStartHash = _previewAnimator?.animator != null ?
                CompanionUnityCalls.CurrentState(_previewAnimator.animator) : 0;
            PrepareRefereeActionAudio(_desiredClip);
            if (_desiredClip == "Cheer" && !_refereeHasVoice) PrepareCheerVoice();
            if (!TryPlayControllerAction(_desiredClip)) {
                ClearRefereeActionAudio();
                ClearBattleEffectAudio();
                if (_desiredClip == "Walk" && StartWalkPreview(_requestedActionDuration)) {
                    _desiredClip = "Idle";
                    return;
                }
                // 入场台词与角色动画资源独立：缺少 Show 动画时仍可播放合法入场语音。
                if (_desiredClip == "Show") RequestActionVoice("Show");
                Tip("当前角色暂不支持“" + _desiredClip + "”动作。");
                RestoreControllerPose();
                _desiredClip = "Idle";
                _resumeIdleAt = 0f;
                return;
            }
            // 不再给不支持的动作配音，也不把防御/商店语音套用到受伤和进食。
            if (!_refereeHasVoice) RequestActionVoice(_desiredClip);
            _actionStartedAt = Realtime();
            BeginRefereeActionAudio(_actionStartedAt);
            BeginBattleEffectAudio(_actionStartedAt);
            _resumeIdleAt = _actionStartedAt + Math.Max(.001f, _requestedActionDuration);
            if (!_battleClipPlaying && _previewAnimator?.animator != null)
                _resumeIdleAt = _actionStartedAt + Math.Max(.001f, CompanionUnityCalls.Duration(
                    _previewAnimator.animator, _runningClip, _requestedActionDuration));
        }

        private void RestoreControllerPose() {
            ResetActionProgress();
            ClearCheerVoice();
            ClearRefereeActionAudio();
            ClearBattleEffectAudio();
            CharacterAnimator? character = _previewAnimator;
            if (character?.animator == null) return;
            Animator animator = character.animator;
            StopBattleClip();
            ClearUnmatchedAnimationSfxMute();
            if (!string.IsNullOrEmpty(_activeBool)) {
                SetBoolIfPresent(animator, _activeBool, false);
                _activeBool = "";
            }
            // 不再 Rebind、销毁或重新加载角色；跨状态平滑回到进入动作前的原生待机。
            if (_baseStateHash != 0 && (_directState || _runningClip != "Idle"))
                CompanionUnityCalls.CrossFade(animator, _baseStateHash, 0.16f);
            _directState = false;
            _runningClip = "Idle";
            // Cheer 等状态可能在动画曲线上修改角色节点的 X 缩放符号。
            // 回待机时重新应用桌宠保存的朝向，而不是沿用上一动作最后一帧。
            CompanionUnityCalls.SetFacing(_previewObject, _faceLeft);
        }

        private void KeepFacingAfterMotion() {
            if (_previewObject != null && _previewAnimator?.animator != null)
                CompanionUnityCalls.SetFacing(_previewObject, _faceLeft);
        }

        private async UniTaskVoid InitializePreviewAsync(int generation, GGraph graph,
            SkinStandingPaintingConfigureItem skin) {
            AsyncOperationHandle<UnityEngine.Object> prefabHandle = default;
            AsyncOperationHandle<object> roleHandle = default;
            bool hasPrefab = false;
            bool hasRole = false;
            GameObject? created = null;
            try {
                // 使用与游戏本体相同的预览角色实例 + 与对局相同的 CharacterAsset 动画控制器。
                prefabHandle = await AddressableHelper.LoadAssetAsync<UnityEngine.Object>("ExternalAnimationInstance");
                hasPrefab = true;
                if (generation != _animGeneration || graph.isDisposed) return;
                string roleKey = skin.GetCharacterLabel() + "_" + AddressableLabel.GetPlatformLabel();
                roleHandle = await AddressableHelper.LoadAssetAsync<object>(roleKey);
                hasRole = true;
                if (generation != _animGeneration || graph.isDisposed) return;

                GameObject? template = prefabHandle.Result as GameObject;
                CharacterAsset? roleAsset = roleHandle.Result as CharacterAsset;
                if (template == null || roleAsset?.animationController == null)
                    throw new InvalidOperationException("预览角色资源或对局动作控制器缺失");

                created = CompanionUnityCalls.Instantiate(template);
                if (created == null) throw new InvalidOperationException("无法创建桌宠动画对象");
                CharacterAnimator? character = CompanionUnityCalls.Character(created);
                if (character == null || character.animator == null)
                    throw new InvalidOperationException("角色预览对象缺少动画组件");
                if (!CompanionUnityCalls.SetController(character.animator, roleAsset.animationController) ||
                    !CompanionUnityCalls.Rebind(character.animator))
                    throw new InvalidOperationException("角色动作控制器初始化失败");
                float scale = skin.SkinScale.Count > 0 ? skin.SkinScale[0] * 4f : 4f;
                character.defaultAnimationScale = scale;
                if (generation != _animGeneration || graph.isDisposed) return;

                if (graph.displayObject is GoWrapper wrapper) wrapper.wrapTarget = created;
                else graph.SetNativeObject(new GoWrapper(created));
                graph.displayObject.scale = Vector2.one * AnimationUiScale();
                // 异步换角时先隐藏新画面，待测得可见边界、恢复位置后再淡入。
                // 避免画面先在默认坐标出现、下一帧才移到保存的位置。
                GTween.Kill(graph);
                graph.alpha = 0f;
                graph.visible = true;
                _baseStateHash = CompanionUnityCalls.CurrentState(character.animator);
                if (_baseStateHash == 0) _baseStateHash = CompanionUnityCalls.FindState(character.animator, "Idle");
                _directState = false;
                _previewAnimator = character;
                _previewObject = created;
                _activeRoleAsset = roleAsset;
                CompanionUnityCalls.SetFacing(_previewObject, _faceLeft);
                SyncAnimationSfxIds(character.animator);
                _prefabHandle = prefabHandle;
                _roleHandle = roleHandle;
                _hasPrefabHandle = true;
                _hasRoleHandle = true;
                hasPrefab = false;
                hasRole = false;
                created = null;
                if (_fallbackImage != null && !_fallbackImage.isDisposed)
                    _fallbackImage.visible = false;
                _awaitingAnimationReveal = true;
                _animationRevealDeadline = Realtime() + 0.24f;
                // 在异步加载结束的同一帧优先尝试校正位置，避免等到下个 Tick。
                TryRevealAnimation(Realtime());
                _animationDirty = true;
            } catch (Exception ex) {
                if (generation == _animGeneration) {
                    SdkLog.Warn("StarCompanion", "角色对局动作初始化失败：" + ex.Message);
                    if (_fallbackImage != null && !_fallbackImage.isDisposed)
                        _fallbackImage.visible = true;
                    // 本次失败停止自动重试，以免每帧重复尝试加载不存在的资源。
                    _animationDirty = false;
                }
            } finally {
                CompanionUnityCalls.Destroy(created);
                if (hasRole) Addressables.Release(roleHandle);
                if (hasPrefab) Addressables.Release(prefabHandle);
                if (generation == _animGeneration) {
                    _animationLoading = false;
                    if (_previewAnimator != null) UpdateAnimation(Realtime());
                }
            }
        }

        private void TryRevealAnimation(float now) {
            if (!_awaitingAnimationReveal || _animation == null || _animation.isDisposed ||
                _home?.UIObject == null || _home.UIObject.isDisposed) return;
            GComponent page = _home.UIObject;
            // 存在保存的可见位置时，至少尝试一次测量新的角色精灵边界。
            bool measured = TryGetVisibleSpriteRect(page, out Rect visible);
            if (measured) {
                if (_savedVisualX >= 0 && _savedVisualY >= 0) Position(page);
                // 放大后的动态角色按实际可见范围贴齐首页可用区域，
                // 避免恢复旧位置时先出现在角落，或初始角色覆盖底部菜单。
                if (TryGetVisibleSpriteRect(page, out Rect positioned))
                    KeepNewPortraitInViewport(page, positioned);
            }
            bool needsMeasurement = _savedVisualX >= 0 && _savedVisualY >= 0 &&
                !_visualPositionRestored;
            if (needsMeasurement && !measured && now < _animationRevealDeadline) return;
            _awaitingAnimationReveal = false;
            _animationRevealDeadline = 0f;
            if (!_walkActive) _animation.TweenFade(1f, 0.14f);
        }

        private void KeepNewPortraitInViewport(GComponent page, Rect visible) {
            if (_host == null || _dragPressed) return;
            Rect viewport = GetPetMovementViewport(page);
            float dx = LimitDragDelta(0f,
                viewport.xMin - visible.xMin, viewport.xMax - visible.xMax);
            float dy = LimitDragDelta(0f,
                viewport.yMin - visible.yMin, viewport.yMax - visible.yMax);
            if (Math.Abs(dx) > 0.5f || Math.Abs(dy) > 0.5f)
                _host.SetXY(_host.x + dx, _host.y + dy);
        }

        private bool TryPlayControllerAction(string clip) {
            CharacterAnimator? character = _previewAnimator;
            if (character?.animator == null) return false;
            Animator animator = character.animator;
            if (clip == "Idle") { RestoreControllerPose(); return true; }
            if (!string.IsNullOrEmpty(_activeBool)) {
                SetBoolIfPresent(animator, _activeBool, false);
                _activeBool = "";
            }
            StopBattleClip();
            _directState = false;
            // 地图/对局角色的 CharacterAnimator.Die 使用 Die Bool，
            // 它是角色真正的死亡形态；优先于 Timeline 尾部的通用片段。
            if (clip == "Die" || clip == "Dead") {
                if (SetBoolIfPresent(animator, "Die", true)) {
                    _activeBool = "Die";
                    _runningClip = "Die";
                    return true;
                }
                if (TryPlayBattleTail("Die")) return true;
            }
            // 战斗动画是 Timeline，而不是地图 Animator 参数；优先播放人物轨道的
            // 后半段实际动作，不让 CutIn、特效、摄影机轨道遮住主界面。
            if (TryPlayBattleTail(clip)) return true;
            // 对局中 Walk/Die/Hospitalized/Sleep 是保持型状态；完成时释放布尔量。
            if (clip == "Walk" || clip == "Walk-Back" || clip == "Die" ||
                clip == "Hospitalized" || clip == "Sleep") {
                if (SetBoolIfPresent(animator, clip, true)) {
                    _activeBool = clip;
                    _runningClip = clip;
                    return true;
                }
            }
            // 攻击、闪避、入场等沿用游戏 CharacterAnimator.TriggerAnime 的触发方式。
            if (TriggerIfPresent(animator, clip)) {
                _runningClip = clip;
                return true;
            }
            if (clip == "Hit") {
                if (TriggerIfPresent(animator, "Hit_01") || TriggerIfPresent(animator, "Hit_02")) {
                    _runningClip = "Hit_01";
                    return true;
                }
            }
            if (clip == "Cry" && TriggerIfPresent(animator, "Lose")) {
                _runningClip = "Lose";
                return true;
            }
            if (clip == "Talent" && SetBoolIfPresent(animator, "Talenting", true)) {
                _activeBool = "Talenting";
                _runningClip = clip;
                return true;
            }
            // 部分控制器把攻击/闪避等直接制作成状态，没有同名触发器。
            string[] candidates = clip == "Hit" ? new[] { "Hit", "Hit_01", "Hit_02" } :
                clip == "Cry" ? new[] { "Cry", "Lose" } :
                clip == "Talent" ? new[] { "Talent", "Talenting" } :
                new[] { clip };
            foreach (string candidate in candidates) {
                int hash = CompanionUnityCalls.FindState(animator, candidate);
                if (hash != 0 && CompanionUnityCalls.CrossFade(animator, hash, 0.14f)) {
                    _directState = true;
                    _runningClip = candidate;
                    return true;
                }
            }
            // Animator 中只有资源片段、没有同名状态的角色/怪物可独立播放该片段。
            return TryPlayStandaloneClip(clip);
        }

        private static bool SetBoolIfPresent(Animator animator, string name, bool value) {
            foreach (AnimatorControllerParameter param in CompanionUnityCalls.Parameters(animator)) {
                if (param.name == name && param.type == AnimatorControllerParameterType.Bool) {
                    return CompanionUnityCalls.SetBool(animator, name, value);
                }
            }
            return false;
        }

        private static bool TriggerIfPresent(Animator animator, string name) {
            foreach (AnimatorControllerParameter param in CompanionUnityCalls.Parameters(animator)) {
                if (param.name == name && param.type == AnimatorControllerParameterType.Trigger) {
                    return CompanionUnityCalls.Trigger(animator, name);
                }
            }
            return false;
        }

        private void ReleasePreview() {
            StopBattleClip();
            _activeRoleAsset = null;
            ClearBattleEffectAudio();
            ReleaseBattleEffectBanks();
            ClearAnimationSoundFilter();
            CharacterAnimator? oldAnimator = _previewAnimator;
            _previewAnimator = null;
            _baseStateHash = 0;
            _directState = false;
            _activeBool = "";
            GGraph? graph = _animation;
            if (graph != null && !graph.isDisposed) {
                try {
                    if (graph.displayObject is GoWrapper wrapper) wrapper.wrapTarget = null;
                    graph.visible = false;
                } catch (Exception) { /* UI 退出时资源可能先行释放。 */ }
            }
            if (_previewObject != null) {
                // 与原版角色资源管理器一样，销毁时先解除对动画控制器的引用。
                if (oldAnimator?.animator != null)
                    CompanionUnityCalls.ClearController(oldAnimator.animator);
                CompanionUnityCalls.Destroy(_previewObject);
                _previewObject = null;
            }
            if (_hasRoleHandle) {
                try { Addressables.Release(_roleHandle); }
                catch (Exception) { /* 尽量释放已加载的资源。 */ }
                _hasRoleHandle = false;
            }
            if (_hasPrefabHandle) {
                try { Addressables.Release(_prefabHandle); }
                catch (Exception) { /* 尽量释放已加载的资源。 */ }
                _hasPrefabHandle = false;
            }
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
