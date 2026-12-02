#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Mods;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
        // 桌宠列表由持久化 Profile 集合决定，不再使用固定数量的配置槽位。
        private readonly int _slotIndex;
        private readonly CompanionService? _rootCompanion;
        private readonly List<CompanionService> _otherCompanions = new List<CompanionService>();
        private CompanionRosterStore? _rosterStore;
        private CompanionRosterStore.Profile? _profile;
        private int _companionCount = 1;
        private bool _rebuildAdditionalCompanions;

        private CompanionService(ModBase owner, int slotIndex, CompanionService root) {
            _owner = owner;
            _slotIndex = slotIndex;
            _rootCompanion = root;
            if (root._rosterStore != null && slotIndex < root._rosterStore.Profiles.Count)
                _profile = root._rosterStore.Profiles[slotIndex];
        }

        private bool IsMultipleCompanionsVisible() =>
            (_rootCompanion ?? this)._companionCount > 1;

        private void PersistProfile(Action<CompanionRosterStore.Profile> edit) {
            CompanionService root = _rootCompanion ?? this;
            if (_profile == null || root._rosterStore == null) return;
            edit(_profile);
            root._rosterStore.Save();
        }

        private void TickAdditionalCompanions() {
            if (_slotIndex != 0 || _rosterStore == null) return;
            int target = Math.Max(1, _rosterStore.Profiles.Count);
            _companionCount = target;
            while (_otherCompanions.Count > target - 1) {
                int last = _otherCompanions.Count - 1;
                CompanionService old = _otherCompanions[last];
                _otherCompanions.RemoveAt(last);
                old.Dispose();
            }
            // 分帧创建以避免一次恢复大量桌宠使首页卡顿；此处不是数量上限。
            int created = 0;
            while (_otherCompanions.Count < target - 1 && created++ < 4) {
                int index = _otherCompanions.Count + 1;
                var added = new CompanionService(_owner, index, this);
                _otherCompanions.Add(added);
            }
            foreach (CompanionService companion in _otherCompanions)
                companion.TickSingle();
            TryPlayHomeLinkageVoice();
        }

        private void ChangeCompanionCount(int delta) {
            CompanionService root = _rootCompanion ?? this;
            CompanionRosterStore? store = root._rosterStore;
            if (store == null || delta == 0) return;
            if (delta < 0 && store.Profiles.Count <= 1) return;
            root.OnHomeRosterChanged();
            if (delta > 0) {
                var profile = new CompanionRosterStore.Profile();
                store.Profiles.Add(profile);
                if (root._home != null && UI.UIManager.hasInstance &&
                    ReferenceEquals(UI.UIManager.inst.currentPanel, root._home)) {
                    root._addedEntranceHome = root._home;
                    root._addedEntranceProfiles.Add(profile.Id);
                }
            } else {
                root._addedEntranceProfiles.Remove(store.Profiles[store.Profiles.Count - 1].Id);
                store.Profiles.RemoveAt(store.Profiles.Count - 1);
            }
            root._companionCount = store.Profiles.Count;
            store.Save();
            CloseMenu();
        }

        private void RemoveThisCompanion() {
            if (_slotIndex == 0) return;
            CompanionService root = _rootCompanion ?? this;
            CompanionRosterStore? store = root._rosterStore;
            if (store == null || store.Profiles.Count <= 1 || _profile == null) return;
            int index = store.Profiles.FindIndex(p => p.Id == _profile.Id);
            if (index < 1) return;
            root.OnHomeRosterChanged();
            root._addedEntranceProfiles.Remove(_profile.Id);
            store.Profiles.RemoveAt(index);
            root._companionCount = store.Profiles.Count;
            store.Save();
            // 其他桌宠的 Profile.Id 和内容保持不变，不再逐项复制配置键。
            root._rebuildAdditionalCompanions = true;
            CloseMenu();
        }

        private void RebuildAdditionalCompanionsIfNeeded() {
            if (!_rebuildAdditionalCompanions || _slotIndex != 0) return;
            _rebuildAdditionalCompanions = false;
            foreach (CompanionService pet in _otherCompanions) pet.Dispose();
            _otherCompanions.Clear();
        }

        private void CloseOtherCompanionMenus() {
            CompanionService root = _rootCompanion ?? this;
            if (root != this) root.CloseMenu();
            foreach (CompanionService companion in root._otherCompanions)
                if (companion != this) companion.CloseMenu();
        }

        private void DetachAdditionalCompanions() {
            if (_slotIndex != 0) return;
            foreach (CompanionService pet in _otherCompanions) pet.Detach();
        }

        private void ApplyVoiceToAllCompanions(bool enabled) {
            CompanionService root = _rootCompanion ?? this;
            root.ApplyVoiceLocally(enabled);
            foreach (CompanionService pet in root._otherCompanions)
                pet.ApplyVoiceLocally(enabled);
        }

        private void ApplyVoiceLocally(bool enabled) {
            if (_voiceEnabled == enabled) return;
            _voiceEnabled = enabled;
            if (!enabled) ResetVoiceForSelection();
            SyncAnimationSoundFilter();
        }
    }
}
