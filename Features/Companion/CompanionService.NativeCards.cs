#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        private readonly Dictionary<int, UIHero_Button_SkinItem> _nativeSkinCards =
            new Dictionary<int, UIHero_Button_SkinItem>();

        /// <summary>
        /// 原版 Hero_Button_Hero 内部带独立设计稿的头像偏移、突破、收藏与特效层，
        /// 不能作为缩略卡片再按外部格子压缩，否则只露出一角。
        /// 卡片使用独立且完整的框、立绘区域、名称栏，保持游戏同系色彩；
        /// 所有区域都在当前 GComponent 的本地坐标中。
        /// </summary>
        private GComponent BuildChoiceCard(MenuChoice choice, string kind, float width,
            float height, out TextureLoader? loader) {
            var card = new GComponent {
                name = "StarCompanion_ChoiceCard", opaque = true, touchable = true
            };
            card.SetSize(width, height);
            card.rootContainer.clipRect = new Rect(0f, 0f, width, height);
            bool enlargedPortraitCard = kind == "hero" || kind == "monster";
            float inset = enlargedPortraitCard ? 7f : 5f;
            float nameHeight = enlargedPortraitCard ? 64f : 52f;
            float portraitHeight = Math.Max(30f, height - nameHeight - inset * 2f);
            var frame = new GGraph { name = "StarCompanion_CardFrame", touchable = false };
            DrawCardFrame(frame, width, height, choice.Selected, false);
            card.AddChild(frame);

            loader = null;
            if (!string.IsNullOrEmpty(choice.Portrait)) {
                loader = new TextureLoader {
                    name = "StarCompanion_ChoicePortrait", touchable = false,
                    fill = FillType.Scale,
                    align = AlignType.Center,
                    verticalAlign = VertAlignType.Middle
                };
                loader.SetPivot(0f, 0f, false);
                loader.SetSize(width - inset * 2f, portraitHeight);
                loader.SetXY(inset, inset);
                card.AddChild(loader);
            }
            var nameBackground = new GGraph {
                name = "StarCompanion_NameBackground", touchable = false
            };
            nameBackground.DrawRect(width - inset * 2f, nameHeight, 0,
                Color.clear, new Color(0.13f, 0.21f, 0.32f, 0.94f));
            nameBackground.SetXY(inset, height - nameHeight - inset);
            card.AddChild(nameBackground);

            GTextField name = MakeLabel(choice.Label, inset + 3f,
                height - nameHeight - inset + 1f,
                width - 2f * inset - 6f, nameHeight - 2f,
                enlargedPortraitCard ? 22 : 15);
            name.name = "StarCompanion_ChoiceName";
            name.autoSize = AutoSizeType.None;
            name.align = AlignType.Center;
            name.verticalAlign = VertAlignType.Middle;
            name.singleLine = false;
            // 框内底栏独立于贴图居中；描边保证游戏原版浅色/深色主题都能看清。
            name.textFormat = new TextFormat {
                font = UIConfig.defaultFont,
                size = enlargedPortraitCard
                    ? (choice.Label.Length > 12 ? 17 : choice.Label.Length > 8 ? 19 : 23)
                    : (choice.Label.Length > 12 ? 13 : choice.Label.Length > 8 ? 15 : 17),
                bold = true,
                color = new Color(1f, 1f, 1f, 1f), align = AlignType.Center
            };
            name.align = AlignType.Center;
            name.verticalAlign = VertAlignType.Middle;
            name.stroke = 1f;
            name.strokeColor = new Color(0.10f, 0.14f, 0.23f, 1f);
            name.touchable = false;
            card.AddChild(name);

            GTextField tick = MakeLabel(choice.Selected ? "✓" : "",
                width - 29f, 5f, 24f, 25f, 20);
            tick.name = "StarCompanion_Selected";
            tick.touchable = false;
            card.AddChild(tick);
            _cardCheckmarks[choice.Id] = tick;
            card.tooltips = choice.Label;
            card.onRollOver.Add(() => DrawCardFrame(frame, width, height, choice.Selected, true));
            card.onRollOut.Add(() => DrawCardFrame(frame, width, height, choice.Selected, false));
            card.onClick.Add(() => {
                if (_cardScrollDragging && (kind == "skin" || kind == "gift")) return;
                choice.Action();
            });
            return card;
        }

        /// <summary>
        /// 对应原版 HeroPanel 的 UIHero_Com_SkinSelector / UIHero_Button_SkinItem：
        /// 使用整张原生皮肤卡片与其文字、品质和高亮状态，按比例缩进列表格子。
        /// 素材不可用时才使用通用的 BuildChoiceCard。
        /// </summary>
        private GComponent BuildSkinChoiceCard(MenuChoice choice, float width,
            float height, out TextureLoader? loader) {
            loader = null;
            if (!_nativeUiReady) return BuildChoiceCard(choice, "skin", width, height, out loader);
            UIHero_Button_SkinItem? native = null;
            try {
                native = UIHero_Button_SkinItem.CreateInstance();
                if (native == null || native.width <= 0f || native.height <= 0f ||
                    native.com_SkinImage == null)
                    throw new InvalidOperationException("原版皮肤卡片未就绪");
                var card = new GComponent {
                    name = "StarCompanion_NativeSkinCard", opaque = true, touchable = true
                };
                card.SetSize(width, height);
                card.rootContainer.clipRect = new Rect(0f, 0f, width, height);
                float factor = Math.Min(width / native.width, height / native.height);
                native.SetScale(factor, factor);
                native.SetXY((width - native.width * factor) * 0.5f,
                    (height - native.height * factor) * 0.5f);
                native.title = choice.Label;
                native.IsHas = choice.Label.IndexOf("未拥有", StringComparison.Ordinal) < 0;
                native.selected = choice.Selected;
                if (native.Using != null) native.Using.selectedIndex = choice.Selected ? 1 : 0;
                // UIHero_Button_SkinItem 默认使用 GetCharacterReady()：那是高清预览图。
                // 保留原生皮肤框和选中效果，但在原图位置嵌入游戏自己的
                // TextureLoader，才能正确加载 GetCharacterLevelUp() 的升级贴图。
                GLoader original = native.com_SkinImage.loader_Skin;
                var upgradePortrait = new TextureLoader {
                    name = "StarCompanion_SkinLevelUp", touchable = false,
                    fill = FillType.Scale,
                    align = AlignType.Center,
                    verticalAlign = VertAlignType.Middle
                };
                upgradePortrait.SetSize(original.width, original.height);
                upgradePortrait.SetXY(original.x, original.y);
                native.com_SkinImage.AddChildAt(upgradePortrait,
                    native.com_SkinImage.GetChildIndex(original) + 1);
                original.visible = false;
                loader = upgradePortrait;
                if (native.com_SkinImage.graph_Effect != null)
                    native.com_SkinImage.graph_Effect.visible = false;
                native.onClick.Add(() => {
                    if (!_cardScrollDragging) choice.Action();
                });
                card.tooltips = choice.Label;
                card.AddChild(native);
                GTextField tick = MakeLabel(choice.Selected ? "✓" : "",
                    width - 29f, 5f, 24f, 25f, 20);
                tick.touchable = false;
                card.AddChild(tick);
                _cardCheckmarks[choice.Id] = tick;
                _nativeSkinCards[choice.Id] = native;
                return card;
            } catch (Exception) {
                if (native != null && native.parent == null && !native.isDisposed) native.Dispose();
                return BuildChoiceCard(choice, "skin", width, height, out loader);
            }
        }

        private static void DrawCardFrame(GGraph frame, float width, float height,
            bool selected, bool hovered) {
            Color outline = selected ? new Color(1f, 0.41f, 0.67f) :
                hovered ? new Color(0.97f, 0.71f, 0.87f) :
                new Color(0.56f, 0.66f, 0.80f);
            frame.DrawRect(width, height, 2, outline,
                new Color(0.89f, 0.92f, 0.97f, 1f));
        }
    }
}
