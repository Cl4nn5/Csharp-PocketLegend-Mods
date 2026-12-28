using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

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
    /// 0.2.0 확인 키: 이 모드가 띄운 확인창에서만 키로 '확인'(PopupUI.Confirm = 확인 버튼 클릭과 같음).
    ///   기본 "Same" = 턴 종료 단축키(Turn End Key)와 같은 키 (그 모드가 없거나 꺼졌거나 좌+우클릭이면 F).
    ///   창을 띄운 그 키 입력으로 바로 확인되지 않게: 창이 뜬 뒤 키를 한 번 뗐다가 새로 눌러야 하고, 뜬 뒤 0.15초 동안은 무시.
    ///   취소(Esc 등)는 게임 그대로. 확인 버튼 안 왼쪽에 키 이름(턴 종료 버튼 키 표시와 같은 모양, 레이아웃 무시)
    /// </summary>
    [BepInPlugin(Guid, "Turn End Confirm", "0.2.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.turnendconfirm";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "턴 종료 확인";
        public const bool SingleOnly = false;

        public const string MenuOptions = "General/ConfirmKey;Guide/ShowKey";

        internal const string Same = "Same", NoKey = "None";
        private static readonly string[] Keys = { Same, "F", "E", "Q", "R", "T", "G", "Tab", "M4", "M5", NoKey };

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> ConfirmKey;
        internal static ConfigEntry<bool> ShowKey;

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null)
            {
                if (key != "ConfirmKey") return null;
                if (value == Same) return korean ? "턴 종료 키와 같게" : "Same as turn end key";
                if (value == NoKey) return korean ? "안 씀" : "None";
                if (value == "M4") return korean ? "M4 (뒤로)" : "M4 (Back)";
                if (value == "M5") return korean ? "M5 (앞으로)" : "M5 (Forward)";
                return null;
            }
            if (key == "ConfirmKey") return korean ? "확인 키" : "Confirm key";
            if (key == "ShowKey") return korean ? "확인 버튼에 키 표시" : "Show key on button";
            return null;
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            ConfirmKey = Config.Bind("General", "ConfirmKey", Same, new ConfigDescription("확인창의 '확인' 키 (Same = 턴 종료 단축키와 같은 키, 없거나 좌+우클릭이면 F. None = 키 안 씀)", new AcceptableValueList<string>(Keys)));
            ShowKey = Config.Bind("Guide", "ShowKey", true, "확인창의 확인 버튼 안 왼쪽에 키 이름 표시");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }

        private void Update()
        {
            try { ConfirmByKey.Tick(); }
            catch (Exception e) { Log.LogError(e); }
        }

        /// <summary>지금 쓸 확인 키 이름 (null = 안 씀)</summary>
        internal static string KeyName
        {
            get
            {
                var v = ConfirmKey.Value;
                if (v == NoKey) return null;
                if (v != Same) return v;
                try
                {
                    var t = AccessTools.TypeByName("PocketLegend.TurnEndKey.Plugin");
                    var en = t != null ? AccessTools.Field(t, "Enabled")?.GetValue(null) as ConfigEntry<bool> : null;
                    var k = t != null ? AccessTools.Field(t, "Key")?.GetValue(null) as ConfigEntry<string> : null;
                    if (en != null && en.Value && k != null && !string.IsNullOrEmpty(k.Value) && k.Value != "LR") return k.Value;
                }
                catch { }
                return "F";
            }
        }

        internal static KeyCode ToKeyCode(string name)
        {
            if (name == "M4") return KeyCode.Mouse3;
            if (name == "M5") return KeyCode.Mouse4;
            try { return (KeyCode)Enum.Parse(typeof(KeyCode), name, true); } catch { return KeyCode.None; }
        }
    }

    /// <summary>이 모드가 띄운 확인창에서만: 새로 누른 확인 키 = 확인 버튼</summary>
    internal static class ConfirmByKey
    {
        private static PopupUI popup;     // 이 모드가 연 창 (게임의 다른 확인창에는 반응하지 않음)
        private static float openedAt;
        private static bool armed;        // 창이 뜬 뒤 키를 한 번 뗐는가
        private static TextMeshProUGUI badge;
        private static System.Reflection.MethodInfo newText;
        private static readonly Color Cream = new Color(1f, 0.96f, 0.86f, 1f);

        internal static void Opened(PopupUI p) { popup = p; openedAt = Time.unscaledTime; armed = false; }

        public static void Tick()
        {
            bool open = popup != null && popup.IsOpen && Plugin.Enabled.Value;
            if (!open) { popup = null; ShowBadge(false, null); return; }
            string name = Plugin.KeyName;
            var key = name == null ? KeyCode.None : Plugin.ToKeyCode(name);
            bool usable = key != KeyCode.None && !MobileInput.IsMobile;
            ShowBadge(usable && Plugin.ShowKey.Value && !GameInput.IsGamepadActive, name);
            if (!usable) return;
            if (!Input.GetKey(key)) armed = true;
            if (armed && Time.unscaledTime - openedAt >= 0.15f && Input.GetKeyDown(key))
            {
                var p = popup; popup = null; ShowBadge(false, null);
                Plugin.Log.LogInfo("턴 종료 확인: " + name + " 키로 확인");
                p.Confirm();
            }
        }

        private static void ShowBadge(bool show, string name)
        {
            if (!show) { if (badge != null && badge.gameObject.activeSelf) badge.gameObject.SetActive(false); return; }
            if (badge == null && !Create()) return;
            if (!badge.gameObject.activeSelf) badge.gameObject.SetActive(true);
            if (badge.text != name) badge.text = name;
        }

        private static bool Create()
        {
            newText = newText ?? AccessTools.Method(typeof(CoopUI), "NewText");
            if (newText == null || popup == null || !(popup.confirmButton.transform is RectTransform button)) return false;
            badge = (TextMeshProUGUI)newText.Invoke(null, new object[] { "TurnEndConfirm_KeyBadge", button, "", 30f, Vector2.zero, new Vector2(64f, 40f), Cream, TextAlignmentOptions.Center });
            badge.enableWordWrapping = false;
            badge.raycastTarget = false;
            badge.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var rt = badge.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = new Vector2(16f, 2f);
            return true;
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
                ConfirmByKey.Opened(popup);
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
