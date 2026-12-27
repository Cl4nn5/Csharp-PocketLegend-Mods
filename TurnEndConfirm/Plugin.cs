using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace PocketLegend.TurnEndConfirm
{
    /// <summary>
    /// 턴을 끝낼 때 지금 쓸 수 있는 무기·방어구·스킬이 남아 있으면 게임 확인창(PopupUI)으로 한 번 묻는다.
    ///   "사용 가능한 무기, 기술이 있습니다. 정말 넘기겠습니까?" (한국어는 사용자 지정 문구, 실제 남은 종류만, 이/가 는 마지막 낱말 받침 기준)
    /// - "사용 가능" = 게임이 인벤토리 아이템을 쓸 때 보는 조건과 같음:
    ///   InvenBehavior.IsUsable && IsInteraction(이번 턴 사용 횟수 남음·잠김 아님) && IsPossibleUse(...) == Success (사용 조건 충족)
    /// - 턴 종료 버튼의 Click(ButtonUI.Click) 앞에서 막음 → 마우스 클릭, 패드 X, 턴 종료 단축키(Turn End Key) 모두 이 경로.
    ///   게임이 스스로 부르는 BattleUI.TurnEnd (자동 진행 AutoPlayBot, 협동에서 쓰러졌을 때 자동 턴 종료)는 막지 않음
    /// - 협동(온라인·싱글)도 내 턴 종료만 묻고, 확인하면 원래 TurnEnd 를 그대로 부름
    /// </summary>
    [BepInPlugin(Guid, "Turn End Confirm", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.turnendconfirm";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "턴 종료 확인";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }
    }

    [HarmonyPatch(typeof(ButtonUI), nameof(ButtonUI.Click))]
    internal static class TurnEndPatch
    {
        private static readonly AccessTools.FieldRef<BattleUI, InventoryBattleUI> InventoryRef = AccessTools.FieldRefAccess<BattleUI, InventoryBattleUI>("inventoryBattleUI");
        private static readonly ItemType[] Kinds = { ItemType.Weapon, ItemType.Armor, ItemType.Skill };
        private static bool Prefix(ButtonUI __instance)
        {
            try
            {
                if (!Plugin.Enabled.Value) return true;
                var battle = Getable.Get<BattleUI>();
                if (battle == null || !ReferenceEquals(__instance, battle.turnEndButtonUI)) return true;
                return Check(battle);
            }
            catch (Exception e) { Plugin.Log.LogError(e); return true; }
        }

        /// <summary>true = 그대로 턴 종료, false = 확인창을 띄우고 멈춤</summary>
        private static bool Check(BattleUI __instance)
        {
            {
                // 게임 TurnEnd 가 실제로 진행하는 조건이 아니면 그대로 둠 (게임이 알아서 무시)
                var play = PlayData.Instance?.Value;
                if (play?.partyData.Value == null || __instance.turnEndButtonUI.IsDisable || (AnimationEventManager.Instance?.IsBusy ?? false)) return true;
                if (__instance.tutorialUI != null && __instance.tutorialUI.Current.Count > 0) return true;
                var popup = Getable.Get<PopupUI>();
                if (popup == null) return true;
                if (popup.IsOpen) return false;

                var kinds = UsableKinds(__instance);
                if (kinds.Count == 0) return true;

                var battle = __instance;
                popup.Open(() => Message(kinds), () => battle.TurnEnd());   // 확인 = 버튼이 하던 일(OnClick = TurnEnd) 그대로
                Plugin.Log.LogInfo("턴 종료 확인: 사용 가능 " + string.Join(", ", kinds));
                return false;
            }
        }

        /// <summary>지금 쓸 수 있는 아이템의 종류 (무기·방어구·스킬 순)</summary>
        internal static List<ItemType> UsableKinds(BattleUI battle)
        {
            var found = new HashSet<ItemType>();
            var inventory = InventoryRef(battle)?.inventoryUI?.Inventory;
            if (inventory == null) return new List<ItemType>();
            foreach (var item in inventory.list.ToList())
            {
                try
                {
                    var b = item?.InvenBehavior;
                    if (b == null || !Kinds.Contains(b.ItemType) || found.Contains(b.ItemType)) continue;
                    if (b.IsUsable && b.IsInteraction(item) && b.IsPossibleUse(item.ItemParam, inventory, item.Pose) == UseResult.Success) found.Add(b.ItemType);
                }
                catch { }
            }
            return Kinds.Where(found.Contains).ToList();
        }

        private static string Message(List<ItemType> kinds)
        {
            // 한국어 문구는 사용자 지정 그대로 ("기술", "턴을" 없음). 영어는 게임 낱말(ItemType_X_Name)
            if (Korean)
            {
                string ko = string.Join(", ", kinds.Select(k => k == ItemType.Weapon ? "무기" : k == ItemType.Armor ? "방어구" : "기술"));
                return "사용 가능한 " + ko + Josa(ko) + " 있습니다.\n정말 넘기겠습니까?";
            }
            string names = string.Join(", ", kinds.Select(k => Msg("ItemType_" + k + "_Name")));
            return "You still have a usable " + names + ".\nEnd your turn anyway?";
        }

        /// <summary>앞 낱말 끝 글자에 받침이 있으면 "이", 없으면 "가"</summary>
        private static string Josa(string word)
        {
            if (string.IsNullOrEmpty(word)) return "이";
            char c = word[word.Length - 1];
            if (c < 0xAC00 || c > 0xD7A3) return "이(가)";
            return (c - 0xAC00) % 28 == 0 ? "가" : "이";
        }

        private static bool Korean
        {
            get { try { return Option.Instance?.languageKey == "KOR"; } catch { return false; } }
        }

        private static string Msg(string key)
        {
            try { return Option.Instance?.GetMessageText(key) ?? key; } catch { return key; }
        }
    }
}
