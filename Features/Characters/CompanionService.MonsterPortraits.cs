#nullable enable
using System;
using System.Collections.Generic;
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
        }

        private readonly List<MonsterPortraitRequest> _monsterPortraitRequests =
            new List<MonsterPortraitRequest>();
        private readonly Queue<MonsterPortraitRequest> _monsterPortraitQueue =
            new Queue<MonsterPortraitRequest>();
        // 精灵可能引用 Addressables 的图集；窗口关闭前持有对应资源句柄。
        private readonly List<AsyncOperationHandle<object>> _monsterPortraitAssets =
            new List<AsyncOperationHandle<object>>();
        private bool _monsterPortraitBusy;
        private int _monsterPortraitGeneration;

        private void QueueVisibleMonsterPortraits(int firstRow, int lastRow) {
            foreach (MonsterPortraitRequest req in _monsterPortraitRequests) {
                if (req.Queued || req.Loader.isDisposed || req.Row < firstRow || req.Row > lastRow)
                    continue;
                req.Queued = true;
                _monsterPortraitQueue.Enqueue(req);
            }
        }

        private void PumpMonsterPortraitQueue() {
            if (_monsterPortraitBusy || _submenuKind != "monster" ||
                _submenu == null || _submenu.isDisposed || _monsterPortraitQueue.Count == 0)
                return;
            MonsterPortraitRequest req = _monsterPortraitQueue.Dequeue();
            if (req.Loader.isDisposed) return;
            _monsterPortraitBusy = true;
            LoadMonsterIdlePortraitAsync(_monsterPortraitGeneration, req).Forget();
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
                if (asset?.animationController == null || source == null) return;
                copy = CompanionUnityCalls.Instantiate(source);
                if (copy == null) return;
                CharacterAnimator? character = CompanionUnityCalls.Character(copy);
                if (character?.animator == null ||
                    !CompanionUnityCalls.SetController(character.animator, asset.animationController) ||
                    !CompanionUnityCalls.Rebind(character.animator)) return;
                AnimationClip? idle = null;
                foreach (AnimationClip clip in CompanionUnityCalls.Clips(character.animator)) {
                    string name = clip == null ? "" : CompanionUnityCalls.Name(clip);
                    if (name.Equals("Idle", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("Idle_", StringComparison.OrdinalIgnoreCase)) {
                        idle = clip;
                        break;
                    }
                }
                if (idle == null) return;
                Sprite? sprite = CompanionUnityCalls.SampleIdleSprite(copy, idle);
                if (sprite == null) return;
                NTexture? image = CompanionUnityCalls.SpriteTexture(sprite);
                if (image == null || generation != _monsterPortraitGeneration ||
                    req.Loader.isDisposed) return;
                // 保持 Sprite 所在角色图集引用直到列表关闭；不拥有游戏图集的销毁权。
                req.Loader.texture = image;
                _monsterPortraitAssets.Add(role);
                hasRole = false;
            } catch (Exception) {
                // 单个限时活动怪物没有标准 Idle 精灵时，保留名称与空图片位。
            } finally {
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
            }
            _monsterPortraitRequests.Clear();
            foreach (AsyncOperationHandle<object> asset in _monsterPortraitAssets) {
                try { Addressables.Release(asset); } catch (Exception) { }
            }
            _monsterPortraitAssets.Clear();
        }
    }
}
