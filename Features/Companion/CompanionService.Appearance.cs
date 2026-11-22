#nullable enable
using System;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private int _scalePercent = 100;
        private bool _faceLeft;

        private static int ClampScalePercent(int value) => Math.Max(50, Math.Min(200, value));

        private void ApplyAppearanceConfig() {
            if (_config == null) return;
            int percent = ClampScalePercent(_config.GetInt(SlotKey("scalePercent"), 100));
            bool left = _config.GetBool(SlotKey("faceLeft"), false);
            if (percent != _scalePercent) SetPetScale(percent, false);
            if (left != _faceLeft) SetPetFacing(left, false);
        }

        private void SaveAppearanceConfig() {
            if (_config == null) return;
            try {
                _config.Set(SlotKey("scalePercent"), _scalePercent);
                _config.Set(SlotKey("faceLeft"), _faceLeft);
                _config.SaveIfDirty();
            } catch (Exception ex) {
                SdkLog.Warn("StarCompanion", "保存大小或朝向失败：" + ex.Message);
            }
        }

        private void SetPetScale(int percent, bool persist = true) {
            percent = ClampScalePercent(percent);
            if (percent == _scalePercent) return;
            GComponent? page = _home?.UIObject;
            Rect before = page != null && !page.isDisposed ? GetVisiblePetRect(page) : default;
            _scalePercent = percent;
            SyncPortraitScale();
            if (page != null && !page.isDisposed && _host != null && ! _dragPressed) {
                Rect after = GetVisiblePetRect(page);
                _host.SetXY(_host.x + before.center.x - after.center.x,
                    _host.y + before.center.y - after.center.y);
                KeepNewPortraitInViewport(page, GetVisiblePetRect(page));
                RefreshPetHitArea();
            }
            if (persist) SaveAppearanceConfig();
        }

        private void SetPetFacing(bool left, bool persist = true) {
            _faceLeft = left;
            CompanionUnityCalls.SetFacing(_previewObject, left);
            CompanionUnityCalls.SetFacing(_walkPreviewObject, left);
            SyncPortraitScale();
            if (_home?.UIObject != null && !_home.UIObject.isDisposed)
                RefreshPetHitArea();
            if (persist) SaveAppearanceConfig();
        }

        private void ShowAppearanceMenu(GObject anchor) {
            if (_submenuKind == "appearance" && _submenu?.parent != null) return;
            CloseSubMenu();
            var panel = MakePopup("大小与朝向", 294f, 213f);
            var scaleText = MakeLabel("大小：" + _scalePercent + "%", 18f, 47f, 250f, 36f, 18);
            panel.AddChild(scaleText);
            var minus = AddButton(panel, "－10%", 12f, 84f, 82f, 39f, 16);
            var restore = AddButton(panel, "原比例", 100f, 84f, 94f, 39f, 16);
            var plus = AddButton(panel, "＋10%", 200f, 84f, 82f, 39f, 16);
            minus.onClick.Add(() => { SetPetScale(_scalePercent - 10); scaleText.text = "大小：" + _scalePercent + "%"; });
            restore.onClick.Add(() => { SetPetScale(100); scaleText.text = "大小：" + _scalePercent + "%"; });
            plus.onClick.Add(() => { SetPetScale(_scalePercent + 10); scaleText.text = "大小：" + _scalePercent + "%"; });
            var face = AddButton(panel, _faceLeft ? "朝向：左  ↔" : "朝向：右  ↔",
                12f, 142f, 270f, 43f, 17);
            face.onClick.Add(() => {
                SetPetFacing(!_faceLeft);
                if (face.GetChildAt(1) is GTextField text && !text.isDisposed)
                    text.text = _faceLeft ? "朝向：左  ↔" : "朝向：右  ↔";
            });
            OpenSubMenu(anchor, panel, "appearance");
        }
    }
}
