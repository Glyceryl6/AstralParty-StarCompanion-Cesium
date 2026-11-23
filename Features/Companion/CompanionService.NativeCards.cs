#nullable enable
using System;
using FairyGUI;
using UI;

namespace StarCompanion.Features.Companion {
    internal sealed partial class CompanionService {
        /// <summary>
        /// 角色卡片、皮肤卡片、礼物卡片使用游戏 Hero 包的原版外观。
        /// Mod 只附加静态大图、名称和选中状态，原版资源不再漂浮在另一个空窗口里。
        /// </summary>
        private static GButton? AddNativeCardSkin(GComponent card, float width,
            float height, string kind) {
            if (!_nativeUiReady) return null;
            string resource = kind == "skin" ? "Hero_Button_SkinItem" :
                kind == "gift" ? "Hero_Button_GiftItem" : "Hero_Button_Hero";
            GButton? native = null;
            try {
                native = UIPackage.CreateObject("Hero", resource) as GButton;
                if (native == null || native.width <= 1f || native.height <= 1f) {
                    native?.Dispose();
                    return null;
                }
                // 保持原生素材宽高比；角色卡片中的大图统一由 TextureLoader 加载。
                float factor = Math.Min(width / native.width, height / native.height);
                native.SetScale(factor, factor);
                native.SetXY((width - native.width * factor) * 0.5f,
                    (height - native.height * factor) * 0.5f);
                native.touchable = false;
                native.title = "";
                native.alpha = 0.88f;
                if (native is UIHero_Button_Hero hero) {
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
                    // 礼物框本身就是原版卡片外观，保留它；额外叠加的 TextureLoader
                    // 只负责替换展示图标，不再次绘制背景。
                    gift.com_Item.touchable = false;
                }
                card.AddChild(native);
                return native;
            } catch (Exception) {
                if (native != null && !native.isDisposed && native.parent == null)
                    native.Dispose();
                return null;
            }
        }
    }
}
