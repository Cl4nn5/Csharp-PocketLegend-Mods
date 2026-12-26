using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PocketLegend.BattleRestart
{
    /// <summary>
    /// 전투 화면의 공식 "턴 재시작" 버튼 옆에 "전투 재시작" 버튼을 붙인다. 누르면 지금 전투를 첫 턴부터 다시 한다.
    ///
    /// 공식 턴 재시작의 방식 (ResourceUI.Start 의 returnButtonUI.OnClick):
    ///  게임은 턴이 시작될 때마다 PlayData.Save() 로 세이브 파일을 쓰고, 턴 재시작은 그 파일을 다시 읽어 전투를 불러온다.
    /// 이 모드:
    ///  전투의 첫 턴 시작 저장(turnCount == 0 일 때의 첫 PlayData.Save) 순간에 같은 내용을 별도 파일(PlayData_BattleStart)로 한 벌 더 저장해 두고,
    ///  버튼을 누르면 그 파일을 공식 턴 재시작과 같은 순서로 불러온다. → 체력, 손패, 덱, 인벤토리, 적이 모두 전투 시작 상태로.
    ///  불러온 뒤 일반 세이브에도 바로 저장해서, 재시작 직후 게임을 꺼도 재시작한 상태로 이어진다.
    ///
    /// 온라인 협동에서는 저장도 버튼도 하지 않는다 (SingleOnly = 온라인 협동 제외). 싱글 협동은 혼자 하는 판이라 허용 (전투 시작 파일도 세이브별로 따로).
    /// </summary>
    [BepInPlugin(Guid, "Battle Restart", "0.2.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.battlerestart";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "전투 재시작";
        public const bool SingleOnly = true;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        private ResourceUI attached;
        private void Update()
        {
            var resource = Getable.Get<ResourceUI>();
            if (resource == null) return;
            if (resource != attached)
            {
                attached = resource;
                try { RestartButton.Create(resource); }
                catch (Exception e) { Log.LogError(e); }
            }
            RestartButton.Sync(resource);
        }
    }

    internal static class Patches
    {
        // 게임이 저장할 때마다: 전투 첫 턴의 첫 저장이면 전투 시작 상태로 한 벌 더 저장
        [HarmonyPostfix, HarmonyPatch(typeof(PlayData), nameof(PlayData.Save))]
        private static void PlayData_Save()
        {
            try { Snapshot.OnGameSaved(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    /// <summary>전투 시작 상태 파일 (게임 세이브 폴더 안 PlayData_BattleStart + 어느 전투인지 적은 .key)</summary>
    internal static class Snapshot
    {
        // 세이브마다 따로: 일반 = PlayData_BattleStart, 싱글 협동 = PlayDataSingleCoop_BattleStart
        private static string FileOf(PlayData play) => PlayData.SaveFileOf(play) + "_BattleStart";
        private static PartyData handled;   // 이미 저장했거나 우리가 불러온 전투 (그 뒤 저장은 무시)
        private static string cachedKey;    // 파일에 적힌 전투 표시 (매 프레임 파일을 읽지 않도록)
        private static string cachedFile;   // cachedKey 를 읽은 파일 (세이브가 바뀌면 다시 읽음)

        private static string KeyPath(string file) => Path.Combine(Option.DataSavePath, file + ".key");

        /// <summary>어느 판의 어느 전투인지: 판 시드 + 전투 순번 + 전투 이름</summary>
        private static string KeyOf(PlayData play)
        {
            var party = play?.partyData?.Value;
            if (party == null) return null;
            return $"{play.Seed}|{play.recordParty.Count}|{party.PartyBehavior?.name}";
        }

        /// <summary>
        /// 온라인 협동이 아닌 판인가 (일반 싱글 + 싱글 협동).
        /// 싱글 협동(혼자 모험가 둘, 세이브 PlayDataSingleCoop)은 CoopSession 을 쓰지 않아 IsRun=false, SaveFolder=null.
        /// 온라인 협동은 IsRun=true 이고 세이브도 협동 폴더(SaveFolder)에 따로 있음 → 상대에게 영향이 가므로 제외
        /// </summary>
        public static bool IsNotOnline(PlayData play) =>
            play != null && !Coop.IsRun && Coop.SaveFolder == null;

        public static void OnGameSaved()
        {
            if (!Plugin.Enabled.Value) return;
            var play = PlayData.Instance.Value;
            var party = play?.partyData?.Value;
            if (party == null || !party.IsBattle || party.IsTutorial || party.turnCount != 0 || party == handled) return;
            if (!IsNotOnline(play)) return;
            handled = party;
            string file = FileOf(play);
            JsonManager.Export(play, Option.DataSavePath, file, null);
            string key = KeyOf(play);
            File.WriteAllText(KeyPath(file), key);
            cachedKey = key;
            cachedFile = file;
            Plugin.Log.LogInfo("전투 시작 상태 저장: " + key);
        }

        /// <summary>지금 전투의 시작 상태 파일이 있는가 (이어하기로 불러온 같은 전투도 포함)</summary>
        public static bool HasFor(PlayData play)
        {
            if (play == null) return false;
            string file = FileOf(play);
            if (cachedFile != file)
            {
                cachedFile = file;
                try { cachedKey = File.Exists(KeyPath(file)) ? File.ReadAllText(KeyPath(file)).Trim() : null; }
                catch { cachedKey = null; }
            }
            string key = KeyOf(play);
            return key != null && key == cachedKey;
        }

        /// <summary>공식 턴 재시작(ResourceUI returnButtonUI.OnClick)과 같은 순서로, 전투 시작 파일을 불러옴</summary>
        public static void Restore()
        {
            Getable.Get<TransitionUI>().Play(TransitionType.Texture, () =>
            {
                try
                {
                    var playData = JsonManager.Import<PlayData>(Option.DataSavePath, FileOf(PlayData.Instance.Value), null);
                    if (playData == null) { Plugin.Log.LogWarning("전투 재시작 실패: 전투 시작 파일이 없습니다"); return; }
                    if (!BuildManager.CanLoad(playData)) { Plugin.Log.LogWarning("전투 재시작 실패: 불러올 수 없는 파일"); return; }
                    PlayData.Instance.Value = playData;
                    Getable.Get<BattleCanvasUI>().Clear();
                    handled = playData.partyData.Value; // 불러온 전투의 저장은 다시 덮어쓰지 않음
                    if (playData.partyData.Value == null)
                    {
                        var partyType = playData.GetPartyType(playData.mapState.Value.CurrentMapPoint.MapType);
                        Getable.Get<BattleUI>().Open(playData.GetPartyBehavior(partyType));
                    }
                    else Getable.Get<BattleUI>().Load(playData.partyData);
                    PlayData.Save(); // 일반 세이브도 재시작한 상태로 (바로 게임을 꺼도 이어지게)
                    Plugin.Log.LogInfo("전투 재시작");
                }
                catch (Exception e) { Plugin.Log.LogError(e); }
            });
        }
    }

    /// <summary>"턴 재시작" 버튼을 복제한 "전투 재시작" 버튼</summary>
    internal static class RestartButton
    {
        private const string Name = "BattleRestart_Button";
        private static ButtonImageUI button;

        public static void Create(ResourceUI resource)
        {
            var source = resource.returnButtonUI;
            if (source == null) return;
            var existing = source.transform.parent.Find(Name);
            if (existing != null) { button = existing.GetComponent<ButtonImageUI>(); return; }

            var go = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent, false);
            go.name = Name;
            button = go.GetComponent<ButtonImageUI>();
            button.OnClick = () =>
            {
                if (button.IsDisable || !Snapshot.IsNotOnline(PlayData.Instance.Value)) return;
                Snapshot.Restore();
            };
            button.OnEnter = null;
            button.OnExit = null;

            // 설명창: 복제본 안의 설명 연결(FuncLinkUI)을 "전투 재시작"으로. 없으면 붙임
            var link = go.GetComponentInChildren<FuncLinkUI>(true);
            if (link == null) link = go.AddComponent<FuncLinkUI>();
            link.GuideLinkParam = new GuideLinkParam
            {
                getName = () => Ko ? "전투 재시작" : "Restart battle",
                getDesc = () => Ko ? "현재 전투를 첫 턴부터 다시 시작합니다." : "Restart the current battle from the first turn.",
                direction = Vector2.down
            };

            // 자리: 턴 재시작 버튼 왼쪽으로 버튼 하나만큼. 자동 배치(LayoutGroup)에서는 빠져서(ignoreLayout)
            // 다른 버튼을 밀지 않음. 원래 버튼이 움직이면 Sync 에서 따라감
            var rt = (RectTransform)go.transform;
            var le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            Follow(rt, (RectTransform)source.transform);

            // 턴 재시작과 구분되도록 아이콘 아래에 작은 글자 (흰 글자 + 어두운 테두리)
            var font = resource.GetComponentInChildren<TMP_Text>(true);
            var textGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            var trt = (RectTransform)textGo.transform;
            trt.SetParent(rt, false);
            trt.anchorMin = new Vector2(0f, 0f);
            trt.anchorMax = new Vector2(1f, 0f);
            trt.pivot = new Vector2(0.5f, 1f);
            trt.sizeDelta = new Vector2(40f, 26f);
            trt.anchoredPosition = new Vector2(0f, 2f);
            var tmp = textGo.GetComponent<TextMeshProUGUI>();
            if (font != null && font.font != null) { tmp.font = font.font; tmp.fontSharedMaterial = font.font.material; }
            tmp.text = Ko ? "전투" : "Battle";
            tmp.fontSize = 20f;
            tmp.alignment = TextAlignmentOptions.Top;
            tmp.color = Color.white;
            tmp.outlineColor = new Color32(20, 16, 12, 255);
            tmp.outlineWidth = 0.25f;
            tmp.enableWordWrapping = false;
            tmp.raycastTarget = false;
            Plugin.Log.LogInfo("'전투 재시작' 버튼 추가");
        }

        /// <summary>매 프레임: 턴 재시작 버튼이 보일 때만, 그리고 이 전투의 시작 상태가 저장돼 있을 때만 표시. 사용 가능 여부도 똑같이</summary>
        public static void Sync(ResourceUI resource)
        {
            if (button == null || resource.returnButtonUI == null) return;
            var play = PlayData.Instance.Value;
            bool show = Plugin.Enabled.Value && resource.returnButtonUI.gameObject.activeSelf
                        && Snapshot.IsNotOnline(play) && Snapshot.HasFor(play);
            if (button.gameObject.activeSelf != show) button.gameObject.SetActive(show);
            if (show && button.IsDisable != resource.returnButtonUI.IsDisable) button.SetDisable(resource.returnButtonUI.IsDisable);
            if (show) Follow((RectTransform)button.transform, (RectTransform)resource.returnButtonUI.transform);
        }

        private static void Follow(RectTransform rt, RectTransform source)
        {
            rt.anchorMin = source.anchorMin;
            rt.anchorMax = source.anchorMax;
            rt.pivot = source.pivot;
            rt.sizeDelta = source.sizeDelta;
            var pos = source.anchoredPosition - new Vector2(source.rect.width + 12f, 0f);
            if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
        }

        private static bool Ko
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return Application.systemLanguage == SystemLanguage.Korean; }
            }
        }
    }

    /// <summary>협동 플레이 상태 (구버전에서도 죽지 않도록 리플렉션)</summary>
    internal static class Coop
    {
        private static readonly System.Reflection.PropertyInfo isRun = AccessTools.Property(AccessTools.TypeByName("CoopSession"), "IsRun");
        private static readonly System.Reflection.PropertyInfo saveFolder = AccessTools.Property(AccessTools.TypeByName("CoopSession"), "SaveFolder");

        public static bool IsRun
        {
            get { try { return isRun != null && (bool)isRun.GetValue(null); } catch { return false; } }
        }

        public static string SaveFolder
        {
            get { try { return saveFolder?.GetValue(null) as string; } catch { return null; } }
        }
    }
}
