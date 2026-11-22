#nullable enable
using System;
using FairyGUI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private GComponent? _skinScrollbarTrack;
        private GGraph? _skinScrollbarThumb;
        private float _skinScrollbarTravel;
        private bool _skinScrollbarDragging;
        private float _skinScrollbarStartX;
        private float _skinScrollbarStartOffset;

        private void BuildSkinScrollbar(GComponent panel, float viewWidth, float contentWidth) {
            const float trackHeight = 18f;
            var track = new GComponent {
                name = "StarCompanion_SkinScrollbar", opaque = true, touchable = true
            };
            track.SetXY(45f, panel.height - 35f);
            track.SetSize(viewWidth, trackHeight);
            var background = new GGraph { touchable = false };
            background.DrawRect(viewWidth, trackHeight, 1,
                new Color(0.38f, 0.47f, 0.58f), new Color(0.12f, 0.18f, 0.24f));
            track.AddChild(background);
            float thumbWidth = Math.Max(37f, Math.Min(viewWidth,
                viewWidth * viewWidth / Math.Max(viewWidth, contentWidth)));
            var thumb = new GGraph { touchable = false };
            thumb.DrawRect(thumbWidth, trackHeight - 4f, 1,
                new Color(0.69f, 0.79f, 0.90f), new Color(0.40f, 0.57f, 0.73f));
            thumb.SetXY(0f, 2f);
            track.AddChild(thumb);
            panel.AddChild(track);
            _skinScrollbarTrack = track;
            _skinScrollbarThumb = thumb;
            _skinScrollbarTravel = Math.Max(0f, viewWidth - thumbWidth);
            track.onTouchBegin.Add(OnSkinScrollbarBegin);
            track.onTouchMove.Add(OnSkinScrollbarMove);
            track.onTouchEnd.Add(context => _skinScrollbarDragging = false);
            UpdateSkinScrollbarThumb();
        }

        private void UpdateSkinScrollbarThumb() {
            if (_skinScrollbarThumb == null || _skinScrollbarThumb.isDisposed) return;
            _skinScrollbarThumb.SetXY(_cardMaxScroll > 0f ?
                _cardScroll / _cardMaxScroll * _skinScrollbarTravel : 0f, 2f);
        }

        private void OnSkinScrollbarBegin(EventContext context) {
            if (_skinScrollbarTrack == null || context.inputEvent == null ||
                context.inputEvent.button != 0 || _cardMaxScroll <= 0f) return;
            _skinScrollbarDragging = true;
            _skinScrollbarStartX = _skinScrollbarTrack.GlobalToLocal(context.inputEvent.position).x;
            _skinScrollbarStartOffset = _cardScroll;
            context.CaptureTouch();
        }

        private void OnSkinScrollbarMove(EventContext context) {
            if (!_skinScrollbarDragging || _skinScrollbarTrack == null ||
                context.inputEvent == null || _skinScrollbarTravel <= 0f) return;
            float delta = _skinScrollbarTrack.GlobalToLocal(context.inputEvent.position).x -
                _skinScrollbarStartX;
            ScrollCards(_skinScrollbarStartOffset +
                delta / _skinScrollbarTravel * _cardMaxScroll - _cardScroll);
        }

        private void ResetSkinScrollbar() {
            _skinScrollbarTrack = null;
            _skinScrollbarThumb = null;
            _skinScrollbarTravel = 0f;
            _skinScrollbarDragging = false;
        }
    }
}
