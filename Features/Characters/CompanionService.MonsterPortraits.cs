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
            internal int Attempts;
            internal float RetryAt;
            internal string LastError = "";
            internal CompanionIdlePortraitRenderer.FrozenPose? Pose;
            internal GGraph? FrozenGraph;
            internal bool HasPrefab, HasRole, HasIdle;
            internal AsyncOperationHandle<UnityEngine.Object> Prefab, Idle;
            internal AsyncOperationHandle<object> Role;
            internal bool Ready => Pose != null;
        }

        private readonly List<MonsterPortraitRequest> _monsterPortraitRequests =
            new List<MonsterPortraitRequest>();
        private const int MonsterPortraitMaxAttempts = 2;
        private const int MonsterPortraitPreloadRows = 1;
        private const int MonsterPortraitRetainRows = 2;
        private int _monsterPortraitFirstRow;
        private int _monsterPortraitLastRow;
        private bool _monsterPortraitBusy;
        private bool _monsterPortraitFailureReported;
        private int _monsterPortraitGeneration;

        private bool PortraitRequestActive(int generation, MonsterPortraitRequest req) =>
            generation == _monsterPortraitGeneration && _submenuKind == "monster" &&
            _submenu != null && !_submenu.isDisposed && _submenu.parent != null &&
            _shown && _home != null && UIManager.hasInstance && UIManager.inst.currentPanel == _home &&
            !req.Loader.isDisposed && MonsterPortraitDistance(req) <= MonsterPortraitPreloadRows;

        private void SetMonsterPortraitViewport(int firstRow, int lastRow) {
            _monsterPortraitFirstRow = firstRow;
            _monsterPortraitLastRow = lastRow;
        }

        private int MonsterPortraitDistance(MonsterPortraitRequest req) {
            if (req.Row < _monsterPortraitFirstRow) return _monsterPortraitFirstRow - req.Row;
            if (req.Row > _monsterPortraitLastRow) return req.Row - _monsterPortraitLastRow;
            return 0;
        }

        private void PumpMonsterPortraitQueue() {
            if (_monsterPortraitRequests.Count == 0 || _submenuKind != "monster" ||
                _submenu == null || _submenu.isDisposed || _submenu.parent == null ||
                !_shown || _home == null || !UIManager.hasInstance ||
                UIManager.inst.currentPanel != _home) return;

            // 保留两行缓冲，预加载一行。先回收远处实例，避免滚动过程中累积整个目录。
            // 不影响列表卡片本身、选择标记或当前桌宠的独立动画。
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (req.Ready && (req.Loader.isDisposed || MonsterPortraitDistance(req) > MonsterPortraitRetainRows))
                    ReleaseMonsterPortrait(req);
            }
            if (_monsterPortraitBusy) return;
            float now = Realtime();
            MonsterPortraitRequest? next = null;
            int bestDistance = int.MaxValue;
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (req.Ready || req.Attempts >= MonsterPortraitMaxAttempts || now < req.RetryAt ||
                    !PortraitRequestActive(_monsterPortraitGeneration, req)) continue;
                int distance = MonsterPortraitDistance(req);
                if (next == null || distance < bestDistance ||
                    (distance == bestDistance && req.Attempts < next.Attempts)) {
                    next = req; bestDistance = distance;
                }
            }
            if (next != null) {
                _monsterPortraitBusy = true;
                LoadMonsterIdlePortraitAsync(_monsterPortraitGeneration, next).Forget();
            } else ReportMonsterPortraitFailures();
        }

        private async UniTask<bool> TryPortraitClips(int generation, MonsterPortraitRequest req,
            CompanionIdlePortraitRenderer.FrozenPose pose, IEnumerable<AnimationClip> clips, float fraction) {
            var tried = new HashSet<AnimationClip>();
            foreach (AnimationClip clip in clips) {
                if (!tried.Add(clip)) continue;
                if (!PortraitRequestActive(generation, req)) return false;
                if (await pose.SetClip(clip, fraction, () => PortraitRequestActive(generation, req))) return true;
            }
            return false;
        }

        private static string PortraitResourceType(object? asset) {
            if (asset == null || (asset is UnityEngine.Object obj && obj == null)) return "null";
            return asset.GetType().FullName ?? asset.GetType().Name;
        }

        private async UniTask<bool> TryPreparePortraitAsset(int generation, MonsterPortraitRequest req,
            CompanionIdlePortraitRenderer.FrozenPose pose, object? asset, bool explicitIdleKey) {
            if (!PortraitRequestActive(generation, req)) return false;
            CharacterAsset? characterAsset = asset as CharacterAsset;
            RuntimeAnimatorController? controller = characterAsset != null ? characterAsset.animationController :
                asset as RuntimeAnimatorController;
            string controllerError = "缺少动画控制器";
            if (controller != null) {
                if (await pose.SetIdleState(controller, 0f, () => PortraitRequestActive(generation, req))) return true;
                controllerError = pose.LastFailure;
            }
            if (!PortraitRequestActive(generation, req)) return false;
            var candidates = new List<AnimationClip>();
            if (characterAsset != null)
                candidates.AddRange(CompanionIdlePortraitRenderer.IdleClips(characterAsset.animationClips));
            if (controller != null)
                candidates.AddRange(CompanionIdlePortraitRenderer.IdleClips(
                    CompanionIdlePortraitRenderer.ControllerClips(controller)));
            if (explicitIdleKey && asset is AnimationClip idleClip && idleClip != null)
                candidates.Add(idleClip);
            // 第 0 帧优先；只有首帧没有有效完整姿态或求值接口不可用才尝试稍后的待机帧。
            if (await TryPortraitClips(generation, req, pose, candidates, 0f)) return true;
            if (!PortraitRequestActive(generation, req)) return false;
            if (controller != null && await pose.SetIdleState(controller, .08f,
                () => PortraitRequestActive(generation, req))) return true;
            if (await TryPortraitClips(generation, req, pose, candidates, .08f)) return true;
            if (await TryPortraitClips(generation, req, pose, candidates, .25f)) return true;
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
                if (!PortraitRequestActive(generation, req)) return;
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
                if (!PortraitRequestActive(generation, req)) return;
                copy = CompanionUnityCalls.Instantiate(source);
                if (copy == null) throw new InvalidOperationException("无法创建怪物预览实例");
                CharacterAnimator? character = CompanionUnityCalls.Character(copy);
                if (character?.animator == null) throw new InvalidOperationException("预览对象缺少 Animator");
                character.defaultAnimationScale = req.Skin.SkinScale.Count > 0 ? req.Skin.SkinScale[0] * 4f : 4f;
                pose = CompanionIdlePortraitRenderer.CreatePose(copy, character, out string poseError);
                if (pose == null) throw new InvalidOperationException("无法激活离屏预览：" + poseError);
                copy = null; // 由 pose 持有。

                bool prepared = false;
                if (roleAsset != null) {
                    try {
                        prepared = await TryPreparePortraitAsset(generation, req, pose, roleAsset, false);
                        if (!prepared) roleError = pose.LastFailure;
                    } catch (Exception ex) {
                        roleError = "类型=" + PortraitResourceType(roleAsset) + "；采样失败：" + ex.Message;
                    }
                } else if (string.IsNullOrEmpty(roleError)) roleError = "资源为空";
                if (!PortraitRequestActive(generation, req)) return;
                if (!prepared) {
                    try {
                        idle = Addressables.LoadAssetAsync<UnityEngine.Object>(idleKey);
                        hasIdle = true;
                        await idle;
                        if (!PortraitRequestActive(generation, req)) return;
                        // 不再把非 AnimationClip 的返回值直接当成最终失败。
                        // 若此键实际返回 CharacterAsset 或控制器，也按完整动画处理。
                        if (idle.Status == AsyncOperationStatus.Succeeded) {
                            prepared = await TryPreparePortraitAsset(generation, req, pose, idle.Result, true);
                            if (!prepared) idleError = pose.LastFailure;
                        } else idleError = "加载状态=" + idle.Status;
                    } catch (Exception ex) { idleError = "加载/采样失败：" + ex.Message; }
                }
                if (!PortraitRequestActive(generation, req)) return;
                if (!prepared) throw new InvalidOperationException("未得到完整待机姿态；角色资源[" +
                    roleError + "]；独立 Idle[" + idleError + "]");

                // 直接把原版完整动画实例挂入卡片，不截图、不读回像素、不创建独立纹理。
                if (!CompanionIdlePortraitRenderer.AttachFrozenPose(pose, req.Loader, out attachedGraph))
                    throw new InvalidOperationException("冻结待机姿态显示失败");
                req.Pose = pose;
                req.FrozenGraph = attachedGraph;
                req.Attempts = 0;
                req.LastError = "";
                req.Prefab = prefab; req.Role = role; req.Idle = idle;
                req.HasPrefab = hasPrefab; req.HasRole = hasRole; req.HasIdle = hasIdle;
                hasPrefab = hasRole = hasIdle = false;
                pose = null;
                attachedGraph = null;
            } catch (Exception ex) {
                if (PortraitRequestActive(generation, req)) {
                    req.Attempts++;
                    req.RetryAt = Realtime() + 1.5f;
                    req.LastError = ex.Message + "；CharacterAsset=" + roleKey + "；Idle=" + idleKey;
                }
            } finally {
                if (pose != null) pose.Dispose(attachedGraph);
                CompanionUnityCalls.Destroy(copy);
                if (hasIdle) { try { Addressables.Release(idle); } catch (Exception) { } }
                if (hasRole) { try { Addressables.Release(role); } catch (Exception) { } }
                if (hasPrefab) { try { Addressables.Release(prefab); } catch (Exception) { } }
                _monsterPortraitBusy = false;
            }
        }

        private static void ReleaseMonsterPortrait(MonsterPortraitRequest req) {
            if (req.Loader != null && !req.Loader.isDisposed) {
                try { req.Loader.texture = null; req.Loader.visible = true; } catch (Exception) { }
            }
            if (req.Pose != null) { try { req.Pose.Dispose(req.FrozenGraph); } catch (Exception) { } }
            req.Pose = null;
            req.FrozenGraph = null;
            if (req.HasIdle) { try { Addressables.Release(req.Idle); } catch (Exception) { } }
            if (req.HasRole) { try { Addressables.Release(req.Role); } catch (Exception) { } }
            if (req.HasPrefab) { try { Addressables.Release(req.Prefab); } catch (Exception) { } }
            req.HasPrefab = req.HasRole = req.HasIdle = false;
        }

        // 正常加载、滚动回收和重试不逐条输出。只有最终失败才汇总一次，
        // 最多附带五条示例，避免大量缺失资源时占满控制台。
        private void ReportMonsterPortraitFailures() {
            if (_monsterPortraitFailureReported) return;
            int failed = 0;
            var examples = new List<string>();
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (req.Ready || req.Attempts < MonsterPortraitMaxAttempts) continue;
                failed++;
                if (examples.Count < 5)
                    examples.Add("怪物 " + req.MonsterId + "：" + req.LastError);
            }
            if (failed == 0) return;
            _monsterPortraitFailureReported = true;
            SdkLog.Warn("StarCompanion", "怪物待机缩略图失败：" + failed + " 项已达到重试上限；" +
                string.Join(" | ", examples) + (failed > examples.Count ? "；其余失败条目省略" : ""));
        }

        private void ReleaseMonsterPortraits() {
            ReportMonsterPortraitFailures();
            // 已发出的 Addressables 请求由其 finally 释放，代次检查阻止旧任务挂回新窗口。
            _monsterPortraitGeneration++;
            _monsterPortraitFailureReported = false;
            _monsterPortraitFirstRow = _monsterPortraitLastRow = 0;
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) ReleaseMonsterPortrait(req);
            _monsterPortraitRequests.Clear();
        }
    }
}
