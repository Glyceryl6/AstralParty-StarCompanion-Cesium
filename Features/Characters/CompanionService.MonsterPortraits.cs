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
                    if (await pose.SetClip(clip, fraction)) return true;
                }
            }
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
                CharacterAsset? characterAsset = null;
                // 原版 CharacterAssetManager 与 ExternalAssetManager 的两种资源来源。
                // 即使 CharacterAsset 不存在或 controller 被裁剪，也继续找独立 Idle 资源。
                try {
                    role = Addressables.LoadAssetAsync<object>(roleKey);
                    hasRole = true;
                    await role;
                    characterAsset = role.Result as CharacterAsset;
                    if (characterAsset == null) roleError = "未取得 CharacterAsset";
                } catch (Exception ex) { roleError = ex.Message; }
                if (!PortraitStillVisible(generation, req)) return;
                copy = CompanionUnityCalls.Instantiate(source);
                if (copy == null) throw new InvalidOperationException("无法创建怪物预览实例");
                CharacterAnimator? character = CompanionUnityCalls.Character(copy);
                if (character?.animator == null) throw new InvalidOperationException("预览对象缺少 Animator");
                character.defaultAnimationScale = req.Skin.SkinScale.Count > 0 ? req.Skin.SkinScale[0] * 4f : 4f;
                pose = CompanionIdlePortraitRenderer.CreatePose(copy, character.animator);
                if (pose == null) throw new InvalidOperationException("无法创建原生 GoWrapper");
                copy = null; // 由 pose 持有。

                var candidates = new List<AnimationClip>();
                if (characterAsset != null) {
                    candidates.AddRange(CompanionIdlePortraitRenderer.IdleClips(characterAsset.animationClips));
                    candidates.AddRange(CompanionIdlePortraitRenderer.IdleClips(
                        CompanionIdlePortraitRenderer.ControllerClips(characterAsset.animationController)));
                }
                bool prepared = await TryPortraitClips(generation, req, pose, candidates);
                string origin = "CharacterAsset.Idle";
                if (!PortraitStillVisible(generation, req)) return;
                if (!prepared) {
                    try {
                        idle = Addressables.LoadAssetAsync<UnityEngine.Object>(idleKey);
                        hasIdle = true;
                        await idle;
                        if (!PortraitStillVisible(generation, req)) return;
                        if (idle.Result is AnimationClip idleClip) {
                            prepared = await TryPortraitClips(generation, req, pose, new[] { idleClip });
                            origin = "独立 Idle";
                            if (!prepared) idleError = "独立 Idle 无可见姿态";
                        } else idleError = "资源不是 AnimationClip";
                    } catch (Exception ex) { idleError = ex.Message; }
                }
                if (!PortraitStillVisible(generation, req)) return;
                if (!prepared && characterAsset?.animationController != null) {
                    // 保留控制器明确的 Idle/Stand 状态作为最后一种动画来源。
                    prepared = await pose.SetIdleState(characterAsset.animationController, .25f);
                    origin = "Animator.Idle";
                }
                if (!PortraitStillVisible(generation, req)) return;
                if (!prepared) throw new InvalidOperationException("未得到完整待机姿态；" + roleError + "；" + idleError);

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
