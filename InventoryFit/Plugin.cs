using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PocketLegend.InventoryFit
{
    /// <summary>
    /// 전투 인벤토리가 커졌을 때(최대 7x7) 위쪽 유물, 오른쪽 캐릭터/체력바를 가리는 문제를 줄인다.
    ///  - Alt 키로 전투 인벤토리(안의 아이템 포함)를 반투명하게 + 클릭이 통과되게 해서 가려진 것을 볼 수 있게 함
    ///  - 방식 2가지: Hold(누르고 있는 동안) / Toggle(누를 때마다 전환)
    ///  - 오른쪽 위 "나의 인벤토리" 화면에 사용법 안내 문구와 방식 전환 버튼을 표시
    ///
    /// 0.2.0: 자동 축소(사이즈 조절)와 "유물 위 자동 반투명"은 사용자 결정으로 보류 → 코드에서 삭제.
    ///        (0.1.0 코드는 커밋 전이라 별도 사본으로 보관)
    /// 0.3.0: Alt = "전투 화면 확인 모드". 인벤토리만이 아니라 전투 화면의 UI 전체(손패, 인벤토리, 유물 줄, 버튼,
    ///        상단 정보, 그 안에 붙은 모드 표시)를 반투명하게 하고, 캐릭터·적(체력바/방어도/버프/공격 의도 포함)만 그대로 둔다.
    ///        반투명 정도(PeekAlpha)를 모드 관리에서 −/+ 로 조절 (5%씩).
    /// 0.4.2: 등급(희귀·고유·전설) 카드 그림은 발광 셰이더(UI/Default_Glow_Dissolve)라 반투명하게 하면 흐려지지 않고
    ///        쨍한 단색으로 튀던 문제 → 확인 모드 동안만 그 그림을 기본 UI 머티리얼로 바꿔 다른 UI 와 똑같이 흐려지게 하고,
    ///        끝나면 원래 머티리얼로 되돌림.
    /// </summary>
    [BepInPlugin(Guid, "Inventory Fit", "0.4.2")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.inventoryfit";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보
        public const string ModCategory = "UX";
        public const string NameKo = "인벤토리 맞춤";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Options/PeekMode;Options/PeekAlpha[0~1,0.05];Guide/ShowGuide";

        public const string ModeHold = "Hold";
        public const string ModeToggle = "Toggle";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<KeyboardShortcut> PeekKey;
        internal static ConfigEntry<string> PeekMode;
        internal static ConfigEntry<float> PeekAlpha;
        internal static ConfigEntry<bool> ShowGuide;
        internal static ConfigEntry<Vector2> GuideOffset;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            PeekKey = Config.Bind("Options", "PeekKey", new KeyboardShortcut(KeyCode.LeftAlt), "전투 화면 확인 모드 키 (캐릭터·적만 남기고 나머지 UI 반투명)");
            PeekMode = Config.Bind("Options", "PeekMode", ModeHold, new ConfigDescription(
                "Hold = 누르고 있는 동안만 반투명 / Toggle = 누를 때마다 반투명 ↔ 원래대로 ('나의 인벤토리' 화면 버튼으로도 변경 가능)",
                new AcceptableValueList<string>(ModeHold, ModeToggle)));
            PeekAlpha = Config.Bind("Options", "PeekAlpha", 0.25f, new ConfigDescription("확인 모드일 때 UI 불투명도 (0 = 안 보임, 1 = 그대로). 모드 관리에서 5%씩 조절", new AcceptableValueRange<float>(0f, 1f)));
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "'나의 인벤토리' 화면에 사용법 안내와 방식 버튼, 전투 화면 왼쪽 아래에 'Alt: 화면 확인' 한 줄 표시");
            GuideOffset = Config.Bind("Guide", "ExtraOffset", Vector2.zero, "안내 위치 추가 이동값 (px)");
            gameObject.AddComponent<Peeker>();
        }

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (key == "PeekAlpha")
            {
                if (value == null) return korean ? "확인 모드 불투명도" : "Check mode opacity";
                return float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a)
                    || float.TryParse(value, out a) ? Mathf.RoundToInt(a * 100f) + "%" : null;
            }
            if (key == "ShowGuide") return value == null ? (korean ? "사용법 안내" : "Usage hint") : null;
            if (key != "PeekMode") return null;
            if (value == null) return korean ? "Alt 동작" : "Alt mode";
            return ModeText(value, korean);
        }

        private static string BattleText()
        {
            string key = PeekKey.Value.MainKey.ToString().Replace("Left", "").Replace("Right", "");
            bool ko = false;
            try { ko = Option.Instance?.languageKey == "KOR"; } catch { }
            return ko ? key + ": 화면 확인" : key + ": Peek battlefield";
        }

        internal static string ModeText(string mode, bool korean) => mode == ModeToggle
            ? (korean ? "누를 때마다 전환 (Toggle)" : "Toggle")
            : (korean ? "누르고 있는 동안 (Hold)" : "Hold");

        internal static bool IsToggle => PeekMode.Value == ModeToggle;

        internal static string KeyName
        {
            get
            {
                var key = PeekKey.Value.MainKey;
                return key == KeyCode.LeftAlt || key == KeyCode.RightAlt ? "Alt" : key.ToString();
            }
        }

        internal static bool IsKorean
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return Application.systemLanguage == SystemLanguage.Korean; }
            }
        }

        // PlayerInventoryUI 는 처음 열릴 때 만들어지므로 찾을 때까지 매 프레임 확인
        private PlayerInventoryUI attached;
        private void Update()
        {
            try { BattleHint.Update("ModHint_1_InventoryFit", 1, Enabled.Value && ShowGuide.Value, BattleText); }
            catch (Exception e) { Log.LogError(e); }
            var ui = Getable.Get<PlayerInventoryUI>();
            if (ui == null || ui == attached) return;
            attached = ui;
            try { Guide.Create(ui); }
            catch (Exception e) { Log.LogError(e); }
        }
    }

    /// <summary>
    /// 전투 화면 왼쪽 아래 게임 조작 안내(BattleUI.guideDefaultKeyUI, "잡기 / 사용") 바로 위에 한 줄.
    /// 여러 모드의 줄은 이름(ModHint_순번_모드)의 순번대로 아래에서 위로 쌓임.
    /// 게임 UI 는 옮기지 않고(레이아웃 무시), 인벤토리와 겹치면 숨김. 게임 안내와 같은 글꼴·색
    /// </summary>
    internal static class BattleHint
    {
        private static readonly Vector3[] corners = new Vector3[4];
        private static float timer;

        public static void Update(string name, int slot, bool want, Func<string> text)
        {
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = 0.2f;
            var battle = Getable.Get<BattleUI>();
            var guide = battle != null ? battle.guideDefaultKeyUI : null;
            if (guide == null || guide.parent == null) return;
            var parent = (RectTransform)guide.parent;
            var label = parent.Find(name)?.GetComponent<TextMeshProUGUI>();
            if (!want || !guide.gameObject.activeInHierarchy)
            {
                if (label != null && label.gameObject.activeSelf) label.gameObject.SetActive(false);
                return;
            }
            var sample = guide.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.font != null);
            if (sample == null) return;
            if (label == null) label = Create(parent, name, sample);
            label.fontSizeMax = sample.fontSize * 0.8f;
            label.text = text();
            // 게임 안내의 위쪽 왼쪽 (부모 기준)
            // 실제로 그려진 글자 범위 기준 (게임 안내 글자는 칸 밖으로 넘쳐 그려짐)
            float top = float.MinValue, left = float.MaxValue;
            foreach (var t in guide.GetComponentsInChildren<TMP_Text>(false))
            {
                if (t == label) continue;
                var b = t.textBounds;
                if (b.size.x <= 0f) continue;
                Vector2 hi = parent.InverseTransformPoint(t.transform.TransformPoint(b.max));
                Vector2 lo = parent.InverseTransformPoint(t.transform.TransformPoint(b.min));
                top = Mathf.Max(top, Mathf.Max(hi.y, lo.y)); left = Mathf.Min(left, Mathf.Min(hi.x, lo.x));
            }
            guide.GetWorldCorners(corners);
            foreach (var w in corners) { Vector2 p = parent.InverseTransformPoint(w); top = Mathf.Max(top, p.y); if (left == float.MaxValue) left = p.x; }
            float size = sample.fontSize * 0.8f, line = size * 1.2f;   // 게임 안내보다 조금 작게 (모드 안내임을 구분, 인벤토리와 거리 확보)
            int index = 0;   // 켜져 있는 다른 모드 줄 가운데 순번이 더 작은 것의 개수
            for (int i = 0; i < parent.childCount; i++)
            {
                var c = parent.GetChild(i);
                if (c == label.transform || !c.gameObject.activeSelf || !c.name.StartsWith("ModHint_")) continue;
                var parts = c.name.Split('_');
                if (parts.Length > 1 && int.TryParse(parts[1], out var other) && other < slot) index++;
            }
            var rt = label.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 0f);
            rt.sizeDelta = new Vector2(340f, line);
            rt.localPosition = new Vector3(left, top + 4f + index * line, 0f);
            // 인벤토리와 겹치면 숨김 (가리지 않기)
            bool overlap = false;
            var inv = Getable.Get<InventoryBattleUI>();
            if (inv != null && inv.inventoryUI != null)
                {
                var r = WorldRect(rt);
                float m = r.height * 0.25f;   // 테두리에 붙지 않게 여유
                overlap = Rect.MinMaxRect(r.xMin, r.yMin, r.xMax, r.yMax + m).Overlaps(WorldRect((RectTransform)inv.inventoryUI.transform));
            }
            if (label.gameObject.activeSelf == overlap) label.gameObject.SetActive(!overlap);
        }

        private static Rect WorldRect(RectTransform rt)
        {
            rt.GetWorldCorners(corners);
            float x0 = Mathf.Min(corners[0].x, corners[2].x), x1 = Mathf.Max(corners[0].x, corners[2].x);
            float y0 = Mathf.Min(corners[0].y, corners[2].y), y1 = Mathf.Max(corners[0].y, corners[2].y);
            return Rect.MinMaxRect(x0, y0, x1, y1);
        }

        private static TextMeshProUGUI Create(RectTransform parent, string name, TMP_Text sample)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<TextMeshProUGUI>();
            t.font = sample.font;
            t.fontSharedMaterial = sample.fontSharedMaterial;
            t.spriteAsset = sample.spriteAsset;
            t.fontSize = sample.fontSize;
            t.enableAutoSizing = true;
            t.fontSizeMin = Mathf.Max(10f, sample.fontSize * 0.6f);
            t.fontSizeMax = sample.fontSize;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.enableWordWrapping = false;
            t.alignment = TextAlignmentOptions.BottomLeft;
            t.color = sample.color;
            t.raycastTarget = false;
            return t;
        }
    }

    /// <summary>
    /// Alt 키 상태에 따라 "전투 화면 확인 모드": 전투 화면의 UI 를 반투명하게 (캐릭터·적은 그대로).
    ///  - 반투명 대상(루트): BattleUI(손패·인벤토리·턴 종료 등 버튼, 그 안의 모드 표시), InventoryBattleUI,
    ///    ResourceUI(상단 정보, ItemCount 표시 포함), PlayerRelicUI(유물 줄, RelicValue 숫자 포함), HandUI(손패)
    ///  - 남기는 것: BattleCanvasUI(내 캐릭터, 적, 체력바/방어도, 버프, 공격 의도와 수치).
    ///    루트 안에 BattleCanvasUI 가 들어 있으면 그 길만 피해서 나머지 형제들만 반투명하게 함
    /// </summary>
    internal class Peeker : MonoBehaviour
    {
        private class Faded
        {
            public CanvasGroup Group;
            public bool Added;
            public float Alpha;
            public bool Raycast;
        }

        private readonly List<Faded> faded = new List<Faded>();

        // 발광 셰이더 그림: CanvasGroup 투명도를 받으면 단색으로 튀어서 확인 모드 동안만 기본 머티리얼로 바꿔 둠
        private const string GlowShader = "UI/Default_Glow_Dissolve";
        private readonly List<KeyValuePair<Graphic, Material>> swapped = new List<KeyValuePair<Graphic, Material>>();
        private float nextScan;
        private bool peeking;
        private float appliedAlpha = -1f;

        private bool toggled;  // Toggle 방식에서 현재 켜져 있는지
        private bool armed;    // Toggle 방식: 키를 누른 뒤 다른 키 없이 뗐는지 확인용

        private void LateUpdate()
        {
            try { Tick(); }
            catch (Exception e)
            {
                Plugin.Log.LogError(e);
                Restore();
                enabled = false; // 매 프레임 오류가 쌓이지 않게 이 기능만 멈춤
            }
        }

        private void Tick()
        {
            // 전투 화면에서만 (지도/상점 등에서는 동작하지 않음)
            var battle = Getable.Get<InventoryBattleUI>();
            var inv = battle != null && battle.isActiveAndEnabled ? battle.inventoryUI : null;
            if (!Plugin.Enabled.Value || inv == null || !inv.gameObject.activeInHierarchy)
            {
                Restore();
                toggled = false;
                armed = false;
                return;
            }

            bool on;
            if (Plugin.IsToggle)
            {
                var key = Plugin.PeekKey.Value.MainKey;
                bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);   // Ctrl+Alt 는 유물 강제 보기(RelicPeek) 몫
                if (Input.GetKeyDown(key)) armed = !ctrl;
                else if (armed && ctrl) armed = false;
                else if (armed && Input.anyKeyDown) armed = false; // Alt+Tab 처럼 다른 키와 같이 누른 경우는 전환하지 않음
                if (Input.GetKeyUp(key))
                {
                    if (armed && Application.isFocused) toggled = !toggled;
                    armed = false;
                }
                on = toggled;
            }
            else
            {
                toggled = false;
                on = Plugin.PeekKey.Value.IsPressed();
            }

            // 아이템을 드래그하는 동안에는 원래대로 (놓을 자리가 잘 보이게)
            bool want = on && PickUI.Current == null;
            if (want && peeking && !Mathf.Approximately(appliedAlpha, Plugin.PeekAlpha.Value)) Restore(); // 불투명도를 바꾸면 다시 적용
            if (want && peeking && Time.unscaledTime >= nextScan) SwapGlow(); // 확인 모드 중에 새로 뽑거나 다시 그린 카드
            if (want == peeking) return;
            if (want) Apply(battle); else Restore();
        }

        private void Apply(InventoryBattleUI battle)
        {
            peeking = true;
            appliedAlpha = Plugin.PeekAlpha.Value;
            var keep = Getable.Get<BattleCanvasUI>()?.transform;

            var roots = new List<Transform>();
            AddRoot(roots, battle.battleUI != null ? battle.battleUI.transform : null);
            AddRoot(roots, battle.transform);
            AddRoot(roots, Getable.Get<ResourceUI>()?.transform);
            AddRoot(roots, Getable.Get<PlayerRelicUI>()?.transform);
            AddRoot(roots, FindObjectOfType<HandUI>()?.transform); // 손패 (BattleUI 밖에 있는 경우 대비)
            // 다른 루트 안에 들어 있는 루트는 빼기 (CanvasGroup 투명도는 부모와 곱해져서 두 번 흐려짐)
            roots = roots.Where(r => !roots.Any(o => o != r && r.IsChildOf(o))).ToList();

            foreach (var root in roots) FadeAvoiding(root, keep);
            SwapGlow();
        }

        /// <summary>반투명하게 한 UI 안의 발광 셰이더 그림을 기본 머티리얼로 (원래 것은 기억해 두었다가 Restore 에서 되돌림)</summary>
        private void SwapGlow()
        {
            nextScan = Time.unscaledTime + 0.25f;
            foreach (var entry in faded)
            {
                if (entry.Group == null) continue;
                foreach (var g in entry.Group.GetComponentsInChildren<Graphic>(false))
                {
                    var m = g.material;
                    if (m == null || m.shader == null || m.shader.name != GlowShader) continue;
                    swapped.Add(new KeyValuePair<Graphic, Material>(g, m));
                    g.material = null; // = 기본 UI 머티리얼
                }
            }
        }

        private static void AddRoot(List<Transform> roots, Transform t)
        {
            if (t != null && t.gameObject.activeInHierarchy && !roots.Contains(t)) roots.Add(t);
        }

        /// <summary>root 를 반투명하게. 단 keep(캐릭터·적 화면)이 안에 있으면 keep 으로 가는 길은 건너뛰고 나머지만</summary>
        private void FadeAvoiding(Transform root, Transform keep)
        {
            if (keep != null && root == keep) return;
            if (keep != null && keep.IsChildOf(root))
            {
                for (int i = 0; i < root.childCount; i++) FadeAvoiding(root.GetChild(i), keep);
                return;
            }
            if (!root.gameObject.activeSelf) return;
            var group = root.GetComponent<CanvasGroup>();
            var entry = new Faded { Group = group, Added = group == null };
            if (entry.Added) entry.Group = group = root.gameObject.AddComponent<CanvasGroup>();
            entry.Alpha = group.alpha;
            entry.Raycast = group.blocksRaycasts;
            group.alpha = entry.Alpha * appliedAlpha;
            group.blocksRaycasts = false; // 마우스가 통과해서 아래 캐릭터·버프·공격 의도에 닿게 (설명창 보기)
            faded.Add(entry);
        }

        private void Restore()
        {
            peeking = false;
            foreach (var entry in faded)
            {
                if (entry.Group == null) continue;
                if (entry.Added) Destroy(entry.Group);
                else
                {
                    entry.Group.alpha = entry.Alpha;
                    entry.Group.blocksRaycasts = entry.Raycast;
                }
            }
            faded.Clear();
            // 같은 그림이 여러 번 기록됐으면(확인 모드 중 게임이 다시 씌운 경우) 마지막 것이 맞으므로 뒤에서부터.
            // 그 사이 게임이 다른 머티리얼을 씌웠으면(기본 머티리얼이 아니면) 게임 것을 그대로 둠
            for (int i = swapped.Count - 1; i >= 0; i--)
            {
                var g = swapped[i].Key;
                if (g != null && g.material == g.defaultMaterial) g.material = swapped[i].Value;
            }
            swapped.Clear();
        }
    }

    /// <summary>"나의 인벤토리" 화면의 사용법 안내 + 방식 전환 버튼</summary>
    internal class Guide : MonoBehaviour
    {
        private const float Width = 620f, Gap = 14f;
        private PlayerInventoryUI owner;
        private GameObject content;
        private TextMeshProUGUI text;
        private TextMeshProUGUI buttonText;
        private string lastKey;
        private readonly Vector3[] corners = new Vector3[4];

        public static void Create(PlayerInventoryUI ui)
        {
            var parent = (RectTransform)ui.transform;
            var fontSource = ui.GetComponentInChildren<TMP_Text>(true);
            if (fontSource == null)
            {
                var resource = Getable.Get<ResourceUI>();
                fontSource = resource != null ? resource.GetComponentInChildren<TMP_Text>(true) : null;
            }

            var root = new GameObject("InventoryFit_Guide", typeof(RectTransform));
            var rt = (RectTransform)root.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(Width, 110f);
            rt.SetAsLastSibling();

            var guide = root.AddComponent<Guide>();
            guide.owner = ui;
            guide.content = root;

            // 안내 문구
            guide.text = CreateText(rt, "Text", fontSource, 21f);
            var trt = guide.text.rectTransform;
            trt.anchorMin = new Vector2(0f, 1f);
            trt.anchorMax = new Vector2(1f, 1f);
            trt.pivot = new Vector2(0.5f, 1f);
            trt.sizeDelta = new Vector2(0f, 60f);
            trt.anchoredPosition = Vector2.zero;
            guide.text.enableWordWrapping = true;

            // 방식 전환 버튼 (BetterCardSkip 의 버튼과 같은 모양)
            var buttonGo = new GameObject("ModeButton", typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline));
            var brt = (RectTransform)buttonGo.transform;
            brt.SetParent(rt, false);
            brt.anchorMin = brt.anchorMax = new Vector2(0.5f, 1f);
            brt.pivot = new Vector2(0.5f, 1f);
            brt.sizeDelta = new Vector2(380f, 42f);
            brt.anchoredPosition = new Vector2(0f, -64f);
            buttonGo.GetComponent<Image>().color = new Color(0.10f, 0.08f, 0.06f, 0.9f);
            var outline = buttonGo.GetComponent<Outline>();
            outline.effectColor = new Color(0.85f, 0.70f, 0.35f, 0.9f);
            outline.effectDistance = new Vector2(2f, -2f);
            var button = buttonGo.GetComponent<Button>();
            var colors = button.colors;
            colors.highlightedColor = new Color(1.4f, 1.3f, 1.1f, 1f);
            colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            button.colors = colors;
            button.onClick.AddListener(() =>
            {
                Plugin.PeekMode.Value = Plugin.IsToggle ? Plugin.ModeHold : Plugin.ModeToggle; // 설정 파일에 바로 저장됨
                Plugin.Log.LogInfo("Alt 동작 => " + Plugin.PeekMode.Value);
            });

            guide.buttonText = CreateText(brt, "Text", fontSource, 20f);
            var btrt = guide.buttonText.rectTransform;
            btrt.anchorMin = Vector2.zero;
            btrt.anchorMax = Vector2.one;
            btrt.offsetMin = btrt.offsetMax = Vector2.zero;
            guide.buttonText.color = new Color(1f, 0.85f, 0.45f);

            Plugin.Log.LogInfo("'나의 인벤토리' 화면에 안내 추가");
        }

        private static TextMeshProUGUI CreateText(RectTransform parent, string name, TMP_Text fontSource, float size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            if (fontSource != null && fontSource.font != null)
            {
                tmp.font = fontSource.font;
                tmp.fontSharedMaterial = fontSource.font.material;
            }
            tmp.fontSize = size;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.raycastTarget = false;
            return tmp;
        }

        private void LateUpdate()
        {
            bool show = Plugin.Enabled.Value && Plugin.ShowGuide.Value;
            for (int i = 0; i < transform.childCount; i++)
                transform.GetChild(i).gameObject.SetActive(show);
            if (!show) return;

            bool ko = Plugin.IsKorean;
            string key = $"{ko}|{Plugin.PeekMode.Value}|{Plugin.KeyName}";
            if (key != lastKey)
            {
                lastKey = key;
                string k = $"<color=#FFD27F><b>{Plugin.KeyName}</b></color>";
                text.text = Plugin.IsToggle
                    ? (ko ? $"{k} 키를 누를 때마다 전투 화면 확인 모드가 켜짐 / 꺼짐.\n(캐릭터·적만 남기고 손패·인벤토리·유물 등 UI 가 반투명해지며, 클릭이 통과합니다)"
                          : $"Press {k} to switch battle check mode on / off.\n(Everything but characters and enemies becomes see-through, and clicks pass through)")
                    : (ko ? $"{k} 키를 누르고 있는 동안 전투 화면 확인 모드.\n(캐릭터·적만 남기고 손패·인벤토리·유물 등 UI 가 반투명해지며, 클릭이 통과합니다)"
                          : $"Hold {k} for battle check mode.\n(Everything but characters and enemies becomes see-through, and clicks pass through)");
                buttonText.text = (ko ? "방식 : " : "Mode : ") + Plugin.ModeText(Plugin.PeekMode.Value, ko);
            }
            Reposition();
        }

        /// <summary>"나의 인벤토리"의 인벤토리 칸 바로 아래 가운데. 화면 밖으로 나가지 않게 안쪽으로 당김</summary>
        private void Reposition()
        {
            var rt = (RectTransform)transform;
            var parent = (RectTransform)rt.parent;
            var inv = owner != null ? owner.inventoryUI : null;
            Transform source = inv != null ? (HasActiveChild(inv.bezelParent) ? inv.bezelParent : inv.elementParent) : null;

            Vector2 local = new Vector2(parent.rect.center.x, parent.rect.yMin + rt.sizeDelta.y + 40f);
            if (source != null && HasActiveChild(source))
            {
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue;
                for (int i = 0; i < source.childCount; i++)
                {
                    var child = source.GetChild(i) as RectTransform;
                    if (child == null || !child.gameObject.activeSelf) continue;
                    child.GetWorldCorners(corners);
                    foreach (var corner in corners)
                    {
                        Vector2 p = parent.InverseTransformPoint(corner);
                        minX = Mathf.Min(minX, p.x);
                        maxX = Mathf.Max(maxX, p.x);
                        minY = Mathf.Min(minY, p.y);
                    }
                }
                local = new Vector2((minX + maxX) * 0.5f, minY - Gap);
            }

            Vector2 pos = local - parent.rect.center + Plugin.GuideOffset.Value;
            Rect pr = parent.rect;
            Vector2 size = rt.sizeDelta;
            // 부모가 안내보다 클 때만 (화면 전체 크기 패널일 때) 안쪽으로 당김
            if (pr.width > size.x && pr.height > size.y)
            {
                float halfX = pr.width * 0.5f - size.x * 0.5f - 4f;
                float minPosY = -pr.height * 0.5f + size.y + 4f; // 피벗이 위쪽이라 아래로 size.y 만큼 차지
                pos.x = Mathf.Clamp(pos.x, -halfX, halfX);
                pos.y = Mathf.Max(pos.y, minPosY);
            }
            rt.anchoredPosition = pos;
        }

        private static bool HasActiveChild(Transform t)
        {
            if (t == null) return false;
            for (int i = 0; i < t.childCount; i++)
                if (t.GetChild(i).gameObject.activeSelf) return true;
            return false;
        }
    }
}
