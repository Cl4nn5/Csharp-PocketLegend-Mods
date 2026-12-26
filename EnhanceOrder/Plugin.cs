using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace PocketLegend.EnhanceOrder
{
    /// <summary>
    /// 아이템 이름 옆에 강화 순서를 붙인다. 예) 무기[213]
    ///  - 숫자 = 강화 후보 목록(상세설명의 강화 칸)에서 위에서부터 몇 번째인지 (1부터)
    ///  - 숫자 순서 = 강화 1회차, 2회차, 3회차. 이미 강화한 횟수와 관계없이 지금 강화 단계(0회 상태)부터의 전체 순서
    ///  - 잠재능력 재설정은 강화 목록만 비우고 게임 속 강화 누적 횟수(enhanceCount)는 그대로라, 다음 강화는 누적 횟수만큼 넘긴 자리에서 뽑힘.
    ///    그래서 이미 한 강화 = 실제 결과, 남은 회차 = 누적 횟수 자리부터 계산 (재설정하면 순서가 새로 바뀜)
    ///  - 전투 중 카드는 게임이 덱 카드를 복제한 것(PartyData 생성자의 Clone)이라 ID(씨앗값)가 다름.
    ///    원래 덱 카드를 찾아 그 카드 기준으로 계산 → 전투 중에도 영구 강화 때 나올 순서가 그대로 보임
    ///  - 계산은 게임과 같음 (CardData.Enhance): 후보 = MaxCount 에 닿지 않은 강화, Random(IDSeed) 를 회차만큼 넘긴 뒤 Next(0, 후보 수)
    ///    조건 없는 일반 강화 기준. 유물·이벤트가 후보를 거르는 강화는 따로 맞추지 않음
    ///  - 이름 글자만 바꿈: 카드(CardUI)와 상세설명(CardDetailUI)의 이름 줄. 게임이 이름을 다시 쓸 때(언어 변경 등)도 따라 붙음
    ///  - 미리보기용 카드(씨앗값이 없는 카드)와 강화할 수 없는 아이템(방해물, 강화 후보 없음)은 표시하지 않음
    /// </summary>
    [BepInPlugin(Guid, "Enhance Order", "0.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.enhanceorder";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "강화 순서 표시";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Patches));
        }
    }

    internal static class Patches
    {
        [HarmonyPostfix, HarmonyPatch(typeof(CardUI), nameof(CardUI.Refresh))]
        private static void CardUI_Refresh(CardUI __instance)
        {
            try
            {
                var t = Traverse.Create(__instance);
                if (t.Property("IsUnknown").GetValue<bool>()) return;   // "???" 카드
                Name.Decorate(__instance.nameUI, t.Property("ItemParameter").GetValue<ItemParam>()?.CardData);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(CardDetailUI), "Apply")]
        private static void CardDetailUI_Apply(CardDetailUI __instance, ItemParam itemParameter)
        {
            try { Name.Decorate(__instance.itemNameUI, itemParameter?.CardData); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        // 전투 시작: 게임이 덱 카드를 순서대로 복제해 뽑을 덱에 넣음 → 복제본 ID 와 원래 카드를 짝지어 둠
        [HarmonyPostfix, HarmonyPatch(typeof(PartyData), MethodType.Constructor,
            new[] { typeof(PartyBehavior), typeof(List<CardData>), typeof(HashSet<UnityEngine.Vector2Int>), typeof(int) })]
        private static void PartyData_Ctor(PartyData __instance, List<CardData> deck)
        {
            try { Origin.Remember(deck, __instance.drawDeck); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    /// <summary>전투용 복제 카드 → 원래 덱 카드</summary>
    internal static class Origin
    {
        private static readonly Dictionary<string, CardData> byCloneId = new Dictionary<string, CardData>();
        // 이어하기로 전투를 불러온 경우(짝 기록 없음): 복제본 ID 끝 번호 = 시작 번호 + 덱 순번. 그 시작 번호를 추정해 둠
        private static PartyData guessedParty;
        private static int guessedBase;

        public static void Remember(List<CardData> deck, IEnumerable<CardData> cloneSource)
        {
            byCloneId.Clear();
            if (deck == null || cloneSource == null) return;
            var clones = new List<CardData>(cloneSource);
            for (int i = 0; i < deck.Count && i < clones.Count; i++)
                if (deck[i] != null && clones[i] != null && !string.IsNullOrEmpty(clones[i].ID))
                    byCloneId[clones[i].ID] = deck[i];
        }

        public static CardData Of(CardData card)
        {
            var play = PlayData.Instance.Value;
            if (play?.deck == null) return card;
            var deck = new List<CardData>(play.deck);
            if (deck.Contains(card)) return card;
            if (byCloneId.TryGetValue(card.ID, out var found) && deck.Contains(found)) return found;
            var party = play.partyData?.Value;
            // 전투 중, 그 전투의 카드일 때만 추정 (상점·보상 카드를 덱 카드로 잘못 잇지 않게)
            if (party == null || !party.IsBattle || !Split(card.ID, out string src, out int n) || src != play.seedSource) return card;
            if (!new List<CardData>(BattleCards(party)).Contains(card)) return card;
            if (guessedParty != party) { guessedParty = party; guessedBase = GuessBase(party, deck, play.seedSource); }
            int k = n - guessedBase;
            if (guessedBase == int.MinValue || k < 0 || k >= deck.Count || deck[k].ItemBehaviorKey != card.ItemBehaviorKey) return card;
            return deck[k];
        }

        // 전투 카드마다 (끝 번호 - 같은 아이템인 덱 순번) 을 세어 가장 많이 맞는 값을 시작 번호로
        private static int GuessBase(PartyData party, IList<CardData> deck, string src)
        {
            var votes = new Dictionary<int, int>();
            foreach (var c in BattleCards(party))
            {
                if (c == null || !Split(c.ID, out string s, out int n) || s != src) continue;
                for (int k = 0; k < deck.Count; k++)
                    if (deck[k].ItemBehaviorKey == c.ItemBehaviorKey)
                    {
                        votes.TryGetValue(n - k, out int v);
                        votes[n - k] = v + 1;
                    }
            }
            int best = int.MinValue, bestVotes = 0;
            foreach (var kv in votes) if (kv.Value > bestVotes) { best = kv.Key; bestVotes = kv.Value; }
            return best;
        }

        private static IEnumerable<CardData> BattleCards(PartyData party)
        {
            foreach (var list in new IEnumerable<CardData>[] { party.hand, party.drawDeck, party.discardDeck, party.extinctionDeck })
                if (list != null) foreach (var c in list) yield return c;
            if (party.inventory?.list != null)
                foreach (var item in party.inventory.list) if (item?.cardData != null) yield return item.cardData;
        }

        // "씨앗:번호" 형식의 ID 를 나눔
        private static bool Split(string id, out string src, out int n)
        {
            src = null; n = 0;
            int i = id?.LastIndexOf(':') ?? -1;
            if (i <= 0) return false;
            src = id.Substring(0, i);
            return int.TryParse(id.Substring(i + 1), out n);
        }
    }

    internal static class Name
    {
        // TextUI.Play 가 남겨 두는 "글자 다시 쓰기" 동작 (언어 변경 때 불림). 여기에 순서 붙이기를 이어 붙임
        private static readonly AccessTools.FieldRef<TextUI, Action> SetLanguage =
            AccessTools.FieldRefAccess<TextUI, Action>("<SetLanguage>k__BackingField");

        // 게임이 강화할 때마다 1씩 늘리는 누적 횟수 (재설정해도 줄지 않음, 세이브에 저장됨)
        private static readonly AccessTools.FieldRef<CardData, int> EnhanceCount =
            AccessTools.FieldRefAccess<CardData, int>("enhanceCount");

        public static void Decorate(TextUI ui, CardData card)
        {
            if (ui == null || !Plugin.Enabled.Value) return;
            string suffix = Suffix(card);
            if (suffix == null) return;
            Append(ui, suffix);
            var original = SetLanguage(ui);
            SetLanguage(ui) = () =>
            {
                original?.Invoke();
                if (Plugin.Enabled.Value) Append(ui, suffix);
            };
        }

        private static void Append(TextUI ui, string suffix)
        {
            string text = ui.text;
            if (string.IsNullOrEmpty(text) || text.EndsWith(suffix)) return;
            ui.text = text + suffix;
        }

        /// <summary>"[213]" (후보가 10개 이상이면 "[10,2,1]"). 표시할 수 없으면 null</summary>
        public static string Suffix(CardData card)
        {
            var order = Order(card);
            if (order == null || order.Count == 0) return null;
            bool wide = order.Exists(n => n >= 9);
            var parts = order.ConvertAll(n => (n + 1).ToString());
            return "[" + string.Join(wide ? "," : "", parts) + "]";
        }

        /// <summary>지금 강화 단계의 1~3회차 후보 순번(0부터): 이미 한 회차는 실제 결과, 남은 회차는 게임의 CardData.Enhance 와 같은 방법</summary>
        public static List<int> Order(CardData card)
        {
            if (card == null || string.IsNullOrEmpty(card.ID) || System.Guid.TryParse(card.ID, out _)) return null;   // 미리보기 카드는 임시 ID(Guid)
            card = Origin.Of(card);   // 전투용 복제 카드면 원래 덱 카드로
            var behavior = card.ItemBehavior;
            if (behavior == null || behavior.ItemType == ItemType.Obstruction) return null;
            var list = behavior.PossibleEnhances;
            if (list == null || list.Count == 0) return null;
            int seed = card.IDSeed;
            // 이미 한 강화는 실제 결과 그대로 (조건 붙은 강화로 계산과 달라졌어도 맞게 보임)
            var picked = new List<int>();
            foreach (int x in card.enhances) if (picked.Count < 3 && 0 <= x && x < list.Count) picked.Add(x);
            // 남은 회차: 게임은 다음 강화를 누적 횟수(enhanceCount)만큼 넘긴 자리에서 뽑음 (재설정해도 누적 횟수는 그대로)
            int next = EnhanceCount(card);
            var candidates = new List<int>();
            for (int round = picked.Count; round < 3; round++, next++)
            {
                candidates.Clear();
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p == null) continue;
                    int used = 0;
                    foreach (int x in picked) if (x == i) used++;
                    if (-1 >= p.MaxCount || p.MaxCount > used) candidates.Add(i);
                }
                if (candidates.Count == 0) break;
                picked.Add(candidates[Extension.GetRandom(0, candidates.Count, seed, next)]);
            }
            return picked;
        }
    }
}
