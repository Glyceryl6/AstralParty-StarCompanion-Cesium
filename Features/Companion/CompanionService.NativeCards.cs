#nullable enable
using System;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        /// <summary>仅使用原版卡片框架；图像/标题仍留在同一个卡片坐标系内。</summary>
        private static GButton? AddNativeCardSkin(GComponent card, float width,
            float height, string kind) {
            if (!_nativeUiReady) return null;
            GButton? native = null;
            try {
                string resource = kind == "skin" ? "Hero_Button_SkinItem" :
                    kind == "gift" ? "Hero_Button_GiftItem" : "Hero_Button_Hero";
                native = UIPackage.CreateObject("Hero", resource) as GButton;
                if (native == null || native.width <= 1f || native.height <= 1f) {
                    native?.Dispose();
                    return null;
                }
                // 原生框架使用原尺寸布局，不同时修改宽高和缩放比造成内部组件偏移。
                float factor = Math.Min((width - 8f) / native.width,
                    (height - 8f) / native.height);
                factor = Math.Min(1.5f, Math.Max(0.05f, factor));
                native.SetScale(factor, factor);
                native.SetXY((width - native.width * factor) * 0.5f,
                    (height - native.height * factor) * 0.5f);
                native.touchable = false;
                native.title = "";
                if (native is UIHero_Button_Hero hero) {
                    // 清空原卡片内部的预览位，避免另一个带原生偏移的立绘盖住本图。
                    if (hero.com_Loader != null) {
                        hero.com_Loader.loader_Character.visible = false;
                        hero.com_Loader.graph_Effect.visible = false;
                    }
                    if (hero.txt_chrname != null) hero.txt_chrname.text = "";
                    if (hero.txt_Trial != null) hero.txt_Trial.visible = false;
                    if (hero.btn_Collect != null) hero.btn_Collect.visible = false;
                    if (hero.com_show != null) hero.com_show.visible = false;
                } else if (native is UIHero_Button_SkinItem skin) {
                    if (skin.com_SkinImage != null) {
                        skin.com_SkinImage.loader_Skin.visible = false;
                        skin.com_SkinImage.graph_Effect.visible = false;
                    }
                } else if (native is UIHero_Button_GiftItem gift && gift.com_Item != null) {
                    gift.com_Item.touchable = false;
                }
                card.AddChild(native);
                return native;
            } catch (Exception) {
                if (native != null && native.parent == null && !native.isDisposed)
                    native.Dispose();
                return null;
            }
        }

        private GComponent BuildChoiceCard(MenuChoice choice, string kind, float width,
            float height, out TextureLoader? loader) {
            var card = new GComponent {
                name = "StarCompanion_ChoiceCard", opaque = true, touchable = true
            };
            card.SetSize(width, height);
            // 原生卡片有些部位在其设计宽度之外，必须裁切在当前单格内。
            card.rootContainer.clipRect = new Rect(0f, 0f, width, height);
            float labelHeight = Math.Min(45f, Math.Max(35f, height * 0.23f));
            float imageHeight = height - labelHeight - 3f;
            GButton? frame = AddNativeCardSkin(card, width, imageHeight, kind);
            if (frame == null) {
                var fallback = new GGraph { touchable = false };
                fallback.DrawRect(width - 4f, imageHeight - 3f, 1,
                    new Color(0.37f, 0.52f, 0.68f), new Color(0.13f, 0.21f, 0.31f));
                fallback.SetXY(2f, 2f);
                card.AddChild(fallback);
            }
            loader = null;
            if (!string.IsNullOrEmpty(choice.Portrait)) {
                loader = new TextureLoader {
                    name = "StarCompanion_CenteredPortrait", touchable = false,
                    fill = FillType.Scale, align = AlignType.Center,
                    verticalAlign = VertAlignType.Middle
                };
                loader.SetXY(6f, 3f);
                loader.SetSize(width - 12f, imageHeight - 7f);
                card.AddChild(loader);
            }
            // 名称占用单独的下方文本区域，不与原生背景或大幅立绘共享尺寸。
            var name = MakeLabel(choice.Label, 5f, imageHeight + 1f,
                width - 10f, labelHeight - 2f, 16);
            name.name = "StarCompanion_ChoiceName";
            name.align = AlignType.Center;
            name.verticalAlign = VertAlignType.Middle;
            name.singleLine = false;
            name.touchable = false;
            card.AddChild(name);
            GTextField tick = MakeLabel(choice.Selected ? "✓" : "",
                width - 30f, 5f, 25f, 27f, 21);
            tick.name = "StarCompanion_Selected";
            tick.touchable = false;
            card.AddChild(tick);
            _cardCheckmarks[choice.Id] = tick;
            card.tooltips = choice.Label;
            card.onRollOver.Add(() => { if (frame != null && !frame.isDisposed) frame.alpha = 1f; });
            card.onRollOut.Add(() => { if (frame != null && !frame.isDisposed) frame.alpha = 0.88f; });
            card.onClick.Add(() => {
                if (_cardScrollDragging && (kind == "skin" || kind == "gift")) return;
                choice.Action();
            });
            return card;
        }
    }
}
