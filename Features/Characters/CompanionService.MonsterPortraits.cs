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
        // 静态 NTexture 可以同时供多个卡片引用；冻结 GoWrapper 不能共享父节点。
        private sealed class SharedMonsterPortrait {
            internal readonly NTexture Texture;
            internal int Owners;
            internal SharedMonsterPortrait(NTexture texture) { Texture = texture; }
        }

        private sealed class MonsterPortraitRequest {
            internal int MonsterId;
            internal bool Preload;
            internal int Row;
            internal SkinStandingPaintingConfigureItem Skin = null!;
            internal TextureLoader Loader = null!;
            internal int Attempts;
            internal float RetryAt;
            internal string LastError = "";
            internal string CacheKey = "";
            internal bool CacheChecked;
            internal bool DiskEligible;
            internal bool Persisted;
            internal string CacheIssue = "";
            internal string CacheSource = "";
            internal SharedMonsterPortrait? SharedImage;
            internal bool ImageBound;
            internal NTexture? Image => SharedImage?.Texture;
            internal CompanionIdlePortraitRenderer.FrozenPose? Pose;
            internal GGraph? FrozenGraph;
            internal bool HasPrefab, HasRole, HasIdle;
            internal AsyncOperationHandle<UnityEngine.Object> Prefab, Idle;
            internal AsyncOperationHandle<object> Role;
            internal bool Ready => Image != null || Pose != null;
        }

        private readonly List<MonsterPortraitRequest> _monsterPortraitRequests =
            new List<MonsterPortraitRequest>();
        private const int MonsterPortraitMaxAttempts = 2;
        // 全部桌宠共用每次 Update 的磁盘读取/纹理上传预算；不在窗口构造时批量上传。
        private bool _portraitTextureWorkUsed;
        private const int MonsterPortraitWarmLimit = 12;
        private readonly List<MonsterPortraitRequest> _portraitWarmQueue = new List<MonsterPortraitRequest>();
        private string _portraitWarmVersion = "";
        private int _portraitWarmIndex;
        private float _portraitWarmNext;
        private bool _portraitWarmFailed;
        private const int MonsterPortraitPreloadRows = 1;
        private const int MonsterPortraitRetainRows = 2;
        // 本次窗口固定一种模式，热重载只在下一次打开时生效，避免异步请求交叉。
        private bool _monsterUseSnapshot = true;

        private void BeginMonsterPortraitMode() {
            var root = _rootCompanion ?? this;
            _monsterUseSnapshot = (root._config?.GetInt("companion.monsterPortraitMode", 0) ?? 0) != 1;
            if (!_monsterUseSnapshot) root.ClearMonsterPortraitSession();
        }
        // 缓存属于 Mod，而非某个首页、桌宠或弹窗；多桌宠共享根服务的缓存。
        // 资源键失效、实例销毁或 Mod 卸载时才释放。
        private readonly List<MonsterPortraitRequest> _monsterPortraitSession = new List<MonsterPortraitRequest>();
        private List<MonsterPortraitRequest> MonsterPortraitSession => (_rootCompanion ?? this)._monsterPortraitSession;
        private int _monsterPortraitFirstRow;
        private int _monsterPortraitLastRow;
        private bool _monsterPortraitBusy;
        private bool _monsterPortraitComplete;
        private bool _monsterPortraitFailureReported;
        private bool _monsterPortraitCacheReported;
        private bool _monsterPortraitParkFailureReported;
        private int _monsterPortraitGeneration;

        // 可视范围只决定加载顺序，不决定请求是否有效或已生成图片的寿命。
        private bool PortraitRequestActive(int generation, MonsterPortraitRequest req) =>
            req.Preload ? PreloadRequestActive(generation) :
            generation == _monsterPortraitGeneration && _submenuKind == "monster" &&
            _submenu != null && !_submenu.isDisposed && _submenu.parent != null &&
            _shown && _home != null && UIManager.hasInstance && UIManager.inst.currentPanel == _home &&
            !req.Loader.isDisposed && (_monsterUseSnapshot || MonsterPortraitDistance(req) <= MonsterPortraitPreloadRows);

        private void SetMonsterPortraitViewport(int firstRow, int lastRow) {
            _monsterPortraitFirstRow = firstRow;
            _monsterPortraitLastRow = lastRow;
        }

        private int MonsterPortraitDistance(MonsterPortraitRequest req) {
            if (req.Row < _monsterPortraitFirstRow) return _monsterPortraitFirstRow - req.Row;
            if (req.Row > _monsterPortraitLastRow) return req.Row - _monsterPortraitLastRow;
            return 0;
        }

        private string? MonsterPortraitRosterPath => (_rootCompanion ?? this)._rosterStore?.FilePath;

        private void PrepareMonsterPortraitKey(MonsterPortraitRequest req) {
            if (!string.IsNullOrEmpty(req.CacheKey)) return;
            try {
                req.CacheKey = MonsterPortraitCache.Key(req.Skin);
                req.DiskEligible = true;
            } catch (Exception ex) {
                // 配置键读取异常时仍可在本次 Mod 会话按怪物 ID 复用，不能写入版本不明的磁盘缓存。
                req.CacheKey = "session|" + req.MonsterId;
                req.CacheIssue = "资源键读取失败：" + ex.Message;
            }
        }

        private static void BindMonsterPortraitImage(MonsterPortraitRequest req, SharedMonsterPortrait shared) {
            if (req.SharedImage != null) throw new InvalidOperationException("缩略图已经绑定");
            shared.Texture.AddRef(); // TextureLoader.Dispose 会释放它的外部纹理引用。
            try {
                req.Loader.texture = shared.Texture;
                req.SharedImage = shared;
                req.ImageBound = true;
                shared.Owners++;
            } catch {
                try { req.Loader.texture = null; } catch (Exception) { }
                shared.Texture.ReleaseRef();
                throw;
            }
        }

        private static void UnbindMonsterPortraitImage(MonsterPortraitRequest req) {
            if (!req.ImageBound || req.SharedImage == null) return;
            // GLoader.texture 的直接置空不会调用 FreeExternal；已经 Dispose 的 loader 则已释放引用。
            if (req.Loader != null && !req.Loader.isDisposed) {
                req.Loader.texture = null;
                req.SharedImage.Texture.ReleaseRef();
            }
            req.ImageBound = false;
        }

        private static void ReleaseSharedMonsterPortrait(MonsterPortraitRequest req) {
            SharedMonsterPortrait? shared = req.SharedImage;
            if (shared == null) return;
            try { UnbindMonsterPortraitImage(req); } catch (Exception) { }
            req.SharedImage = null;
            req.ImageBound = false;
            if (--shared.Owners == 0) CompanionIdlePortraitRenderer.Release(shared.Texture);
        }

        private bool TryShareMonsterPortraitImage(MonsterPortraitRequest req) {
            if (req.Ready || string.IsNullOrEmpty(req.CacheKey)) return false;
            foreach (MonsterPortraitRequest other in _monsterPortraitRequests) {
                if (ReferenceEquals(req, other) || other.CacheKey != req.CacheKey || other.SharedImage == null ||
                    !CompanionIdlePortraitRenderer.IsUsable(other.SharedImage.Texture)) continue;
                try {
                    BindMonsterPortraitImage(req, other.SharedImage);
                    req.CacheChecked = true;
                    req.Persisted = other.Persisted;
                    req.CacheIssue = other.CacheIssue;
                    req.CacheSource = "shared";
                    return true;
                } catch (Exception ex) { req.CacheIssue = "共享缩略图恢复失败：" + ex.Message; }
            }
            return false;
        }

        // 打开窗口时只准备资源键和回收过期资源，不同步读盘或生成 mip/上传纹理。
        private void PrimeMonsterPortraitCache() {
            if (!_monsterUseSnapshot || _submenuKind != "monster" || _submenu == null || _submenu.isDisposed || _submenu.parent == null)
                return;
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) PrepareMonsterPortraitKey(req);
            var valid = new HashSet<string>(StringComparer.Ordinal);
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) valid.Add(req.CacheKey);
            for (int i = MonsterPortraitSession.Count - 1; i >= 0; i--) {
                MonsterPortraitRequest old = MonsterPortraitSession[i];
                if (valid.Contains(old.CacheKey)) continue;
                ReleaseMonsterPortrait(old);
                MonsterPortraitSession.RemoveAt(i);
            }
        }

        // 在首页空闲时预热最前面的少量静态图片。只读已有缓存，不生成怪物、不截图，
        // 不要求等待预热完成；正在使用菜单、预加载或切换页面时立即停止调度。
        private void TickMonsterPortraitWarmup() {
            if (_gifCaptureInProgress) return;
            if (_slotIndex != 0 || _portraitTextureWorkUsed || !PreloadEnabled ||
                _portraitPreloadPanel != null || _portraitPreloadBusy || !_shown || _home == null ||
                _home.UIObject == null || _home.UIObject.isDisposed || !_home.UIObject.onStage ||
                _menu != null || _submenu != null || _monsterPortraitBusy || _animationLoading ||
                !UIManager.hasInstance || UIManager.inst.currentPanel != _home ||
                _otherCompanions.Exists(pet => pet._menu != null || pet._submenu != null || pet._monsterPortraitBusy || pet._animationLoading)) return;
            try {
                if (PortraitOfficialUiBusy(_home.UIObject)) return;
                string version = GameSettings.APP_VERSION + "|" + GameSettings.RES_VERSION + "|" +
                    GameSettings.HarmonyType + "|" + AddressableLabel.GetPlatformLabel();
                // 资源检查未结束（包括官方更新阶段）不抢占磁盘或 GPU。
                if (_portraitPreloadChecked != version) return;
                float now = Realtime();
                if (_portraitWarmVersion != version) {
                    _portraitWarmVersion = version;
                    _portraitWarmQueue.Clear(); _portraitWarmIndex = 0;
                    _portraitWarmNext = now + 1f;
                    _portraitWarmFailed = false;
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (MonsterInfoConfigure monster in AvailableMonsters()) {
                        var skin = MonsterSkin(monster);
                        if (skin == null) continue;
                        var req = new MonsterPortraitRequest { MonsterId = monster.Id, Skin = skin };
                        PrepareMonsterPortraitKey(req);
                        if (!req.DiskEligible || !keys.Add(req.CacheKey)) continue;
                        _portraitWarmQueue.Add(req);
                        if (_portraitWarmQueue.Count >= MonsterPortraitWarmLimit) break;
                    }
                    return;
                }
                if (_portraitWarmFailed || now < _portraitWarmNext || _portraitWarmIndex >= _portraitWarmQueue.Count) return;
                var next = _portraitWarmQueue[_portraitWarmIndex++];
                _portraitWarmNext = now + .08f;
                if (MonsterPortraitSession.Exists(old => old.CacheKey == next.CacheKey && old.Ready)) return;
                // 已经通过资源检查；损坏/缺失文件留给正常列表重试，不在预热阶段生成。
                _portraitTextureWorkUsed = true;
                var pixels = MonsterPortraitCache.Read(next.CacheKey, MonsterPortraitRosterPath, out _);
                if (pixels == null) return;
                var image = CompanionIdlePortraitRenderer.CreateImage(pixels, out _);
                if (image == null) return;
                try {
                    next.SharedImage = new SharedMonsterPortrait(image) { Owners = 1 };
                    next.CacheChecked = next.Persisted = true;
                    next.CacheSource = "memory";
                    MonsterPortraitSession.Add(next);
                } catch (Exception) {
                    // 缓存所有权尚未成功转交。
                    next.SharedImage = null;
                    CompanionIdlePortraitRenderer.Release(image);
                    throw;
                }
            } catch (Exception ex) {
                _portraitWarmFailed = true;
                SdkLog.Warn("StarCompanion", "怪物图片预热暂不可用，打开列表时继续读取：" + ex.Message);
            }
        }

        private void PumpMonsterPortraitQueue() {
            if (_gifCaptureInProgress) return;
            var preloadOwner = _rootCompanion ?? this;
            if (preloadOwner._portraitPreloadStarted || preloadOwner._portraitPreloadBusy) return;
            if (!_monsterUseSnapshot) { PumpFrozenMonsterPortraitQueue(); return; }
            if (_monsterPortraitComplete || _monsterPortraitRequests.Count == 0 ||
                _submenuKind != "monster" || _submenu == null || _submenu.isDisposed ||
                _submenu.parent == null || !_shown || _home == null || !UIManager.hasInstance ||
                UIManager.inst.currentPanel != _home || preloadOwner._portraitTextureWorkUsed) return;

            // 每帧优先处理最接近可视范围的一个任务。会话命中只绑定纹理；磁盘命中则读取并上传一张。
            MonsterPortraitRequest? next = null;
            int bestDistance = int.MaxValue;
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (req.Ready || req.CacheChecked || !PortraitRequestActive(_monsterPortraitGeneration, req)) continue;
                int distance = MonsterPortraitDistance(req);
                if (next == null || distance < bestDistance) { next = req; bestDistance = distance; }
            }
            if (next != null) {
                preloadOwner._portraitTextureWorkUsed = true;
                PrepareMonsterPortraitKey(next);
                if (!TryRestoreMonsterPortraitSession(next)) CheckMonsterPortraitDisk(next);
                return;
            }
            if (_monsterPortraitBusy) return;
            float now = Realtime();
            MonsterPortraitRequest? generate = null;
            bestDistance = int.MaxValue;
            bool pending = false;
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (!PortraitRequestActive(_monsterPortraitGeneration, req) || req.Ready) continue;
                // 磁盘缺失时同资源的其他请求仍可在第一张生成完成后共享。
                if (TryShareMonsterPortraitImage(req)) {
                    preloadOwner._portraitTextureWorkUsed = true;
                    return;
                }
                if (req.Attempts >= MonsterPortraitMaxAttempts) continue;
                pending = true;
                if (!req.CacheChecked || now < req.RetryAt) continue;
                int distance = MonsterPortraitDistance(req);
                if (generate == null || distance < bestDistance ||
                    (distance == bestDistance && req.Attempts < generate.Attempts)) {
                    generate = req; bestDistance = distance;
                }
            }
            if (generate != null) {
                preloadOwner._portraitTextureWorkUsed = true;
                _monsterPortraitBusy = true;
                LoadMonsterIdlePortraitAsync(_monsterPortraitGeneration, generate).Forget();
            } else if (!pending) {
                _monsterPortraitComplete = true;
                ReportMonsterPortraitFailures();
                ReportMonsterPortraitCache();
            }
        }

        private void PumpFrozenMonsterPortraitQueue() {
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

        private bool TryRestoreMonsterPortraitSession(MonsterPortraitRequest req) {
            if (string.IsNullOrEmpty(req.CacheKey)) return false;
            if (TryShareMonsterPortraitImage(req)) return true;
            for (int i = MonsterPortraitSession.Count - 1; i >= 0; i--) {
                MonsterPortraitRequest old = MonsterPortraitSession[i];
                if (old.CacheKey != req.CacheKey) continue;
                MonsterPortraitSession.RemoveAt(i);
                try {
                    if (old.Image != null && CompanionIdlePortraitRenderer.IsUsable(old.Image)) {
                        BindMonsterPortraitImage(req, old.SharedImage!);
                    } else if (old.Pose != null && old.FrozenGraph != null &&
                        CompanionIdlePortraitRenderer.ReattachFrozenPose(old.Pose, old.FrozenGraph, req.Loader)) {
                        req.Pose = old.Pose; req.FrozenGraph = old.FrozenGraph;
                        req.Prefab = old.Prefab; req.Role = old.Role; req.Idle = old.Idle;
                        req.HasPrefab = old.HasPrefab; req.HasRole = old.HasRole; req.HasIdle = old.HasIdle;
                        old.Pose = null; old.FrozenGraph = null;
                        old.HasPrefab = old.HasRole = old.HasIdle = false;
                    }
                    if (req.Ready) {
                        req.Persisted = old.Persisted;
                        req.CacheIssue = old.CacheIssue;
                        req.CacheChecked = true;
                        req.CacheSource = "memory";
                        return true;
                    }
                } catch (Exception ex) {
                    req.CacheIssue = "内存缓存恢复失败：" + ex.Message;
                    try { req.Loader.texture = null; req.Loader.visible = true; } catch (Exception) { }
                } finally { ReleaseMonsterPortrait(old); }
                break;
            }
            return false;
        }

        private void CheckMonsterPortraitDisk(MonsterPortraitRequest req) {
            if (req.CacheChecked || req.Ready) return;
            if (TryShareMonsterPortraitImage(req)) return;
            req.CacheChecked = true;
            if (!req.DiskEligible) return;
            NTexture? image = null;
            try {
                MonsterPortraitCache.Pixels? pixels = MonsterPortraitCache.Read(req.CacheKey,
                    MonsterPortraitRosterPath, out string error);
                bool persisted = pixels != null;
                if (pixels == null) {
                    // 旧缓存按 ID 存储，任一共享资源的旧图片都可以无损迁移。
                    foreach (MonsterPortraitRequest other in _monsterPortraitRequests) {
                        if (other.CacheKey != req.CacheKey) continue;
                        pixels = MonsterPortraitCache.Read(MonsterPortraitCache.LegacyKey(other.MonsterId, other.Skin),
                            MonsterPortraitRosterPath, out string legacyError);
                        if (pixels == null) {
                            if (string.IsNullOrEmpty(error)) error = legacyError;
                            continue;
                        }
                        persisted = MonsterPortraitCache.Write(req.CacheKey, MonsterPortraitRosterPath, pixels, out error);
                        break;
                    }
                }
                if (pixels == null) {
                    if (!string.IsNullOrEmpty(error)) req.CacheIssue = error;
                    // 相同资源不必重复检查同一批旧文件；生成队列仍会在成功后共享结果。
                    foreach (MonsterPortraitRequest other in _monsterPortraitRequests)
                        if (other.CacheKey == req.CacheKey) other.CacheChecked = true;
                    return;
                }
                image = CompanionIdlePortraitRenderer.CreateImage(pixels, out string uploadError);
                if (image == null) { req.CacheIssue = "磁盘图片纹理恢复失败：" + uploadError; return; }
                BindMonsterPortraitImage(req, new SharedMonsterPortrait(image));
                image = null;
                req.Persisted = persisted;
                req.CacheIssue = error;
                req.CacheSource = "disk";
            } catch (Exception ex) {
                req.CacheIssue = "磁盘图片恢复失败：" + ex.Message;
                try { req.Loader.texture = null; } catch (Exception) { }
            } finally { if (image != null) CompanionIdlePortraitRenderer.Release(image); }
        }

        private async UniTask<bool> TryPortraitClips(int generation, MonsterPortraitRequest req,
            CompanionIdlePortraitRenderer.FrozenPose pose, IEnumerable<AnimationClip> clips) {
            var tried = new HashSet<AnimationClip>();
            foreach (AnimationClip clip in clips) {
                if (!tried.Add(clip)) continue;
                // 优先取待机循环中间，避开尚未显示部件的第 0 帧。
                foreach (float fraction in new[] { .25f, .5f, .08f }) {
                    if (!PortraitRequestActive(generation, req)) return false;
                    if (await pose.SetClip(clip, fraction, () => PortraitRequestActive(generation, req))) return true;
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
            if (!PortraitRequestActive(generation, req)) return false;
            CharacterAsset? characterAsset = asset as CharacterAsset;
            RuntimeAnimatorController? controller = characterAsset != null ? characterAsset.animationController :
                asset as RuntimeAnimatorController;
            string controllerError = "缺少动画控制器";
            if (controller != null) {
                if (await pose.SetIdleState(controller, .25f, () => PortraitRequestActive(generation, req))) return true;
                controllerError = pose.LastFailure;
            }
            if (!PortraitRequestActive(generation, req)) return false;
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

        private async UniTask<bool> TryPrepareFrozenPortraitAsset(int generation, MonsterPortraitRequest req,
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
                        prepared = (req.Preload || _monsterUseSnapshot) ? await TryPreparePortraitAsset(generation, req, pose, roleAsset, false) :
                            await TryPrepareFrozenPortraitAsset(generation, req, pose, roleAsset, false);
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
                            prepared = (req.Preload || _monsterUseSnapshot) ? await TryPreparePortraitAsset(generation, req, pose, idle.Result, true) :
                                await TryPrepareFrozenPortraitAsset(generation, req, pose, idle.Result, true);
                            if (!prepared) idleError = pose.LastFailure;
                        } else idleError = "加载状态=" + idle.Status;
                    } catch (Exception ex) { idleError = "加载/采样失败：" + ex.Message; }
                }
                if (!PortraitRequestActive(generation, req)) return;
                if (!prepared) throw new InvalidOperationException("未得到完整待机姿态；角色资源[" +
                    roleError + "]；独立 Idle[" + idleError + "]");

                if (!req.Preload && !_monsterUseSnapshot) {
                    if (!CompanionIdlePortraitRenderer.AttachFrozenPose(pose, req.Loader, out attachedGraph))
                        throw new InvalidOperationException("冻结待机姿态显示失败");
                    req.Pose = pose; req.FrozenGraph = attachedGraph;
                    req.Attempts = 0; req.LastError = "";
                    req.Prefab = prefab; req.Role = role; req.Idle = idle;
                    req.HasPrefab = hasPrefab; req.HasRole = hasRole; req.HasIdle = hasIdle;
                    hasPrefab = hasRole = hasIdle = false;
                    pose = null; attachedGraph = null;
                    return;
                }

                // 使用独立 URP 相机按正常帧渲染，避免共用默认 CaptureCamera 的全透明结果。
                var capture = await CompanionIdlePortraitRenderer.CaptureAsync(pose,
                    () => PortraitRequestActive(generation, req), createImage: !req.Preload);
                NTexture? image = capture.Image;
                MonsterPortraitCache.Pixels? pixels = capture.Pixels;
                string captureError = capture.Reason;
                if (!PortraitRequestActive(generation, req)) {
                    if (image != null) CompanionIdlePortraitRenderer.Release(image);
                    return;
                }
                // 登录前只写像素，不创建/保留供 UI 使用的 NTexture 或冻结实例。
                if (req.Preload) {
                    if (image != null) CompanionIdlePortraitRenderer.Release(image);
                    SaveMonsterPortraitPixels(req, pixels, captureError);
                    if (!req.Persisted) throw new InvalidOperationException(req.CacheIssue);
                    return;
                }
                if (image != null) {
                    try {
                        BindMonsterPortraitImage(req, new SharedMonsterPortrait(image));
                    } catch (Exception) {
                        try { req.Loader.texture = null; } catch (Exception) { }
                        CompanionIdlePortraitRenderer.Release(image);
                        throw;
                    }
                    // 是否落盘取决于最终像素是否有效，而不是当前 NTexture 使用哪一种底层纹理。
                    SaveMonsterPortraitPixels(req, pixels, captureError);
                    req.CacheSource = "generated";
                    return;
                }

                // 静态图无法生成或上传时保留已验证可显示的完整冻结姿态。
                // 不再对已挂入列表（可能被裁剪）的对象重复使用同一个截图相机。
                if (!CompanionIdlePortraitRenderer.AttachFrozenPose(pose, req.Loader, out attachedGraph))
                    throw new InvalidOperationException("冻结姿态显示失败；" + captureError);
                req.Pose = pose;
                req.FrozenGraph = attachedGraph;
                SaveMonsterPortraitPixels(req, pixels, captureError);
                req.CacheSource = "generated";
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
                try { if (pose != null) pose.Dispose(attachedGraph); } catch (Exception) { }
                try { CompanionUnityCalls.Destroy(copy); } catch (Exception) { }
                if (hasIdle) { try { Addressables.Release(idle); } catch (Exception) { } }
                if (hasRole) { try { Addressables.Release(role); } catch (Exception) { } }
                if (hasPrefab) { try { Addressables.Release(prefab); } catch (Exception) { } }
                if (req.Preload) _portraitPreloadBusy = false;
                else _monsterPortraitBusy = false;
            }
        }

        private void SaveMonsterPortraitPixels(MonsterPortraitRequest req,
            MonsterPortraitCache.Pixels? pixels, string captureError) {
            if (pixels == null) {
                req.CacheIssue = string.IsNullOrEmpty(captureError) ? "没有可保存的静态像素" : captureError;
                return;
            }
            if (!req.DiskEligible) return;
            try {
                req.Persisted = MonsterPortraitCache.Write(req.CacheKey, MonsterPortraitRosterPath, pixels, out string error);
                req.CacheIssue = req.Persisted ? captureError : error;
            } catch (Exception ex) { req.CacheIssue = "缓存写入异常：" + ex.Message; }
        }

        private static void ReleaseMonsterPortrait(MonsterPortraitRequest req) {
            ReleaseSharedMonsterPortrait(req);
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

        // 正常加载、备用显示、首次失败后重试均不逐条输出。只有最终失败才汇总一次，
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

        // 仅在发生实际磁盘读取/新生成时汇总一次，纯内存重开不输出任何日志。
        // 分别统计可显示与真正落盘的数量，不能把冻结模型误报为磁盘图片。
        private void ReportMonsterPortraitCache() {
            if (_monsterPortraitCacheReported) return;
            int memory = 0, disk = 0, generated = 0, ready = 0, frozen = 0;
            var persistedKeys = new HashSet<string>(StringComparer.Ordinal);
            var readyKeys = new HashSet<string>(StringComparer.Ordinal);
            var examples = new List<string>();
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (!req.Ready) continue;
                ready++;
                if (req.CacheSource == "memory" || req.CacheSource == "shared") memory++;
                else if (req.CacheSource == "disk") disk++;
                else if (req.CacheSource == "generated") generated++;
                readyKeys.Add(req.CacheKey);
                if (req.Persisted) persistedKeys.Add(req.CacheKey);
                if (req.Pose != null) frozen++;
                if ((!req.Persisted || !string.IsNullOrEmpty(req.CacheIssue)) && examples.Count < 3)
                    examples.Add("怪物 " + req.MonsterId + "：" + req.CacheIssue);
            }
            if (disk + generated == 0) return;
            _monsterPortraitCacheReported = true;
            string directory;
            try { directory = MonsterPortraitCache.CacheDirectory(MonsterPortraitRosterPath); }
            catch (Exception ex) { directory = "不可用：" + ex.Message; }
            string message = "怪物缩略图缓存：显示 " + ready + "/" + _monsterPortraitRequests.Count +
                "，内存 " + memory + "，磁盘读取 " + disk + "，本次生成 " + generated +
                "，已落盘资源 " + persistedKeys.Count + "/" + readyKeys.Count + "，冻结模型 " + frozen + "；目录=" + directory;
            if (persistedKeys.Count < readyKeys.Count || examples.Count > 0)
                SdkLog.Warn("StarCompanion", message + "；兼容回退示例：" + string.Join(" | ", examples));
            else SdkLog.Info("StarCompanion", message);
        }

        private bool ParkMonsterPortrait(MonsterPortraitRequest req) {
            if (!req.Ready || string.IsNullOrEmpty(req.CacheKey)) return false;
            try {
                if (req.Image != null) {
                    if (!CompanionIdlePortraitRenderer.IsUsable(req.Image)) return false;
                    // 已有同资源的静态缓存时，让此卡片释放自己的引用即可。
                    if (MonsterPortraitSession.Exists(old => old.CacheKey == req.CacheKey &&
                        old.Image != null && CompanionIdlePortraitRenderer.IsUsable(old.Image))) return false;
                    UnbindMonsterPortraitImage(req);
                } else {
                    if (MonsterPortraitSession.Exists(old => old.CacheKey == req.CacheKey &&
                        old.Image != null && CompanionIdlePortraitRenderer.IsUsable(old.Image))) return false;
                    if (req.Pose == null || req.FrozenGraph == null ||
                        !CompanionIdlePortraitRenderer.ParkFrozenPose(req.Pose, req.FrozenGraph)) return false;
                }
                req.Loader = null!; // 缓存不得保留已关闭的卡片或窗口引用。
                for (int i = MonsterPortraitSession.Count - 1; i >= 0; i--) {
                    if (MonsterPortraitSession[i].CacheKey != req.CacheKey) continue;
                    ReleaseMonsterPortrait(MonsterPortraitSession[i]);
                    MonsterPortraitSession.RemoveAt(i);
                }
                MonsterPortraitSession.Add(req);
                return true;
            } catch (Exception) { return false; }
        }

        private void ClearMonsterPortraitSession() {
            if (_slotIndex != 0) return;
            foreach (MonsterPortraitRequest req in MonsterPortraitSession) ReleaseMonsterPortrait(req);
            MonsterPortraitSession.Clear();
            _monsterPortraitParkFailureReported = false;
            _portraitWarmQueue.Clear();
            _portraitWarmVersion = "";
            _portraitWarmIndex = 0;
        }

        private void ReleaseMonsterPortraits() {
            ReportMonsterPortraitFailures();
            if (_monsterUseSnapshot) ReportMonsterPortraitCache();
            _monsterPortraitGeneration++;
            _monsterPortraitComplete = false;
            _monsterPortraitFailureReported = false;
            _monsterPortraitCacheReported = false;
            _monsterPortraitFirstRow = _monsterPortraitLastRow = 0;
            int parkFailed = 0;
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (_monsterUseSnapshot && ParkMonsterPortrait(req)) continue;
                if (_monsterUseSnapshot && req.Ready && !req.Persisted &&
                    !MonsterPortraitSession.Exists(old => old.CacheKey == req.CacheKey && old.Image != null)) parkFailed++;
                ReleaseMonsterPortrait(req);
            }
            if (parkFailed > 0 && !_monsterPortraitParkFailureReported) {
                _monsterPortraitParkFailureReported = true;
                SdkLog.Warn("StarCompanion", "怪物会话缓存：" + parkFailed +
                    " 项无法安全保留冻结状态，且没有磁盘图片；下次需要重新生成。");
            }
            _monsterPortraitRequests.Clear();
        }
    }
}
