#nullable enable
using System;
using Tools;

namespace StarCompanion.Domain {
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
