using KovusPride.Publishing;
using UnityEngine;
using UnityEngine.UI;

namespace Colorify
{
    // Versión 0.03 (informe de Testers Community, 01/12/2026):
    // · Pantalla MORE (botón «?» del menú, junto al sonido): cómo se juega, normas del online, valorar y compartir
    //   (Android) y enlaces a la política de privacidad y a las condiciones de uso (donde se permiten enlaces).
    // · Fin de partida en Android: SHARE SCORE y, tras batir el récord desde la 3.ª partida, RATE (una vez).
    public partial class ColorifyGame
    {
        private const string PlayStoreId = "com.KovusPride.Colorify";
        private const string PrivacyUrl = "https://alejandrobaenaportfolio.com/games/colorify/privacy";
        private const string TermsUrl = "https://alejandrobaenaportfolio.com/games/colorify/terms";

        private CanvasGroup moreScreen;
        private Button menuMore, overShare, overRate;

        private static bool IsAndroidApp => Application.platform == RuntimePlatform.Android;

        private const string HelpText =
            "<b>HOW TO PLAY</b>\n" +
            "Tap the tile that matches the color at the top before the time bar runs out.\n" +
            "• Every hit gives you a little more time. A wrong tap costs time.\n" +
            "• Quick hits in a row raise your multiplier up to ×5.\n" +
            "• Boards grow up to 5×5 and start to change: new shapes, stripes, wobbles, spins, shrinking, " +
            "moving and hidden colors.\n" +
            "• Every Normal game adds points to your Collection: themes, rare colors, emblems and name colors.\n\n" +
            "<b>ONLINE</b>\n" +
            "• Duels are 1 vs 1; races have up to 8 players. Public matches give trophies.\n" +
            "• Monthly seasons: the top 3 of each month win a season emblem.\n" +
            "• Play fair and keep your name friendly. Offensive names are removed.";

        private void BuildMoreOverlay()
        {
            // Botón «?» del menú, a la izquierda del sonido
            menuMore = UIKit.Button("More", v.menu.transform, "", UIKit.PaperLight, new Vector2(120, 120), ShowMore, 40);
            UIKit.Place((RectTransform)menuMore.transform, 1f, 1f, new Vector2(120, 120), new Vector2(-240, -105));
            var q = UIKit.Text("Q", menuMore.transform, "?", 72, UIKit.WithAlpha(UIKit.Ink, 0.82f), black: true);
            UIKit.Place(q.rectTransform, 0.5f, 0.5f, new Vector2(100, 100), new Vector2(0, UIKit.DepthUnits(0.6f) * 0.5f));

            moreScreen = v.Overlay("More", 0.97f);
            var title = UIKit.Text("Title", moreScreen.transform, "MORE", 96, UIKit.Ink, black: true);
            UIKit.Place(title.rectTransform, 0.5f, 0.5f, new Vector2(1000, 130), new Vector2(0, 720));

            var helpCard = UIKit.Box("Help", moreScreen.transform, UIKit.PaperDark, 0.8f);
            UIKit.Place(helpCard.rectTransform, 0.5f, 0.5f, new Vector2(960, 760), new Vector2(0, 230));
            var help = UIKit.Text("Text", helpCard.transform, HelpText, 34, UIKit.Ink);
            UIKit.Stretch(help.rectTransform, 40f);
            help.alignment = TMPro.TextAlignmentOptions.TopLeft;
            help.enableWordWrapping = true;
            help.enableAutoSizing = true; help.fontSizeMin = 24f; help.fontSizeMax = 34f;
            help.lineSpacing = 8f;

            float y = -250f;
            if (IsAndroidApp)
            {
                var rate = UIKit.Button("Rate", moreScreen.transform, "RATE COLORIFY", ColorifyView.TitleColors[3], new Vector2(750, 130), () => RateApp("more"), 50);
                UIKit.Place((RectTransform)rate.transform, 0.5f, 0.5f, new Vector2(750, 130), new Vector2(0, y));
                y -= 155f;
                var share = UIKit.Button("Share", moreScreen.transform, "SHARE WITH FRIENDS", ColorifyView.TitleColors[1], new Vector2(750, 130), () => ShareApp("more", 0), 50);
                UIKit.Place((RectTransform)share.transform, 0.5f, 0.5f, new Vector2(750, 130), new Vector2(0, y));
                y -= 155f;
            }
            if (StorePlatform.AllowsExternalLinks)
            {
                var privacy = UIKit.Button("Privacy", moreScreen.transform, "PRIVACY POLICY", UIKit.PaperDark, new Vector2(460, 105), () => OpenLink(PrivacyUrl, "privacy"), 36);
                UIKit.Place((RectTransform)privacy.transform, 0.5f, 0.5f, new Vector2(460, 105), new Vector2(-245, y));
                var terms = UIKit.Button("Terms", moreScreen.transform, "TERMS OF USE", UIKit.PaperDark, new Vector2(460, 105), () => OpenLink(TermsUrl, "terms"), 36);
                UIKit.Place((RectTransform)terms.transform, 0.5f, 0.5f, new Vector2(460, 105), new Vector2(245, y));
                y -= 120f;
            }
            var credits = UIKit.Text("Credits", moreScreen.transform, $"Colorify {Application.version}  ·  Kovu's Pride", 30, UIKit.InkSoft);
            UIKit.Place(credits.rectTransform, 0.5f, 0.5f, new Vector2(900, 50), new Vector2(0, y - 10f));

            var back = UIKit.Button("Back", moreScreen.transform, "BACK", UIKit.PaperDark, new Vector2(420, 120), HideMore, 50);
            UIKit.Place((RectTransform)back.transform, 0.5f, 0f, new Vector2(420, 120), new Vector2(0, 110));

            // Fin de partida (Android): compartir la puntuación y, en un buen momento, pedir la valoración
            overShare = UIKit.Button("ShareScore", v.gameOver.transform, "SHARE SCORE", ColorifyView.TitleColors[1], new Vector2(410, 130), () => ShareApp("game_over", normal != null ? normal.points : 0), 44);
            overRate = UIKit.Button("Rate", v.gameOver.transform, "RATE ★", ColorifyView.TitleColors[3], new Vector2(410, 130), () => { save.ratePromptDone = true; save.Save(); RateApp("game_over"); overRate.gameObject.SetActive(false); }, 44);
            overShare.gameObject.SetActive(false);
            overRate.gameObject.SetActive(false);
        }

        private void ShowMore()
        {
            sfx.Play(Sfx.Id.Click);
            Analytics.Log("more_open");
            Show(moreScreen);
        }

        private void HideMore()
        {
            sfx.Play(Sfx.Id.Click);
            Hide(moreScreen);
        }

        // Llamado desde ShowNormalGameOver cuando ya se sabe si sale «continuar» (ocupa el mismo hueco)
        private void SyncOverShare(bool isRecord, bool continueShown)
        {
            if (overShare == null) return;
            bool show = IsAndroidApp && !continueShown && !firstRun;
            bool rate = show && isRecord && !save.ratePromptDone && save.normalRunsPlayed >= 3;
            overShare.gameObject.SetActive(show);
            overRate.gameObject.SetActive(rate);
            if (!show) return;
            if (rate)
            {
                UIKit.Place((RectTransform)overShare.transform, 0.5f, 0.5f, new Vector2(410, 130), new Vector2(-220, -242));
                UIKit.Place((RectTransform)overRate.transform, 0.5f, 0.5f, new Vector2(410, 130), new Vector2(220, -242));
            }
            else
                UIKit.Place((RectTransform)overShare.transform, 0.5f, 0.5f, new Vector2(600, 130), new Vector2(0, -242));
        }

        private void RateApp(string placement)
        {
            sfx.Play(Sfx.Id.Click);
            Analytics.Log("rate_tap", ("placement", placement));
            try { Application.OpenURL("market://details?id=" + PlayStoreId); }
            catch { Application.OpenURL("https://play.google.com/store/apps/details?id=" + PlayStoreId); }
        }

        private void ShareApp(string placement, long points)
        {
            sfx.Play(Sfx.Id.Click);
            Analytics.Log("share_tap", ("placement", placement));
            string link = "https://play.google.com/store/apps/details?id=" + PlayStoreId;
            string text = points > 0
                ? $"I scored {UIKit.Thousands(points)} points in Colorify. Can you beat me? {link}"
                : $"Find the exact color and tap it fast. Play Colorify: {link}";
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var intentClass = new AndroidJavaClass("android.content.Intent"))
                using (var intent = new AndroidJavaObject("android.content.Intent"))
                using (var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    intent.Call<AndroidJavaObject>("setAction", intentClass.GetStatic<string>("ACTION_SEND"));
                    intent.Call<AndroidJavaObject>("setType", "text/plain");
                    intent.Call<AndroidJavaObject>("putExtra", intentClass.GetStatic<string>("EXTRA_TEXT"), text);
                    var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
                    var chooser = intentClass.CallStatic<AndroidJavaObject>("createChooser", intent, "Share Colorify");
                    activity.Call("startActivity", chooser);
                }
            }
            catch (System.Exception e) { Debug.LogWarning("[Share] " + e.Message); }
#else
            GUIUtility.systemCopyBuffer = text;
            Debug.Log("[Share] " + text);
#endif
        }

        private void OpenLink(string url, string what)
        {
            sfx.Play(Sfx.Id.Click);
            Analytics.Log("link_open", ("placement", what));
#if UNITY_WEBGL && !UNITY_EDITOR
            KP_OpenOnRelease(url);
#else
            Application.OpenURL(url);
#endif
        }
    }
}
