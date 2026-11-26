using System;
using UI;

namespace StarCompanion.Features {
    /// <summary>单独处理怪物名称，避免本地化缺失时卡片出现空白。</summary>
    internal static class CompanionMonsterNames {
        internal static string Resolve(MonsterInfoConfigure monster) {
            string title = ResolveId(monster.NameID);
            if (string.IsNullOrWhiteSpace(title)) title = ResolveId(monster.NickID);
            if (string.IsNullOrWhiteSpace(title)) title = "怪物 " + monster.Id;
            return title.Trim();
        }

        private static string ResolveId(int id) {
            if (id == 0) return "";
            // 活动限定怪物也使用 STRMonster 表；之前只检查 Character/GUI
            // 会把有正式名称的怪物误判成缺少本地化并回退到数字编号。
            // 先查表再调用 GetLocal，避免缺少条目时刷原版 UIHelper 错误日志。
            try {
                if (StaticConfigure.STRMonster?.LocalDict != null &&
                    StaticConfigure.STRMonster.LocalDict.TryGetValue(id, out var entry)) {
                    string localized = entry.GetLocal();
                    if (!string.IsNullOrWhiteSpace(localized) && localized != id.ToString())
                        return localized;
                }
            } catch (Exception) { /* 语言表可能尚未加载。 */ }
            try {
                string value = id.GetLocal(UIStringType.Character);
                if (!string.IsNullOrWhiteSpace(value) && value != id.ToString()) return value;
            } catch (Exception) { }
            try {
                string value = id.GetLocal(UIStringType.GUI);
                if (!string.IsNullOrWhiteSpace(value) && value != id.ToString()) return value;
            } catch (Exception) { }
            return "";
        }
    }
}
