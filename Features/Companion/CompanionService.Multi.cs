#nullable enable
using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Mods;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private const int MaxCompanionCount = 4;
        private readonly int _slotIndex;
        private readonly CompanionService? _rootCompanion;
        private readonly List<CompanionService> _otherCompanions = new List<CompanionService>();
        private int _companionCount = 1;
        private int _pendingNewSlotEntrance = -1;
        private bool _permitNewEntranceVoice;

        private CompanionService(ModBase owner, int slotIndex, CompanionService root) {
            _owner = owner;
            _slotIndex = slotIndex;
            _rootCompanion = root;
        }

        private string SlotKey(string field) => _slotIndex == 0 ?
            "companion." + field : "companion.slot" + _slotIndex + "." + field;

        private string IndexedKey(int index, string field) => index == 0 ?
            "companion." + field : "companion.slot" + index + "." + field;

        private bool IsMultipleCompanionsVisible() =>
            (_rootCompanion ?? this)._companionCount > 1;

        private void TickAdditionalCompanions() {
            if (_slotIndex != 0) return;
            int target = Math.Max(1, Math.Min(MaxCompanionCount, _companionCount));
            while (_otherCompanions.Count > target - 1) {
                int index = _otherCompanions.Count - 1;
                CompanionService old = _otherCompanions[index];
                _otherCompanions.RemoveAt(index);
                old.Dispose();
            }
            while (_otherCompanions.Count < target - 1) {
                int index = _otherCompanions.Count + 1;
                var added = new CompanionService(_owner, index, this);
                if (_pendingNewSlotEntrance == index) {
                    added._permitNewEntranceVoice = true;
                    _pendingNewSlotEntrance = -1;
                }
                _otherCompanions.Add(added);
            }
            foreach (CompanionService companion in _otherCompanions)
                companion.TickSingle();
            TryPlayHomeLinkageVoice();
        }

        private void ChangeCompanionCount(int delta) {
            CompanionService root = _rootCompanion ?? this;
            int count = Math.Max(1, Math.Min(MaxCompanionCount, root._companionCount + delta));
            if (root._companionCount == count) return;
            root.OnHomeRosterChanged();
            // 仅用户在首页按「增加桌宠」时允许新桌宠单独播一条入场语音。
            // 已保存的多桌宠重新进入首页绝不使用此例外。
            root._pendingNewSlotEntrance = delta > 0 && root._home != null ? count - 1 : -1;
            root._companionCount = count;
            root.SaveCompanionCount();
            CloseMenu();
            // 在下一次更新时增删实例，避免在当前鼠标事件中释放按钮节点。
        }

        private void RemoveThisCompanion() {
            if (_slotIndex == 0) return;
            CompanionService root = _rootCompanion ?? this;
            int count = root._companionCount;
            if (count <= 1) return;
            try {
                if (root._config != null) {
                    // 删除中间实例时，将后续角色、皮肤和位置整体前移。
                    string[] fields = { "heroId", "skinId", "positionX", "positionY",
                        "positionVisualX", "positionVisualY", "scalePercent" };
                    foreach (string field in fields) {
                        for (int i = _slotIndex; i < count - 1; i++) {
                            int currentValue = root._config.GetInt(root.IndexedKey(i + 1, field), -1);
                            root._config.Set(root.IndexedKey(i, field), currentValue);
                        }
                    }
                    for (int i = _slotIndex; i < count - 1; i++) {
                        bool voice = root._config.GetBool(root.VoiceKeyForSlot(i + 1), true);
                        root._config.Set(root.VoiceKeyForSlot(i), voice);
                    }
                    for (int i = _slotIndex; i < count - 1; i++) {
                        bool face = root._config.GetBool(root.IndexedKey(i + 1, "faceLeft"), false);
                        root._config.Set(root.IndexedKey(i, "faceLeft"), face);
                    }
                }
            } catch (Exception) { /* 即使无法保留配置，也应能够移除额外桌宠。 */ }
            root.OnHomeRosterChanged();
            root._companionCount = count - 1;
            root.SaveCompanionCount();
            // 强制在下一次更新重建次要实例，以便应用移动后的配置。
            root._rebuildAdditionalCompanions = true;
            CloseMenu();
        }

        private bool _rebuildAdditionalCompanions;
        private void RebuildAdditionalCompanionsIfNeeded() {
            if (!_rebuildAdditionalCompanions || _slotIndex != 0) return;
            _rebuildAdditionalCompanions = false;
            foreach (CompanionService pet in _otherCompanions) pet.Dispose();
            _otherCompanions.Clear();
        }

        private void SaveCompanionCount() {
            try {
                _config?.Set("companion.count", _companionCount);
                _config?.SaveIfDirty();
            } catch (Exception) { /* 本次会话继续生效。 */ }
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
