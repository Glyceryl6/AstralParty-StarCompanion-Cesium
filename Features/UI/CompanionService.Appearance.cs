#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features {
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

        private const float ActionAppearanceRowHeight = 60f;
        private const float ActionAppearanceGap = 12f;
        private const float ActionAppearanceLabelWidth = 144f;
        private const float ActionAppearanceStepWidth = 104f;
        private const float ActionAppearanceResetWidth = 124f;
        private const float ActionAppearanceFacingWidth = 184f;
        private const float ActionAppearanceInset = 5f;

        private static bool ActionAppearanceSingleRow(float bodyWidth) => bodyWidth >=
            ActionAppearanceInset * 2f + ActionAppearanceLabelWidth +
            ActionAppearanceStepWidth * 2f + ActionAppearanceResetWidth +
            ActionAppearanceFacingWidth + ActionAppearanceGap * 4f;

        private static float ActionAppearanceFooterHeight(float bodyWidth) => ActionAppearanceSingleRow(bodyWidth)
            ? ActionAppearanceRowHeight : ActionAppearanceRowHeight * 2f + ActionAppearanceGap;

        // 大小及朝向直接放在动作滚动列表下方；沿用原有缩放范围和独立桌宠配置。
        private void BuildActionAppearanceFooter(GComponent body, float y) {
            const float inset = ActionAppearanceInset;
            const float gap = ActionAppearanceGap;
            const float rowHeight = ActionAppearanceRowHeight;
            var scaleText = MakeLabel("大小：" + _scalePercent + "%", inset, y,
                ActionAppearanceLabelWidth, rowHeight, 26);
            var format = scaleText.textFormat;
            format.bold = true;
            // 原版浅色底板使用深色文字，原版资源不可用时保留深色备用底板上的浅色文字。
            if (body.parent?.GetChild("StarCompanion_NativeFrame") != null)
                format.color = new Color(0.15f, 0.20f, 0.30f, 1f);
            scaleText.textFormat = format;
            scaleText.autoSize = AutoSizeType.Shrink;
            scaleText.align = AlignType.Left;
            scaleText.verticalAlign = VertAlignType.Middle;
            scaleText.touchable = false;
            body.AddChild(scaleText);

            float x = inset + ActionAppearanceLabelWidth + gap;
            var minus = AddAppearanceFooterButton(body, "－10%", x, y, ActionAppearanceStepWidth);
            x += ActionAppearanceStepWidth + gap;
            var restore = AddAppearanceFooterButton(body, "原比例", x, y, ActionAppearanceResetWidth);
            x += ActionAppearanceResetWidth + gap;
            var plus = AddAppearanceFooterButton(body, "＋10%", x, y, ActionAppearanceStepWidth);
            minus.onClick.Add(() => { SetPetScale(_scalePercent - 10); scaleText.text = "大小：" + _scalePercent + "%"; });
            restore.onClick.Add(() => { SetPetScale(100); scaleText.text = "大小：" + _scalePercent + "%"; });
            plus.onClick.Add(() => { SetPetScale(_scalePercent + 10); scaleText.text = "大小：" + _scalePercent + "%"; });

            bool singleRow = ActionAppearanceSingleRow(body.width);
            float facingWidth = singleRow ? ActionAppearanceFacingWidth : body.width - inset * 2f;
            var face = AddAppearanceFooterButton(body, _faceLeft ? "朝向：左" : "朝向：右",
                body.width - inset - facingWidth, singleRow ? y : y + rowHeight + gap, facingWidth);
            face.onClick.Add(() => {
                SetPetFacing(!_faceLeft);
                SetMenuButtonText(face, _faceLeft ? "朝向：左" : "朝向：右");
            });
        }

        private static CompanionMenuButton AddAppearanceFooterButton(GComponent parent, string label,
            float x, float y, float width) {
            // 仅放大此处的按钮，不改变其它菜单的通用字号上限。
            var button = new CompanionMenuButton(label, width, ActionAppearanceRowHeight, 26);
            button.SetXY(x, y);
            parent.AddChild(button);
            return button;
        }
    }
}
