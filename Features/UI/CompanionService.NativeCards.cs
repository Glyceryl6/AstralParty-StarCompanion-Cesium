#nullable enable
using System;
using System.Collections.Generic;
using FairyGUI;
using UI;
using UnityEngine;

namespace StarCompanion.Features {
    internal sealed partial class CompanionService {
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
            bool enlargedPortraitCard = kind == "hero" || kind == "monster" || kind == "skin";
            float inset = enlargedPortraitCard ? 7f : 5f;
            bool heroCard = kind == "hero" && choice.Hero != null;
            bool contracted = heroCard && choice.Hero!.isBreakThrough;
            float nameHeight = heroCard ? 80f : enlargedPortraitCard ? 64f : 52f;
            float portraitHeight = Math.Max(30f, height - nameHeight - inset * 2f);
            var frame = new GGraph { name = "StarCompanion_CardFrame", touchable = false };
            if (contracted) {
                // 直接使用原版契约卡片的背景控制器；立绘与名称仍沿用 Mod 的独立布局。
                frame.data = TryAddContractCardBackground(card, width, height) ? "contract_native" : "contract_fallback";
            }
            DrawCardFrame(frame, width, height, choice.Selected, false);
            card.AddChild(frame);

            loader = null;
            if (!string.IsNullOrEmpty(choice.Portrait) ||
                (kind == "monster" && choice.MonsterSkin != null)) {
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
                Color.clear, contracted ? new Color(.37f, .26f, .10f, .94f) :
                new Color(0.13f, 0.21f, 0.32f, 0.94f));
            nameBackground.SetXY(inset, height - nameHeight - inset);
            card.AddChild(nameBackground);

            GTextField name = MakeLabel(choice.Label, inset + 3f,
                height - nameHeight - inset + 1f,
                width - 2f * inset - 6f, heroCard ? nameHeight - 27f : nameHeight - 2f,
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
            if (heroCard) AddHeroProgressDecoration(card, choice.Hero!, width, height, inset);
            card.onRollOver.Add(() => DrawCardFrame(frame, width, height, tick.text == "✓", true));
            card.onRollOut.Add(() => DrawCardFrame(frame, width, height, tick.text == "✓", false));
            card.onClick.Add(() => {
                if (_cardScrollDragging && (kind == "skin" || kind == "gift")) return;
                choice.Action();
            });
            return card;
        }

        private static void DrawCardFrame(GGraph frame, float width, float height,
            bool selected, bool hovered) {
            Color outline = selected ? new Color(1f, 0.41f, 0.67f) :
                hovered ? new Color(0.97f, 0.71f, 0.87f) :
                new Color(0.56f, 0.66f, 0.80f);
            bool native = Equals(frame.data, "contract_native");
            bool gold = native || Equals(frame.data, "contract_fallback");
            if (gold && !selected && !hovered) outline = new Color(.79f,.57f,.22f);
            frame.DrawRect(width, height, 2, outline, native ? Color.clear : gold ?
                new Color(1f,.85f,.48f,1f) : new Color(0.89f, 0.92f, 0.97f, 1f));
        }
    }
}
