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
            if (_profile == null) return;
            int percent = ClampScalePercent(_profile.ScalePercent);
            bool left = _profile.FaceLeft;
            if (percent != _scalePercent) SetPetScale(percent, false);
            if (left != _faceLeft) SetPetFacing(left, false);
        }

        private void SaveAppearanceConfig() {
            PersistProfile(profile => {
                profile.ScalePercent = _scalePercent;
                profile.FaceLeft = _faceLeft;
            });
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
            var panel = MakePopup("大小与朝向", 320f, 275f);
            GComponent body = PopupBody(panel);
            var scaleText = MakeLabel("大小：" + _scalePercent + "%",
                8f, 9f, body.width - 16f, 35f, 19);
            scaleText.textFormat = new TextFormat {
                font = UIConfig.defaultFont, size = 19, bold = true,
                color = new Color(0.15f, 0.20f, 0.30f, 1f), align = AlignType.Center
            };
            scaleText.align = AlignType.Center;
            scaleText.verticalAlign = VertAlignType.Middle;
            body.AddChild(scaleText);
            var minus = AddButton(body, "－10%", 5f, 53f, 82f, 40f, 16);
            var restore = AddButton(body, "原比例", 96f, 53f, 89f, 40f, 16);
            var plus = AddButton(body, "＋10%", 194f, 53f, 82f, 40f, 16);
            minus.onClick.Add(() => { SetPetScale(_scalePercent - 10); scaleText.text = "大小：" + _scalePercent + "%"; });
            restore.onClick.Add(() => { SetPetScale(100); scaleText.text = "大小：" + _scalePercent + "%"; });
            plus.onClick.Add(() => { SetPetScale(_scalePercent + 10); scaleText.text = "大小：" + _scalePercent + "%"; });
            var face = AddButton(body, _faceLeft ? "朝向：左  ↔" : "朝向：右  ↔",
                5f, 116f, body.width - 10f, 45f, 17);
            face.onClick.Add(() => {
                SetPetFacing(!_faceLeft);
                SetMenuButtonText(face, _faceLeft ? "朝向：左  ↔" : "朝向：右  ↔");
            });
            OpenSubMenu(anchor, panel, "appearance");
        }
    }
}
