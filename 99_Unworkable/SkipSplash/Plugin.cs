using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;

namespace PocketLegend.SkipSplash
{
    /// <summary>
    /// [실패, 배포 안 함 — 2026-12-25 확인] 모드를 켜도 로고가 그대로 나옴 (PrintWindow로 켠/끈 상태 비교 촬영).
    ///  Awake(약 2.4초) 시점에 isFinished=false → Stop 호출 후 true 로 바뀌지만, 로고는 첫 장면을 읽는 동안
    ///  엔진이 직접 그리고(그동안 관리 코드 프레임 0번) Stop 을 따르지 않음. 남은 방법은 게임 파일 수정뿐이라 하지 않음.
    /// 게임을 켤 때 뜨는 Unity 로고(엔진이 직접 그리는 스플래시 화면)를 건너뛴다.
    ///  - 게임 파일(globalgamemanagers 등)은 건드리지 않고 Unity 공식 API SplashScreen.Stop 만 호출
    ///  - BepInEx 는 Application 정적 생성자에서 시작하므로 로고가 그려지는 동안 이미 동작 중
    ///  - 켜기/끄기는 로고가 이미 지나간 뒤에 바뀌므로 "다음 실행부터" 적용 (이름에 표시)
    /// </summary>
    [BepInPlugin(Guid, "Skip Unity Logo (next launch)", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.skipsplash";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "Unity 로고 건너뛰기 (다음 실행부터)";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (게임을 켤 때 적용되므로 바꾸면 다음 실행부터 반영)");
            if (!Enabled.Value) return;
            Log.LogInfo($"시작 시 로고 끝남 = {SplashScreen.isFinished}");
            if (!SplashScreen.isFinished) SplashScreen.Stop(SplashScreen.StopBehavior.StopImmediate);
            StartCoroutine(Watch());
        }

        // 이 시점에는 로고가 아직 시작 전이라(isFinished 가 true) 위 호출이 효과 없을 수 있음.
        // 로고가 시작되는 순간(isFinished → false)을 20초 동안 매 프레임 지켜보다가 바로 멈춤
        private IEnumerator Watch()
        {
            float start = Time.realtimeSinceStartup;
            int stops = 0;
            while (Time.realtimeSinceStartup - start < 20f)
            {
                if (!SplashScreen.isFinished)
                {
                    if (stops == 0) Log.LogInfo($"로고 시작 감지 {Time.realtimeSinceStartup:0.00}초");
                    SplashScreen.Stop(SplashScreen.StopBehavior.StopImmediate);
                    stops++;
                }
                else if (stops > 0) break;
                yield return null;
            }
            Log.LogInfo($"끝: 로고 끝남 = {SplashScreen.isFinished}, 멈춤 호출 {stops}번, {Time.realtimeSinceStartup:0.00}초");
        }
    }
}
