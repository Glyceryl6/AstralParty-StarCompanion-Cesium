#nullable enable
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features {
    /// <summary>
    /// 一个真正的 GButton 负责背景、文字、命中区域和悬停状态。
    /// 不再把原版宽扁按钮缩放后放在另一个透明点击框内，消除背景与文字错位。
    /// </summary>
    internal sealed class CompanionMenuButton : GButton {
        private readonly GGraph _background;
        private readonly GTextField _caption;
        private readonly float _width;
        private readonly float _height;
        private bool _hovered;
        private bool _active;
        private string? _expandLabel;

        internal CompanionMenuButton(string caption, float width, float height, int fontSize) {
            name = "StarCompanion_MenuButton";
            opaque = true;
            touchable = true;
            _width = width;
            _height = height;
            SetPivot(0f, 0f, false);
            SetSize(width, height);
            _background = new GGraph { name = "background", touchable = false };
            AddChild(_background);
            _caption = new GTextField {
                name = "title", autoSize = AutoSizeType.None,
                singleLine = true, touchable = false,
                align = AlignType.Center, verticalAlign = VertAlignType.Middle
            };
            _caption.SetPivot(0f, 0f, false);
            _caption.SetSize(width - 14f, height);
            _caption.SetXY(7f, 0f);
            _caption.textFormat = new TextFormat {
                font = UIConfig.defaultFont,
                size = fontSize,
                color = Color.white,
                bold = true,
                align = AlignType.Center
            };
            _caption.stroke = 1.5f;
            _caption.strokeColor = Color.black;
            _caption.text = caption;
            AddChild(_caption);
            title = caption;
            Draw();
            onRollOver.Add(() => { _hovered = true; Draw(); });
            onRollOut.Add(() => { _hovered = false; Draw(); });
        }

        internal void FitCaption() {
            _caption.autoSize = AutoSizeType.Shrink;
        }

        internal void WrapCaption() {
            // 仅长台词使用，按钮和点击区域高度由调用方按文字实际高度计算。
            _caption.singleLine = false;
            _caption.autoSize = AutoSizeType.None;
        }

        internal void SetCaption(string value) {
            title = value;
            _caption.text = value;
        }

        internal void SetExpandLabel(string value) {
            _expandLabel = value;
            SetExpandDirection(true);
        }

        internal void SetExpandDirection(bool toRight) {
            if (_expandLabel != null) SetCaption(_expandLabel + (toRight ? "   ›" : "   ‹"));
        }

        internal void SetActive(bool active) {
            _active = active;
            selected = active;
            Draw();
        }

        private void Draw() {
            // 不缩放贴图，形状与命中区域始终同宽同高。
            float radius = Mathf.Min(16f, _height * 0.35f);
            _background.DrawRoundRect(_width, _height,
                grayed ? new Color(0.27f, 0.28f, 0.30f, 1f) :
                _active ? new Color(0.57f, 0.93f, 0.29f, 1f) :
                _hovered ? new Color(1f, 0.40f, 0.69f, 1f) :
                new Color(0.96f, 0.13f, 0.50f, 1f),
                new[] { radius, radius, radius, radius });
        }
    }
}
