#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Logging;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using FairyGUI;
using Tools;
using UI;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        private sealed class MonsterPortraitRequest {
            internal int MonsterId;
            internal int Row;
            internal SkinStandingPaintingConfigureItem Skin = null!;
            internal TextureLoader Loader = null!;
            internal bool Queued;
            internal int Attempts;
            internal float RetryAt;
            internal NTexture? Image;
            internal CompanionIdlePortraitRenderer.FrozenPose? Pose;
            internal GGraph? FrozenGraph;
            internal bool HasPrefab, HasRole, HasIdle;
            internal AsyncOperationHandle<UnityEngine.Object> Prefab, Idle;
            internal AsyncOperationHandle<object> Role;
            internal bool Ready => Image != null || Pose != null;
        }

        private readonly List<MonsterPortraitRequest> _monsterPortraitRequests =
            new List<MonsterPortraitRequest>();
        private readonly Queue<MonsterPortraitRequest> _monsterPortraitQueue =
            new Queue<MonsterPortraitRequest>();
        private int _monsterPortraitFirstRow;
        private int _monsterPortraitLastRow;
        private bool _monsterPortraitBusy;
        private int _monsterPortraitGeneration;

        private bool PortraitStillVisible(int generation, MonsterPortraitRequest req) =>
            generation == _monsterPortraitGeneration && !req.Loader.isDisposed &&
            req.Row >= _monsterPortraitFirstRow && req.Row <= _monsterPortraitLastRow;

        private void QueueVisibleMonsterPortraits(int firstRow, int lastRow) {
            _monsterPortraitFirstRow = firstRow;
            _monsterPortraitLastRow = lastRow;
            float now = Realtime();
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                bool visible = !req.Loader.isDisposed && req.Row >= firstRow && req.Row <= lastRow;
                if (!visible) {
                    if (req.Ready) ReleaseMonsterPortrait(req);
                    req.Attempts = 0;
                    req.RetryAt = 0f;
                    continue;
                }
                if (req.Ready || req.Queued || req.Attempts >= 2 || now < req.RetryAt) continue;
                req.Queued = true;
                _monsterPortraitQueue.Enqueue(req);
            }
        }

        private void PumpMonsterPortraitQueue() {
            if (_monsterPortraitBusy || _submenuKind != "monster" ||
                _submenu == null || _submenu.isDisposed) return;
            // 首次失败时即使不滚动也允许一次延时重试，避免把暂未就绪的资源永久留白。
            QueueVisibleMonsterPortraits(_monsterPortraitFirstRow, _monsterPortraitLastRow);
            while (_monsterPortraitQueue.Count > 0) {
                MonsterPortraitRequest req = _monsterPortraitQueue.Dequeue();
                if (!PortraitStillVisible(_monsterPortraitGeneration, req) || req.Ready) {
                    req.Queued = false;
                    continue;
                }
                _monsterPortraitBusy = true;
                LoadMonsterIdlePortraitAsync(_monsterPortraitGeneration, req).Forget();
                return;
            }
        }

        private async UniTask<bool> TryPortraitClips(int generation, MonsterPortraitRequest req,
            CompanionIdlePortraitRenderer.FrozenPose pose, IEnumerable<AnimationClip> clips) {
            var tried = new HashSet<AnimationClip>();
            foreach (AnimationClip clip in clips) {
                if (!tried.Add(clip)) continue;
                // 优先取待机循环中间，避开尚未显示部件的第 0 帧。
                foreach (float fraction in new[] { .25f, .5f, .08f }) {
                    if (!PortraitStillVisible(generation, req)) return false;
                    if (await pose.SetClip(clip, fraction, () => PortraitStillVisible(generation, req))) return true;
                }
            }
            return false;
        }

        private static string PortraitResourceType(object? asset) {
            if (asset == null || (asset is UnityEngine.Object obj && obj == null)) return "null";
            return asset.GetType().FullName ?? asset.GetType().Name;
        }

        private async UniTask<bool> TryPreparePortraitAsset(int generation, MonsterPortraitRequest req,
            CompanionIdlePortraitRenderer.FrozenPose pose, object? asset, bool explicitIdleKey) {
            if (!PortraitStillVisible(generation, req)) return false;
            CharacterAsset? characterAsset = asset as CharacterAsset;
            RuntimeAnimatorController? controller = characterAsset != null ? characterAsset.animationController :
                asset as RuntimeAnimatorController;
            string controllerError = "缺少动画控制器";
            if (controller != null) {
                if (await pose.SetIdleState(controller, .25f, () => PortraitStillVisible(generation, req))) return true;
                controllerError = pose.LastFailure;
            }
            if (!PortraitStillVisible(generation, req)) return false;
            var candidates = new List<AnimationClip>();
            if (characterAsset != null)
                candidates.AddRange(CompanionIdlePortraitRenderer.IdleClips(characterAsset.animationClips));
            if (controller != null)
                candidates.AddRange(CompanionIdlePortraitRenderer.IdleClips(
                    CompanionIdlePortraitRenderer.ControllerClips(controller)));
            // 只有明确的独立 Idle 资源才可以直接作为片段播放；不会从任意图集取图。
            if (explicitIdleKey && asset is AnimationClip idleClip && idleClip != null)
                candidates.Add(idleClip);
            if (candidates.Count > 0 && await TryPortraitClips(generation, req, pose, candidates)) return true;
            string clipError = candidates.Count == 0 ? "未找到明确待机片段" : pose.LastFailure;
            pose.LastFailure = "类型=" + PortraitResourceType(asset) + "；控制器=" + controllerError +
                "；待机片段=" + candidates.Count + "；" + clipError;
            return false;
        }

        private async UniTaskVoid LoadMonsterIdlePortraitAsync(int generation, MonsterPortraitRequest req) {
            AsyncOperationHandle<UnityEngine.Object> prefab = default, idle = default;
            AsyncOperationHandle<object> role = default;
            bool hasPrefab = false, hasRole = false, hasIdle = false;
            GameObject? copy = null;
            CompanionIdlePortraitRenderer.FrozenPose? pose = null;
            GGraph? attachedGraph = null;
            string roleKey = "", idleKey = "", roleError = "", idleError = "";
            try {
                prefab = Addressables.LoadAssetAsync<UnityEngine.Object>("ExternalAnimationInstance");
                hasPrefab = true;
                await prefab;
                if (!PortraitStillVisible(generation, req)) return;
                if (!(prefab.Result is GameObject source)) throw new InvalidOperationException("缺少预览预制体");
                string label = req.Skin.GetCharacterLabel();
                string platform = AddressableLabel.GetPlatformLabel();
                roleKey = label + "_" + platform;
                idleKey = label + "_Idle_" + platform;
                object? roleAsset = null;
                // 怪物与普通桌宠一样，优先加载游戏对局所用的 CharacterAsset。
                try {
                    role = Addressables.LoadAssetAsync<object>(roleKey);
                    hasRole = true;
                    await role;
                    if (role.Status == AsyncOperationStatus.Succeeded) roleAsset = role.Result;
                    else roleError = "加载状态=" + role.Status;
                } catch (Exception ex) { roleError = "加载失败：" + ex.Message; }
                if (!PortraitStillVisible(generation, req)) return;
                copy = CompanionUnityCalls.Instantiate(source);
                if (copy == null) throw new InvalidOperationException("无法创建怪物预览实例");
                CharacterAnimator? character = CompanionUnityCalls.Character(copy);
                if (character?.animator == null) throw new InvalidOperationException("预览对象缺少 Animator");
                character.defaultAnimationScale = req.Skin.SkinScale.Count > 0 ? req.Skin.SkinScale[0] * 4f : 4f;
                pose = CompanionIdlePortraitRenderer.CreatePose(copy, character.animator, out string poseError);
                if (pose == null) throw new InvalidOperationException("无法激活离屏预览：" + poseError);
                copy = null; // 由 pose 持有。

                bool prepared = false;
                string origin = "CharacterAsset";
                if (roleAsset != null) {
                    try {
                        prepared = await TryPreparePortraitAsset(generation, req, pose, roleAsset, false);
                        if (!prepared) roleError = pose.LastFailure;
                    } catch (Exception ex) {
                        roleError = "类型=" + PortraitResourceType(roleAsset) + "；采样失败：" + ex.Message;
                    }
                } else if (string.IsNullOrEmpty(roleError)) roleError = "资源为空";
                if (!PortraitStillVisible(generation, req)) return;
                if (!prepared) {
                    try {
                        idle = Addressables.LoadAssetAsync<UnityEngine.Object>(idleKey);
                        hasIdle = true;
                        await idle;
                        if (!PortraitStillVisible(generation, req)) return;
                        // 不再把非 AnimationClip 的返回值直接当成最终失败。
                        // 若此键实际返回 CharacterAsset 或控制器，也按完整动画处理。
                        if (idle.Status == AsyncOperationStatus.Succeeded) {
                            prepared = await TryPreparePortraitAsset(generation, req, pose, idle.Result, true);
                            origin = "独立 Idle 资源";
                            if (!prepared) idleError = pose.LastFailure;
                        } else idleError = "加载状态=" + idle.Status;
                    } catch (Exception ex) { idleError = "加载/采样失败：" + ex.Message; }
                }
                if (!PortraitStillVisible(generation, req)) return;
                if (!prepared) throw new InvalidOperationException("未得到完整待机姿态；角色资源[" +
                    roleError + "]；独立 Idle[" + idleError + "]");
                origin += " / " + pose.SourceDescription;

                NTexture? image = CompanionIdlePortraitRenderer.Capture(pose, out string captureError);
                if (!PortraitStillVisible(generation, req)) {
                    if (image != null) CompanionIdlePortraitRenderer.Release(image);
                    return;
                }
                if (image != null) {
                    try {
                        req.Loader.texture = image;
                        req.Image = image;
                    } catch (Exception) { CompanionIdlePortraitRenderer.Release(image); throw; }
                    SdkLog.Info("StarCompanion", "怪物 " + req.MonsterId + " 缩略图：" + origin + " / 完整待机截图");
                    return;
                }

                // 如果原生相机或 GPU 读回不可用，不再留空，而是把已冻结的完整待机
                // 动画实例放进相同图片区域。它保持一帧，不播放动作、不截取身体碎片。
                if (!CompanionIdlePortraitRenderer.AttachFrozenPose(pose, req.Loader, out attachedGraph))
                    throw new InvalidOperationException("冻结姿态显示失败；" + captureError);
                req.Pose = pose;
                req.FrozenGraph = attachedGraph;
                req.Prefab = prefab; req.Role = role; req.Idle = idle;
                req.HasPrefab = hasPrefab; req.HasRole = hasRole; req.HasIdle = hasIdle;
                hasPrefab = hasRole = hasIdle = false;
                pose = null;
                attachedGraph = null;
                SdkLog.Info("StarCompanion", "怪物 " + req.MonsterId + " 缩略图：" + origin +
                    " / 冻结完整待机姿态（" + captureError + "）");
            } catch (Exception ex) {
                if (PortraitStillVisible(generation, req)) {
                    req.Attempts++;
                    req.RetryAt = Realtime() + 1.5f;
                    SdkLog.Warn("StarCompanion", "怪物 " + req.MonsterId + " 待机缩略图失败：" +
                        ex.Message + "；CharacterAsset=" + roleKey + "；Idle=" + idleKey +
                        "；尝试 " + req.Attempts + "/2");
                }
            } finally {
                req.Queued = false;
                if (pose != null) pose.Dispose(attachedGraph);
                CompanionUnityCalls.Destroy(copy);
                if (hasIdle) { try { Addressables.Release(idle); } catch (Exception) { } }
                if (hasRole) { try { Addressables.Release(role); } catch (Exception) { } }
                if (hasPrefab) { try { Addressables.Release(prefab); } catch (Exception) { } }
                _monsterPortraitBusy = false;
            }
        }

        private static void ReleaseMonsterPortrait(MonsterPortraitRequest req) {
            if (!req.Loader.isDisposed) {
                try { req.Loader.texture = null; req.Loader.visible = true; } catch (Exception) { }
            }
            if (req.Image != null) CompanionIdlePortraitRenderer.Release(req.Image);
            req.Image = null;
            if (req.Pose != null) req.Pose.Dispose(req.FrozenGraph);
            req.Pose = null;
            req.FrozenGraph = null;
            if (req.HasIdle) { try { Addressables.Release(req.Idle); } catch (Exception) { } }
            if (req.HasRole) { try { Addressables.Release(req.Role); } catch (Exception) { } }
            if (req.HasPrefab) { try { Addressables.Release(req.Prefab); } catch (Exception) { } }
            req.HasPrefab = req.HasRole = req.HasIdle = false;
            req.Queued = false;
        }

        private void ReleaseMonsterPortraits() {
            _monsterPortraitGeneration++;
            _monsterPortraitQueue.Clear();
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) ReleaseMonsterPortrait(req);
            _monsterPortraitRequests.Clear();
        }
    }
}
