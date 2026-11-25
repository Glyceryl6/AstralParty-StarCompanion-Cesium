#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Logging;
using Core;
using Core.Unit;
using Cysharp.Threading.Tasks;
using FairyGUI;
using GameLogic;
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
            internal bool Failed;
            internal NTexture? Image;
        }

        private readonly List<MonsterPortraitRequest> _monsterPortraitRequests =
            new List<MonsterPortraitRequest>();
        private readonly Queue<MonsterPortraitRequest> _monsterPortraitQueue =
            new Queue<MonsterPortraitRequest>();
        private int _monsterPortraitFirstRow;
        private int _monsterPortraitLastRow;
        private bool _monsterPortraitBusy;
        private int _monsterPortraitGeneration;

        private void QueueVisibleMonsterPortraits(int firstRow, int lastRow) {
            _monsterPortraitFirstRow = firstRow;
            _monsterPortraitLastRow = lastRow;
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (req.Loader.isDisposed) continue;
                bool visible = req.Row >= firstRow && req.Row <= lastRow;
                if (!visible && req.Image != null) {
                    // 滚出可视区域时释放 CPU/GPU 缩略图，列表再滚回来时重新生成。
                    req.Loader.texture = null;
                    CompanionIdlePortraitRenderer.Release(req.Image);
                    req.Image = null;
                    req.Queued = false;
                }
                if (!visible) { req.Failed = false; continue; }
                if (req.Queued || req.Failed) continue;
                req.Queued = true;
                _monsterPortraitQueue.Enqueue(req);
            }
        }

        private void PumpMonsterPortraitQueue() {
            if (_monsterPortraitBusy || _submenuKind != "monster" ||
                _submenu == null || _submenu.isDisposed) return;
            while (_monsterPortraitQueue.Count > 0) {
                MonsterPortraitRequest req = _monsterPortraitQueue.Dequeue();
                if (req.Loader.isDisposed || req.Row < _monsterPortraitFirstRow ||
                    req.Row > _monsterPortraitLastRow) {
                    req.Queued = false;
                    continue;
                }
                _monsterPortraitBusy = true;
                LoadMonsterIdlePortraitAsync(_monsterPortraitGeneration, req).Forget();
                return;
            }
        }

        private async UniTaskVoid LoadMonsterIdlePortraitAsync(int generation,
            MonsterPortraitRequest req) {
            AsyncOperationHandle<UnityEngine.Object> prefab = default;
            AsyncOperationHandle<object> role = default;
            bool hasPrefab = false, hasRole = false;
            GameObject? copy = null;
            try {
                prefab = await AddressableHelper.LoadAssetAsync<UnityEngine.Object>(
                    "ExternalAnimationInstance");
                hasPrefab = true;
                if (generation != _monsterPortraitGeneration) return;
                string key = req.Skin.GetCharacterLabel() + "_" + AddressableLabel.GetPlatformLabel();
                role = await AddressableHelper.LoadAssetAsync<object>(key);
                hasRole = true;
                if (generation != _monsterPortraitGeneration || req.Loader.isDisposed) return;
                CharacterAsset? asset = role.Result as CharacterAsset;
                GameObject? source = prefab.Result as GameObject;
                if (asset?.animationController == null || source == null)
                    throw new InvalidOperationException("缺少怪物预览资源或动作控制器");
                copy = CompanionUnityCalls.Instantiate(source);
                if (copy == null) throw new InvalidOperationException("无法创建怪物预览实例");
                CharacterAnimator? character = CompanionUnityCalls.Character(copy);
                if (character?.animator == null ||
                    !CompanionUnityCalls.SetController(character.animator, asset.animationController) ||
                    !CompanionUnityCalls.Rebind(character.animator))
                    throw new InvalidOperationException("怪物动作控制器初始化失败");
                AnimationClip? idle = null;
                foreach (AnimationClip clip in CompanionUnityCalls.Clips(character.animator)) {
                    string name = clip == null ? "" : CompanionUnityCalls.Name(clip);
                    if (name.Equals("Idle", StringComparison.OrdinalIgnoreCase)) {
                        idle = clip;
                        break;
                    }
                    if (idle == null && (name.StartsWith("Idle", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Stand", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("Stand_", StringComparison.OrdinalIgnoreCase))) idle = clip;
                }
                character.defaultAnimationScale = req.Skin.SkinScale.Count > 0 ?
                    req.Skin.SkinScale[0] * 4f : 4f;
                // 动画由多个精灵部件组成，不能再取单个 SpriteRenderer.sprite。
                NTexture? image = CompanionIdlePortraitRenderer.Capture(copy, character.animator, idle);
                if (image == null) throw new InvalidOperationException("未取得可见的完整待机画面");
                if (generation != _monsterPortraitGeneration || req.Loader.isDisposed ||
                    req.Row < _monsterPortraitFirstRow || req.Row > _monsterPortraitLastRow) {
                    CompanionIdlePortraitRenderer.Release(image);
                    req.Queued = false;
                    return;
                }
                try {
                    req.Loader.texture = image;
                    req.Image = image;
                } catch (Exception) {
                    CompanionIdlePortraitRenderer.Release(image);
                    throw;
                }
            } catch (Exception ex) {
                if (generation == _monsterPortraitGeneration && !req.Loader.isDisposed) {
                    req.Failed = req.Row >= _monsterPortraitFirstRow && req.Row <= _monsterPortraitLastRow;
                    SdkLog.Warn("StarCompanion", "怪物 " + req.MonsterId + " 待机缩略图生成失败：" + ex.Message);
                }
            } finally {
                // 成功的请求保持 Queued，失败的请求离开可视区后允许再尝试。
                if (req.Image == null) req.Queued = false;
                CompanionUnityCalls.Destroy(copy);
                if (hasRole) { try { Addressables.Release(role); } catch (Exception) { } }
                if (hasPrefab) { try { Addressables.Release(prefab); } catch (Exception) { } }
                _monsterPortraitBusy = false;
            }
        }

        private void ReleaseMonsterPortraits() {
            _monsterPortraitGeneration++;
            _monsterPortraitQueue.Clear();
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (req.Loader != null && !req.Loader.isDisposed) req.Loader.texture = null;
                if (req.Image != null) CompanionIdlePortraitRenderer.Release(req.Image);
                req.Image = null;
            }
            _monsterPortraitRequests.Clear();
        }
    }
}
