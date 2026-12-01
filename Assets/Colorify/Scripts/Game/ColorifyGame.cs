using System.Collections;
using System.Collections.Generic;
using KovusPride.Publishing;
using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Colorify
{
    // Bucle principal: menú (con el tablero jugando solo detrás) → cuenta atrás → ronda → cartas →
    // siguiente ronda (jugar o saltar) → … → fin de partida. Se crea solo al arrancar la escena.
    public partial class ColorifyGame : MonoBehaviour
    {
        private enum State { Menu, Countdown, Playing, Resolving, Cards, NextRound, Paused, GameOver, Victory }

        private ColorifyConfig cfg;
        private ColorifyView v;
        private Juice juice;
        private Sfx sfx;
        private Music music;
        private Button menuOnline, menuRanking, menuSound;
        private Image menuSoundIcon, menuBestPill;

        // Botones del menú según la plataforma. Con servidor propio, todo. En Playgama: Online solo con sus salas de
        // multijugador activadas, y Ranking solo si su clasificación está disponible (se sabe cuando su SDK responde).
        private void ApplyPlatformMenu()
        {
            if (menuOnline == null) return;
            bool own = StorePlatform.AllowsOwnServer;
            bool online = (own && StorePlatform.AllowsOwnMultiplayer) || StorePlatform.MultiplayerAvailable;
            bool ranking = own || StorePlatform.HasInGameLeaderboard;
            menuOnline.gameObject.SetActive(online);
            menuRanking.gameObject.SetActive(ranking);
            // Columna: PLAY, ONLINE, tarjeta NEXT y fila de abajo (RANKING y COLLECTION). Sin ONLINE, sube lo de debajo.
            float lift = online ? 0f : 229f;
            if (menuNext != null)
                UIKit.Place((RectTransform)menuNext.transform, 0.5f, 0.5f, new Vector2(850, 145), new Vector2(0, -412 + lift));
            var row = new List<Button>();
            if (ranking) row.Add(menuRanking);
            if (menuCollection != null) row.Add(menuCollection);
            float w = 425f, step = w + 40f;
            for (int i = 0; i < row.Count; i++)
                UIKit.Place((RectTransform)row[i].transform, 0.5f, 0.5f, new Vector2(w, 145), new Vector2((i - (row.Count - 1) * 0.5f) * step, -767 + lift));
            if (onlineLbButton != null) onlineLbButton.gameObject.SetActive(ranking);
        }
        private Ads ads;
        private SaveData save;
        private readonly System.Random rng = new System.Random();
        private RunDirector director;              // solo modo Normal en solitario
        private RunDirector.Board dirBoard;        // lo que ha decidido el director para el tablero actual
        private bool overNearRecord;               // la última partida acabó cerca del récord (o lo batió)
        private bool firstRun;                     // primera partida de Normal de este jugador

        private enum Mode { Normal, Survival, Online, Race }

        private State state = State.Menu;
        private Mode mode = Mode.Normal;
        private NormalRun normal;   // partida del modo Normal (null si no se juega ese modo)
        private State stateBeforePause;
        private RunState run;
        private ColorBoard current;
        private float timeLeft, roundTime, boardShownAt, displayedRoundScore, lastTickSecond;
        private int hitsThisRound, wrongThisRound;
        private float runStartedAt, pausedAt, pausedTotal;
        private bool continueOffered;
        private Coroutine attract;
        // Tipo del tablero actual: forma de las fichas y efecto de la muestra (Normal, carreras y, con rayas y
        // memoria, el duelo)
        private BoardKind boardKind = BoardKind.Plain;
        private float flashLeft, flashRevealLeft, fxTime;
        private int lastBoardSize;
        private Coroutine bannerRoutine;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (FindAnyObjectByType<ColorifyGame>() != null) return;
            new GameObject("Colorify").AddComponent<ColorifyGame>();
        }

        private void Awake()
        {
            Application.targetFrameRate = 60;
            cfg = ColorifyConfig.Load();
            save = SaveData.Load();
            ValidateLook();
            Sfx.Enabled = save.soundOn;
            Haptics.Enabled = save.vibrationOn;

            ApplyTheme(Collection.ThemeUnlocked(save.theme, save.lifetimePoints) ? Collection.ThemeById(save.theme) : Collection.DefaultTheme, recolor: false);
            if (Camera.main != null) Camera.main.backgroundColor = UIKit.Paper;
            v = new ColorifyView(transform);
            juice = gameObject.AddComponent<Juice>();
            juice.Init(v.fx);
            sfx = Sfx.Create(transform);
            music = Music.Create(transform);
            music.SetOn(save.soundOn);
            ads = Ads.Create(transform);
            foreach (var t in v.tiles) t.onPress = OnTilePressed;

            BuildOverlays();
            RegisterBackActions();
            ShowMenu(instant: true);
            // Plataforma (portfolio, CrazyGames, Playgama, GameDistribution, itch.io): el portal puede pedir pausar
            StorePlatform.OnReady += ApplyPlatformMenu;
            StorePlatform.OnReady += OnPlatformReadyProfile;
            StorePlatform.PlatformEvent += OnPlatformEvent;
            StorePlatform.Init();
            ApplyPlatformMenu();
            StartCoroutine(PlatformLaunch());
            StorePlatform.PauseRequested += paused =>
            {
                if (paused && (state == State.Playing || state == State.Countdown) && mode != Mode.Race && mode != Mode.Online) Pause();
            };
            StorePlatform.GameReady();
            StartCoroutine(LoadTuning());
            StartCoroutine(SyncProfile());   // emblemas de temporada ganados y aspecto en el ranking
        }

        // Servidor propio (rankings, online, ritmo aprendido): no en las plataformas que no lo permiten (Playgama)
        private bool OnlineEnabled => cfg.submitScoresOnline && StorePlatform.AllowsOwnServer;

        // Lo que el servidor ha aprendido de las partidas (ritmo y dificultad de cada especial). Sin conexión,
        // el juego usa valores de referencia.
        private IEnumerator LoadTuning()
        {
            if (!OnlineEnabled) yield break;
            yield return Online.OnlineApi.GetTuning(cfg, r =>
            {
                if (r == null || !r.ok) return;
                var t = new Tuning { pace = r.pace > 0f ? r.pace : 1f };
                if (r.codes != null) foreach (var c in r.codes) t.Set(c.c, c.ms, c.miss, c.n);
                Tuning.Current = t;
            });
        }

        // =====================================================================
        // Pantallas
        // =====================================================================

        private void BuildOverlays()
        {
            // --- Menú (diseño «mate premium» del 11/11/2026: medidas del lienzo × 2,5) ---
            v.menu = v.Overlay("Menu", 1f);   // opaco: ya no se ve el HUD de la partida detrás
            BuildMenuDecor(v.menu.transform);
            BuildLogo(v.menu.transform, new Vector2(0f, 605f));
            var tag = UIKit.Text("Tagline", v.menu.transform, "Tap the matching color. Fast.", 40, UIKit.InkSoft);
            UIKit.Place(tag.rectTransform, 0.5f, 0.5f, new Vector2(1000, 60), new Vector2(0, 482));
            menuBestPill = UIKit.Box("BestPill", v.menu.transform, UIKit.PaperDark, 1.2f);
            UIKit.Place(menuBestPill.rectTransform, 0.5f, 0.5f, new Vector2(380, 85), new Vector2(0, 377));
            var trophy = UIKit.Icon("trophy", menuBestPill.transform, 44f);
            UIKit.Place(trophy.rectTransform, 0f, 0.5f, new Vector2(44, 44), new Vector2(52, 0));
            v.menuBest = UIKit.Text("Best", menuBestPill.transform, "", 36, UIKit.Ink, black: true);
            UIKit.Stretch(v.menuBest.rectTransform);
            v.menuBest.rectTransform.offsetMin = new Vector2(84, 0);
            v.menuBest.rectTransform.offsetMax = new Vector2(-24, 0);
            v.menuBest.characterSpacing = 5;
            v.menuBest.enableAutoSizing = true; v.menuBest.fontSizeMin = 22f; v.menuBest.fontSizeMax = 36f;
            // Modos: Normal (puntos y tiempo) y Online. El modo Supervivencia (rondas y cartas) ya no sale en el
            // menú: su código sigue en el proyecto por si se recupera.
            var normalBtn = UIKit.Button("Normal", v.menu.transform, "PLAY", ColorifyView.TitleColors[3], new Vector2(750, 215), () => StartRun(Mode.Normal), 95);
            UIKit.Place((RectTransform)normalBtn.transform, 0.5f, 0.5f, new Vector2(750, 215), new Vector2(0, 27));
            var onlineBtn = UIKit.Button("Online", v.menu.transform, "ONLINE", ColorifyView.TitleColors[2], new Vector2(670, 155), ShowOnline, 62);
            UIKit.Place((RectTransform)onlineBtn.transform, 0.5f, 0.5f, new Vector2(670, 155), new Vector2(0, -202));
            var best = UIKit.Button("Ranking", v.menu.transform, "RANKING", ColorifyView.TitleColors[1], new Vector2(425, 145), () => ShowLeaderboard("points"), 42);
            // Sonido: botón con icono arriba a la derecha (frente al perfil)
            var sound = UIKit.Button("Sound", v.menu.transform, "", UIKit.PaperLight, new Vector2(120, 120), ToggleSound, 40);
            UIKit.Place((RectTransform)sound.transform, 1f, 1f, new Vector2(120, 120), new Vector2(-100, -105));
            menuSoundIcon = UIKit.Icon(save.soundOn ? "audioOn" : "audioOff", sound.transform, 64f);
            UIKit.Place(menuSoundIcon.rectTransform, 0.5f, 0.5f, new Vector2(64, 64), new Vector2(0, UIKit.DepthUnits(0.6f) * 0.5f));
            menuCollection = UIKit.Button("Collection", v.menu.transform, "COLLECTION", ColorifyView.TitleColors[4], new Vector2(425, 145), ShowCollection, 42);
            menuOnline = onlineBtn;
            menuRanking = best;
            menuSound = sound;
            ApplyPlatformMenu();

            // --- Pausa ---
            v.pause = v.Overlay("Pause");
            var pt = UIKit.Text("Title", v.pause.transform, "PAUSED", 120, UIKit.Ink, black: true);
            UIKit.Place(pt.rectTransform, 0.5f, 0.5f, new Vector2(900, 160), new Vector2(0, 360));
            var resume = UIKit.Button("Resume", v.pause.transform, "RESUME", ColorifyView.TitleColors[2], new Vector2(560, 160), Resume, 70);
            UIKit.Place((RectTransform)resume.transform, 0.5f, 0.5f, new Vector2(560, 160), new Vector2(0, 150));
            var ps = UIKit.Button("Sound", v.pause.transform, "", ColorifyView.TitleColors[0], new Vector2(560, 120), ToggleSound, 50);
            UIKit.Place((RectTransform)ps.transform, 0.5f, 0.5f, new Vector2(560, 120), new Vector2(0, -10));
            v.pauseSoundLabel = ps.GetComponentInChildren<TMPro.TextMeshProUGUI>();
            var pv = UIKit.Button("Vibration", v.pause.transform, "", ColorifyView.TitleColors[1], new Vector2(560, 120), ToggleVibration, 50);
            UIKit.Place((RectTransform)pv.transform, 0.5f, 0.5f, new Vector2(560, 120), new Vector2(0, -150));
            v.pauseVibrationLabel = pv.GetComponentInChildren<TMPro.TextMeshProUGUI>();
            var quit = UIKit.Button("Quit", v.pause.transform, "QUIT RUN", ColorifyView.TitleColors[5], new Vector2(560, 120), QuitRun, 50);
            UIKit.Place((RectTransform)quit.transform, 0.5f, 0.5f, new Vector2(560, 120), new Vector2(0, -330));

            pauseButton = UIKit.Button("PauseButton", v.game, "", UIKit.PaperLight, new Vector2(120, 120), Pause, 54);
            UIKit.Place((RectTransform)pauseButton.transform, 0f, 1f, new Vector2(120, 120), new Vector2(100, -105));
            var pauseIcon = UIKit.Icon("pause", pauseButton.transform, 58f);
            UIKit.Place(pauseIcon.rectTransform, 0.5f, 0.5f, new Vector2(58, 58), new Vector2(0, UIKit.DepthUnits(0.6f) * 0.5f));

            // --- Cartas ---
            v.cards = v.Overlay("Cards");
            v.cardsTitle = UIKit.Text("Title", v.cards.transform, "ROUND CLEAR", 84, UIKit.Ink, black: true);
            UIKit.Place(v.cardsTitle.rectTransform, 0.5f, 0.5f, new Vector2(1000, 110), new Vector2(0, 780));
            v.cardsSub = UIKit.Text("Sub", v.cards.transform, "", 42, UIKit.InkSoft);
            UIKit.Place(v.cardsSub.rectTransform, 0.5f, 0.5f, new Vector2(1000, 110), new Vector2(0, 680));
            v.cardsRow = UIKit.Rect("Row", v.cards.transform);
            UIKit.Place(v.cardsRow, 0.5f, 0.5f, new Vector2(960, 900), new Vector2(0, 160));
            var oddsLabel = UIKit.Text("OddsLabel", v.cards.transform, "YOUR COLORS  ·  chance to be the target  ·  points per hit", 30, UIKit.InkSoft, black: true);
            UIKit.Place(oddsLabel.rectTransform, 0.5f, 0.5f, new Vector2(1000, 50), new Vector2(0, -345));
            v.cardsOdds = UIKit.Rect("Odds", v.cards.transform);
            UIKit.Place(v.cardsOdds, 0.5f, 0.5f, new Vector2(960, 130), new Vector2(0, -440));
            v.cardsReroll = UIKit.Button("Reroll", v.cards.transform, "REROLL", ColorifyView.TitleColors[1], new Vector2(860, 120), RerollCards, 42);
            UIKit.Place((RectTransform)v.cardsReroll.transform, 0.5f, 0.5f, new Vector2(860, 120), new Vector2(0, -610));

            // --- Siguiente ronda ---
            v.nextRound = v.Overlay("NextRound");
            v.nextBoss = UIKit.Text("Boss", v.nextRound.transform, "BOSS ROUND", 52, ColorifyView.TitleColors[5], black: true);
            UIKit.Place(v.nextBoss.rectTransform, 0.5f, 0.5f, new Vector2(900, 70), new Vector2(0, 470));
            v.nextTitle = UIKit.Text("Title", v.nextRound.transform, "", 130, UIKit.Ink, black: true);
            UIKit.Place(v.nextTitle.rectTransform, 0.5f, 0.5f, new Vector2(1000, 160), new Vector2(0, 360));
            v.nextInfo = UIKit.Text("Info", v.nextRound.transform, "", 52, UIKit.InkSoft);
            UIKit.Place(v.nextInfo.rectTransform, 0.5f, 0.5f, new Vector2(1000, 240), new Vector2(0, 160));
            v.nextPlay = UIKit.Button("Play", v.nextRound.transform, "PLAY", ColorifyView.TitleColors[3], new Vector2(560, 170), PlayNextRound, 80);
            UIKit.Place((RectTransform)v.nextPlay.transform, 0.5f, 0.5f, new Vector2(560, 170), new Vector2(0, -80));
            v.nextSkip = UIKit.Button("Skip", v.nextRound.transform, "SKIP · +1 CARD PICK LATER", UIKit.PaperDark, new Vector2(760, 120), SkipRound, 44);
            UIKit.Place((RectTransform)v.nextSkip.transform, 0.5f, 0.5f, new Vector2(760, 120), new Vector2(0, -260));

            // --- Fin de partida (diseño del 11/11/2026): tarjeta con puntos, récord, datos y desbloqueo; botones debajo ---
            v.gameOver = v.Overlay("GameOver", 0.97f);
            var overCard = UIKit.Card("Card", v.gameOver.transform, UIKit.PaperLight, 0.45f);
            UIKit.Place(overCard.rectTransform, 0.5f, 0.5f, new Vector2(960, 745), new Vector2(0, 472));
            var got = UIKit.Text("Title", v.gameOver.transform, "RUN OVER", 38, UIKit.InkSoft, black: true);
            UIKit.Place(got.rectTransform, 0.5f, 0.5f, new Vector2(900, 60), new Vector2(0, 768));
            got.characterSpacing = 20;
            v.overScore = UIKit.Text("Score", v.gameOver.transform, "", 170, UIKit.Ink, black: true);
            UIKit.Place(v.overScore.rectTransform, 0.5f, 0.5f, new Vector2(900, 190), new Vector2(0, 640));
            v.overScore.enableAutoSizing = true; v.overScore.fontSizeMin = 90f; v.overScore.fontSizeMax = 170f;
            v.overScore.enableWordWrapping = false;
            overBestPill = UIKit.Card("BestPill", v.gameOver.transform, ColorifyView.TitleColors[3], 0.9f);
            UIKit.Place(overBestPill.rectTransform, 0.5f, 0.5f, new Vector2(330, 80), new Vector2(0, 520));
            overBestPill.rectTransform.localRotation = Quaternion.Euler(0, 0, -3f);
            v.overBest = UIKit.Text("Best", v.gameOver.transform, "", 34, UIKit.InkSoft, black: true);
            UIKit.Place(v.overBest.rectTransform, 0.5f, 0.5f, new Vector2(880, 60), new Vector2(0, 524));
            v.overBest.characterSpacing = 5;
            v.overBest.enableAutoSizing = true; v.overBest.fontSizeMin = 22f; v.overBest.fontSizeMax = 34f;
            v.overInfo = UIKit.Text("Info", v.gameOver.transform, "", 40, UIKit.InkSoft);
            UIKit.Place(v.overInfo.rectTransform, 0.5f, 0.5f, new Vector2(880, 70), new Vector2(0, 405));
            for (int i = 0; i < 3; i++)
            {
                var chip = UIKit.Box("Stat" + i, v.gameOver.transform, UIKit.WithAlpha(UIKit.PaperDark, 0.6f), 0.55f);
                UIKit.Place(chip.rectTransform, 0.5f, 0.5f, new Vector2(275, 145), new Vector2((i - 1) * 295f, 405));
                overStatValue[i] = UIKit.Text("Value", chip.transform, "", 60, UIKit.Ink, black: true);
                UIKit.Place(overStatValue[i].rectTransform, 0.5f, 0.5f, new Vector2(260, 70), new Vector2(0, 18));
                overStatLabel[i] = UIKit.Text("Label", chip.transform, "", 26, UIKit.InkSoft, black: true);
                UIKit.Place(overStatLabel[i].rectTransform, 0.5f, 0.5f, new Vector2(260, 40), new Vector2(0, -38));
                overStatLabel[i].characterSpacing = 8;
                overStatLabel[i].enableAutoSizing = true; overStatLabel[i].fontSizeMin = 16f; overStatLabel[i].fontSizeMax = 26f;
                overStat[i] = chip;
            }
            overUnlockStrip = UIKit.Card("Unlock", v.gameOver.transform, UIKit.WithAlpha(ColorifyView.TitleColors[2], 0.3f), 0.55f);
            UIKit.Place(overUnlockStrip.rectTransform, 0.5f, 0.5f, new Vector2(860, 150), new Vector2(0, 228));
            overUnlock = UIKit.Text("Unlock", overUnlockStrip.transform, "", 34, UIKit.Ink, black: true);
            UIKit.Stretch(overUnlock.rectTransform);
            overUnlock.rectTransform.offsetMin = new Vector2(30, UIKit.DepthUnits(0.55f));
            overUnlock.rectTransform.offsetMax = new Vector2(-30, 0);
            overUnlock.enableAutoSizing = true; overUnlock.fontSizeMin = 20f; overUnlock.fontSizeMax = 34f;
            v.overCardsRow = UIKit.Rect("Cards", v.gameOver.transform);
            UIKit.Place(v.overCardsRow, 0.5f, 0.5f, new Vector2(1000, 80), new Vector2(0, 228));
            v.overContinue = UIKit.Button("Continue", v.gameOver.transform, ContinueLabel, ColorifyView.TitleColors[0], new Vector2(850, 145), ContinueWithAd, 45);
            UIKit.Place((RectTransform)v.overContinue.transform, 0.5f, 0.5f, new Vector2(850, 145), new Vector2(0, -242));
            // En los portales, al salir de la pantalla de fin de partida puede tocar un intersticial (la capa de
            // publicación decide: nunca en partida, como mucho uno cada 3 minutos)
            var again = UIKit.Button("Again", v.gameOver.transform, "PLAY AGAIN", ColorifyView.TitleColors[3], new Vector2(750, 195), () => { if (StorePlatform.AdShowing) return; FinishRun("lose"); var m = mode; StorePlatform.ShowInterstitial("game_over", () => StartRun(m), overNearRecord); }, 75);
            UIKit.Place((RectTransform)again.transform, 0.5f, 0.5f, new Vector2(750, 195), new Vector2(0, -452));
            var toMenu = UIKit.Button("Menu", v.gameOver.transform, "MENU", UIKit.PaperLight, new Vector2(450, 130), () => { if (StorePlatform.AdShowing) return; bool first = firstRun; FinishRun("lose"); if (first) ShowMenu(); else StorePlatform.ShowInterstitial("game_over", () => ShowMenu(), overNearRecord); }, 42);
            UIKit.Place((RectTransform)toMenu.transform, 0.5f, 0.5f, new Vector2(450, 130), new Vector2(0, -655));
            overAgain = again;
            overMenu = toMenu;

            // --- Victoria (primera ronda 8×8 superada) ---
            v.victory = v.Overlay("Victory");
            var vt = UIKit.Text("Title", v.victory.transform, ColorifyView.RainbowTitle("YOU WIN!"), 150, UIKit.Ink, black: true);
            UIKit.Place(vt.rectTransform, 0.5f, 0.5f, new Vector2(1000, 200), new Vector2(0, 360));
            var vs = UIKit.Text("Sub", v.victory.transform, "You cleared your first 8×8 round.\nThe run goes on: how far can you get?", 50, UIKit.InkSoft);
            UIKit.Place(vs.rectTransform, 0.5f, 0.5f, new Vector2(960, 200), new Vector2(0, 170));
            var keep = UIKit.Button("Keep", v.victory.transform, "KEEP GOING", ColorifyView.TitleColors[3], new Vector2(600, 170), AfterVictory, 70);
            UIKit.Place((RectTransform)keep.transform, 0.5f, 0.5f, new Vector2(600, 170), new Vector2(0, -60));

            // --- Mejores partidas (local) ---
            v.history = v.Overlay("History");
            var ht = UIKit.Text("Title", v.history.transform, "BEST RUNS", 110, UIKit.Ink, black: true);
            UIKit.Place(ht.rectTransform, 0.5f, 1f, new Vector2(1000, 150), new Vector2(0, -150));
            v.historyList = UIKit.Rect("List", v.history.transform);
            UIKit.Place(v.historyList, 0.5f, 0.5f, new Vector2(1000, 1300), new Vector2(0, -20));
            var back = UIKit.Button("Back", v.history.transform, "BACK", UIKit.PaperDark, new Vector2(420, 120), HideHistory, 50);
            UIKit.Place((RectTransform)back.transform, 0.5f, 0f, new Vector2(420, 120), new Vector2(0, 110));

            BuildOnlineOverlays();
            BuildCollectionOverlay();
            BuildMoreOverlay();
            BuildMenuProfile();
            ApplyPlatformMenu();
            RefreshToggles();
        }

        private void Show(CanvasGroup cg) { cg.transform.SetAsLastSibling(); juice.Fade(cg, 1f, 0.18f); }

        // Tecla Esc en el ordenador y botón Atrás en Android: hace lo mismo que el botón BACK de la pantalla que
        // está delante (fuera de partida; en partida, Esc sigue siendo pausa)
        private class BackEntry { public CanvasGroup cg; public System.Action back; }
        private readonly List<BackEntry> backActions = new List<BackEntry>();

        private void RegisterBackActions()
        {
            System.Action<CanvasGroup, System.Action> Add = (cg, a) => { if (cg != null) backActions.Add(new BackEntry { cg = cg, back = a }); };
            Add(v.history, HideHistory);
            Add(collection, HideCollection);
            Add(v.gameOver, () => { FinishRun("lose"); ShowMenu(); });
            Add(onlineMenu, () => { sfx.Play(Sfx.Id.Click); ShowMenu(); });
            Add(duelMenu, () => { sfx.Play(Sfx.Id.Click); Hide(duelMenu); Show(onlineMenu); });
            Add(searching, CancelSearch);
            Add(onlineResult, BackToOnline);
            Add(leaderboard, () => { sfx.Play(Sfx.Id.Click); Hide(leaderboard); });
            Add(raceMenu, () => { sfx.Play(Sfx.Id.Click); LeaveRace(); Hide(raceMenu); Show(onlineMenu); });
            Add(raceJoin, () => { sfx.Play(Sfx.Id.Click); Hide(raceJoin); });
            Add(raceRoom, () => { sfx.Play(Sfx.Id.Click); LeaveRace(); Hide(raceRoom); Show(raceMenu); });
            Add(raceFinal, BackToOnline);
            Add(nameEditor, CloseNameEditor);
            Add(moreScreen, HideMore);
            Add(signInWait, CancelSignIn);
        }

        private bool GoBack()
        {
            BackEntry top = null;
            foreach (var e in backActions)
                if (e.cg.gameObject.activeSelf && e.cg.blocksRaycasts && (top == null || e.cg.transform.GetSiblingIndex() > top.cg.transform.GetSiblingIndex()))
                    top = e;
            if (top == null) return false;
            top.back();
            return true;
        }
        private void Hide(CanvasGroup cg, bool instant = false)
        {
            if (instant) { cg.alpha = 0f; cg.interactable = cg.blocksRaycasts = false; cg.gameObject.SetActive(false); }
            else if (cg.gameObject.activeSelf) juice.Fade(cg, 0f, 0.15f);
        }

        // =====================================================================
        // Menú (el tablero juega solo detrás)
        // =====================================================================

        private void ShowMenu(bool instant = false)
        {
            state = State.Menu;
            run = null;
            normal = null;
            foreach (var cg in new[] { v.pause, v.cards, v.nextRound, v.gameOver, v.victory, v.history, collection }) if (cg != null) Hide(cg, instant);
            LeaveOnline(instant);
            var bests = new List<string>();
            if (save.bestNormalPoints > 0) bests.Add($"{UIKit.Thousands(save.bestNormalPoints)} PTS");
            v.menuBest.text = save.bestNormalPoints > 0 ? "BEST " + UIKit.Thousands(save.bestNormalPoints) : "";
            if (menuBestPill != null) menuBestPill.gameObject.SetActive(save.bestNormalPoints > 0);
            RefreshMenuCollection();
            v.multChip.gameObject.SetActive(true);
            v.roundLabel.text = "";
            v.scoreText.text = "";
            v.totalText.text = "";
            v.multText.text = "x1";
            SetTimer(1f);
            if (instant) { v.menu.gameObject.SetActive(true); v.menu.alpha = 1f; v.menu.interactable = v.menu.blocksRaycasts = true; }
            else Show(v.menu);
            if (attract != null) StopCoroutine(attract);
            attract = StartCoroutine(AttractLoop());
            MaybeStartMenuCoach();
        }

        private IEnumerator AttractLoop()
        {
            // Antes de jugar, el tablero solo muestra grises: los colores aparecen al empezar la ronda
            while (state == State.Menu)
            {
                ShowBoard(ColorBoardGenerator.Grey(cfg.startGridSize, rng));
                yield return new WaitForSecondsRealtime(1.4f);
            }
        }

        private void ShowHistory()
        {
            sfx.Play(Sfx.Id.Click);
            for (int i = v.historyList.childCount - 1; i >= 0; i--) Destroy(v.historyList.GetChild(i).gameObject);
            var normalRow = UIKit.Box("Normal", v.historyList, ColorifyView.WithAlphaTitle(3, 0.35f), 0.8f);
            UIKit.Place(normalRow.rectTransform, 0.5f, 1f, new Vector2(980, 110), new Vector2(0, -55));
            var normalLabel = UIKit.Text("Label", normalRow.transform,
                save.bestNormalHits > 0 ? $"NORMAL  ·  BEST {save.bestNormalHits} HITS" : "NORMAL  ·  NO RUNS YET", 42, UIKit.Ink, black: true);
            UIKit.Stretch(normalLabel.rectTransform);
            if (save.topRuns.Count == 0)
            {
                var empty = UIKit.Text("Empty", v.historyList, "No survival runs yet. Go play!", 46, UIKit.InkSoft);
                UIKit.Place(empty.rectTransform, 0.5f, 1f, new Vector2(900, 80), new Vector2(0, -185));
            }
            for (int i = 0; i < Mathf.Min(save.topRuns.Count, 8); i++)
            {
                var r = save.topRuns[i];
                var row = UIKit.Box("Run" + i, v.historyList, i == 0 ? UIKit.PaperDark : UIKit.WithAlpha(UIKit.PaperDark, 0.5f), 0.8f);
                UIKit.Place(row.rectTransform, 0.5f, 1f, new Vector2(980, 120), new Vector2(0, -185 - i * 130));
                var label = UIKit.Text("Label", row.transform, $"#{i + 1}  {UIKit.Thousands(r.score)}", 46, UIKit.Ink, black: true);
                if (i == 0) label.text = "SURVIVAL  " + label.text;
                label.alignment = TMPro.TextAlignmentOptions.Left;
                UIKit.Place(label.rectTransform, 0f, 0.5f, new Vector2(420, 100), new Vector2(240, 14));
                var info = UIKit.Text("Info", row.transform, $"Round {r.stage}-{r.round}{(r.victory ? " · WIN" : "")}", 30, UIKit.InkSoft);
                info.alignment = TMPro.TextAlignmentOptions.Left;
                UIKit.Place(info.rectTransform, 0f, 0.5f, new Vector2(420, 50), new Vector2(240, -30));
                var cardsRow = UIKit.Rect("Cards", row.transform);
                UIKit.Place(cardsRow, 1f, 0.5f, new Vector2(520, 60), new Vector2(-280, 0));
                ColorifyView.MiniCards(cardsRow, r.cards.Count > 7 ? r.cards.GetRange(r.cards.Count - 7, 7) : r.cards, cfg, 52f);
            }
            Show(v.history);
        }

        private void HideHistory() { sfx.Play(Sfx.Id.Click); Hide(v.history); }

        // =====================================================================
        // Partida
        // =====================================================================

        private void StartRun(Mode m)
        {
            sfx.Play(Sfx.Id.Click);
            if (attract != null) { StopCoroutine(attract); attract = null; }
            foreach (var cg in new[] { v.menu, v.gameOver, v.history }) Hide(cg);
            mode = m;
            run = m == Mode.Survival ? new RunState(cfg) : null;
            // La primera partida de un jugador nuevo dura aproximadamente la mitad (firstRunPace): engancha antes
            firstRun = m == Mode.Normal && save.normalRunsPlayed == 0;
            normal = m == Mode.Normal ? new NormalRun(cfg, specials: true, paceScale: firstRun ? cfg.firstRunPace : 1f) : null;
            director = m == Mode.Normal
                ? new RunDirector(save.bestNormalPoints, save.normalRunsPlayed, RunDirector.Median(save.recentRunSeconds), rng)
                : null;
            dirBoard = default;
            if (normal != null)
            {
                roundTime = normal.MaxTime < float.MaxValue ? normal.MaxTime : normal.StartTime;
                timeLeft = Mathf.Min(normal.StartTime, normal.MaxTime);
            }
            v.multChip.gameObject.SetActive(m == Mode.Survival || m == Mode.Normal);
            v.multText.text = "x1";
            lastBoardSize = 0;
            pauseButton.gameObject.SetActive(true);
            ResetHitRecording();
            continueOffered = false;
            runStartedAt = Time.realtimeSinceStartup;
            pausedTotal = 0f;
            Analytics.Log("game_start", ("mode", ModeId), ("level_id", "run"));
            StartCoroutine(CountdownThen(m == Mode.Survival ? (System.Action)BeginRound : BeginNormal));
        }

        private string ModeId => mode == Mode.Normal ? "normal" : mode == Mode.Online ? "online" : mode == Mode.Race ? "race" : "survival";
        private bool InRun => run != null || normal != null;
        private int ActiveGridSize => normal != null ? normal.GridSize : run != null ? run.GridSize : cfg.startGridSize;

        // ---------------- Modo Normal ----------------

        private void BeginNormal()
        {
            roundTime = normal.MaxTime < float.MaxValue ? normal.MaxTime : normal.StartTime;
            timeLeft = Mathf.Min(normal.StartTime, normal.MaxTime);
            lastTickSecond = -1;
            NewBoard();
            state = State.Playing;
            RefreshHud(instant: true);
        }

        private void NormalHit(Tile tile)
        {
            int code = boardKind.Code(current.size);
            int pts = 0;
            bool chainUp = false;
            if (normal.specials)
            {
                float reactionMs = (Time.time - boardShownAt) * 1000f;
                bool fast = Points.IsFast(cfg, Tuning.Current, current.size, boardKind, reactionMs);
                int chainBefore = normal.chain;
                normal.chain = fast ? Mathf.Min(Mathf.Max(1, cfg.chainMax), normal.chain + 1) : 1;
                chainUp = normal.chain > chainBefore;
                if (normal.chain > normal.bestChain) normal.bestChain = normal.chain;
                pts = Points.ForHit(cfg, Tuning.Current, current.size, boardKind, reactionMs, normal.chain, normal.hits);
                if (director != null) pts = director.AdjustPoints(pts, normal.points);
                normal.points += pts;
                director?.OnHit(reactionMs, Tuning.Current.ExpectedMs(current.size, boardKind), normal.chain, cfg.chainMax, normal.points);
            }
            normal.hits++;
            normal.streak++;
            if (normal.streak > normal.bestStreak) normal.bestStreak = normal.streak;
            float bonus = normal.HitBonus;
            // Un acierto siempre te deja como mínimo en el 10 % del tiempo (normalHitFloorFraction)
            float floor = (normal.MaxTime < float.MaxValue ? normal.MaxTime : normal.StartTime) * cfg.normalHitFloorFraction;
            float before = timeLeft;
            timeLeft = Mathf.Min(Mathf.Max(timeLeft + bonus, floor), normal.MaxTime);
            bonus = timeLeft - before;
            if (normal.MaxTime == float.MaxValue) roundTime = Mathf.Max(roundTime, timeLeft);
            RecordHit(code, sample: !dirBoard.Manipulated);   // los tableros del director no enseñan al servidor
            if (mode == Mode.Online) duel?.Hit(normal.hits, timeLeft, code);

            Color col = current.TargetColor;
            juice.Punch(tile.transform, 0.2f);
            juice.Burst(tile.transform.position, col, 8, 800f);
            juice.FloatText(v.timerBack.transform.position, "+" + bonus.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s", UIKit.Ink, 56f, 80f);
            juice.Punch(v.scoreText.transform, 0.12f, 0.18f);
            sfx.Play(Sfx.Id.Hit, 1f + 0.02f * Mathf.Min(normal.streak, 25) + (normal.specials ? 0.06f * (normal.chain - 1) : 0f));
            Haptics.Pulse(10);
            if (normal.specials)
            {
                // Puntos sobre la ficha y, si el acierto ha sido rápido, el multiplicador bien grande
                float big = Mathf.Lerp(64f, 96f, Mathf.Clamp01(pts / 600f));
                juice.FloatText(tile.transform.position + Vector3.up * 30f, "+" + UIKit.Thousands(pts), UIKit.Ink, big, 150f);
                v.multText.text = "x" + normal.chain;
                if (chainUp)
                {
                    Color c = ColorifyView.TitleColors[(normal.chain + 1) % ColorifyView.TitleColors.Length];
                    juice.FloatText(tile.transform.position - Vector3.up * 40f, $"X{normal.chain}!", c, 120f + 14f * normal.chain, 220f);
                    juice.Punch(v.multChip.transform, 0.35f, 0.3f);
                    sfx.Play(Sfx.Id.HitWarm, 1f + 0.08f * normal.chain, 0.7f);
                    if (normal.chain >= 3) juice.Shake(v.board, 6f + 3f * normal.chain, 0.15f);
                    Haptics.Pulse(20);
                }
            }
            else
            {
                // Duelo: aviso cuando crece la cuadrícula o cambia la variante de la muestra (reglas de siempre)
                var nextVariant = normal.BoardVariant;
                string notice = normal.GridSize != current.size ? $"{normal.GridSize}×{normal.GridSize}"
                    : (int)nextVariant != (int)boardKind.fx ? (nextVariant == NormalRun.Variant.Stripes ? "STRIPES!" : nextVariant == NormalRun.Variant.Flash ? "REMEMBER IT!" : "") : "";
                if (notice != "") ShowBanner(notice);
            }
            NewBoard();
        }

        // Aviso grande entre la muestra y el tablero: entra con rebote y se va hacia arriba desvaneciéndose
        private void ShowBanner(string text, bool rainbow = true)
        {
            if (bannerRoutine != null) StopCoroutine(bannerRoutine);
            bannerRoutine = StartCoroutine(BannerRoutine(text, rainbow));
        }

        private IEnumerator BannerRoutine(string text, bool rainbow)
        {
            var t = v.banner;
            var rt = t.rectTransform;
            t.text = rainbow ? ColorifyView.RainbowTitle(text) : text;
            t.fontSize = text.Length > 16 ? 76 : text.Length > 11 ? 92 : 112;
            Vector2 home = new Vector2(0, ColorifyView.Layout.BoardBottom + ColorifyView.Layout.BoardSize + 40);
            sfx.Play(Sfx.Id.Card, 1.1f, 0.8f);
            Haptics.Pulse(15);
            const float pop = 0.32f, hold = 0.75f, leave = 0.3f;
            for (float e = 0f; e < pop + hold + leave; e += Time.unscaledDeltaTime)
            {
                float scale, alpha = 1f, rise = 0f, tilt;
                if (e < pop)
                {
                    float k = e / pop;
                    // Rebote: pasa de 1,25 y vuelve a 1
                    scale = k < 0.6f ? Mathf.Lerp(0.2f, 1.25f, k / 0.6f) : Mathf.Lerp(1.25f, 1f, (k - 0.6f) / 0.4f);
                    tilt = Mathf.Lerp(-12f, -3f, k);
                }
                else if (e < pop + hold)
                {
                    float k = (e - pop) / hold;
                    scale = 1f + 0.04f * Mathf.Sin(k * Mathf.PI * 3f);
                    tilt = -3f + 2f * Mathf.Sin(k * Mathf.PI * 2f);
                }
                else
                {
                    float k = (e - pop - hold) / leave;
                    scale = 1f + 0.25f * k;
                    alpha = 1f - k;
                    rise = 80f * k;
                    tilt = -1f;
                }
                rt.localScale = Vector3.one * scale;
                rt.localRotation = Quaternion.Euler(0f, 0f, tilt);
                rt.anchoredPosition = home + Vector2.up * rise;
                t.alpha = alpha;
                yield return null;
            }
            t.text = "";
            t.alpha = 1f;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            rt.anchoredPosition = home;
            bannerRoutine = null;
        }

        private IEnumerator ClearStampSub(float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            if (state == State.Playing) v.stampSub.text = "";
        }

        private IEnumerator NormalOver()
        {
            state = State.Resolving;
            RevealSwatch();   // al perder se ve el color (memoria y encoger)
            sfx.Play(Sfx.Id.Lose);
            Haptics.Pulse(80);
            juice.Shake(v.board, 26f, 0.4f);
            v.stampText.text = "TIME!";
            v.stampSub.text = "";
            juice.PopIn(v.stampText.transform, 0f, 0.35f, 1.8f);
            yield return new WaitForSecondsRealtime(0.9f);
            v.stampText.text = "";
            yield return RevealCorrectTile(cfg.normalRevealSeconds);
            ShowGameOver();
        }

        // Al perder en Normal: apaga las demás fichas y hace botar la correcta, con un aro, para que se vea cuál era
        private IEnumerator RevealCorrectTile(float seconds)
        {
            if (current == null || seconds <= 0f) yield break;
            int count = current.size * current.size;
            if (current.correctIndex < 0 || current.correctIndex >= count) yield break;
            var tile = v.tiles[current.correctIndex];
            var rt = tile.image.rectTransform;
            Vector2 basePos = rt.anchoredPosition;
            int sibling = rt.GetSiblingIndex();
            rt.SetAsLastSibling();

            var others = new List<(Image img, Color col)>();
            for (int i = 0; i < count; i++)
                if (i != current.correctIndex) others.Add((v.tiles[i].image, v.tiles[i].image.color));

            // Aro detrás de la ficha (hermano justo debajo de ella, que la sigue al botar)
            var ring = new GameObject("RevealRing", typeof(RectTransform), typeof(Image));
            var ringRt = (RectTransform)ring.transform;
            ringRt.SetParent(rt.parent, false);
            ringRt.SetSiblingIndex(rt.GetSiblingIndex());
            ringRt.anchorMin = rt.anchorMin; ringRt.anchorMax = rt.anchorMax; ringRt.pivot = rt.pivot;
            float pad = Mathf.Max(8f, rt.sizeDelta.x * 0.09f);
            ringRt.sizeDelta = rt.sizeDelta + Vector2.one * pad * 2f;
            var ringImg = ring.GetComponent<Image>();
            ringImg.sprite = tile.image.sprite;
            ringImg.type = tile.image.type;
            ringImg.pixelsPerUnitMultiplier = tile.image.pixelsPerUnitMultiplier;
            ringImg.raycastTarget = false;
            Color ink = UIKit.Ink;

            float bounceHeight = Mathf.Clamp(rt.sizeDelta.y * 0.22f, 14f, 60f);
            for (float t = 0f; t < seconds; t += Time.unscaledDeltaTime)
            {
                float k = Mathf.Clamp01(t / 0.25f);                       // entrada suave
                foreach (var o in others) o.img.color = Color.Lerp(o.col, new Color(o.col.r, o.col.g, o.col.b, 0.22f), k);
                float phase = (t * 2.6f) % 1f;                             // 2,6 botes por segundo
                float hop = 4f * phase * (1f - phase);                     // parábola 0→1→0
                float squash = phase < 0.08f || phase > 0.92f ? 0.1f : 0f;  // aplastado al tocar suelo
                rt.anchoredPosition = basePos + Vector2.up * hop * bounceHeight * k;
                float grow = Mathf.Lerp(1f, 1.12f, k);
                rt.localScale = new Vector3(grow + squash * k, grow - squash * k, 1f);
                ringRt.anchoredPosition = rt.anchoredPosition;
                ringRt.localScale = rt.localScale;
                ringImg.color = new Color(ink.r, ink.g, ink.b, k * (0.65f + 0.35f * Mathf.Sin(t * 10f)));
                yield return null;
            }

            Destroy(ring);
            rt.anchoredPosition = basePos;
            rt.localScale = Vector3.one;
            rt.SetSiblingIndex(sibling);
            foreach (var o in others) o.img.color = o.col;
        }

        private IEnumerator CountdownThen(System.Action next)
        {
            state = State.Countdown;
            RefreshHud(instant: true);
            v.board.gameObject.SetActive(true);
            if (InRun) ShowBoard(ColorBoardGenerator.Grey(ActiveGridSize, rng));
            for (int i = cfg.countdownSeconds; i > 0; i--)
            {
                v.countdownText.text = i.ToString();
                juice.PopIn(v.countdownText.transform, 0f, 0.3f, 1.6f);
                sfx.Play(Sfx.Id.Tick, 1f, 0.8f);
                for (float t = 0; t < 0.6f; t += Time.unscaledDeltaTime) { while (state == State.Paused) yield return null; yield return null; }
            }
            v.countdownText.text = "";
            sfx.Play(Sfx.Id.Go);
            next();
        }

        private void BeginRound()
        {
            roundTime = run.RoundTime;
            timeLeft = roundTime;
            hitsThisRound = wrongThisRound = 0;
            displayedRoundScore = run.roundScore;
            lastTickSecond = -1;
            NewBoard();
            state = State.Playing;
            RefreshHud(instant: true);
        }

        private void NewBoard()
        {
            if (normal != null && normal.specials)
            {
                var previous = normal.kind;
                normal.kind = Progression.Pick(cfg, Tuning.Current, normal.hits, previous, rng);
                // Director (solo Normal en solitario): recta final más fácil hacia el récord y remates difíciles
                dirBoard = director != null ? director.Next(normal.points, RunDuration()) : default;
                if (dirBoard.mood == RunDirector.Mood.Ease) normal.kind.fx = Effect.None;
                else if (dirBoard.mood == RunDirector.Mood.Lethal) normal.kind.fx = Progression.HardestUnlocked(cfg, Tuning.Current, normal.hits);
                float sep = normal.MinSeparation * (dirBoard.Manipulated ? dirBoard.separationScale : 1f);
                var colors = SoloColors;
                current = ColorBoardGenerator.GenerateWith(colors, normal.GridSize, sep, cfg.normalSameFamily, f => colors.families[f].spawnWeight, rng);
                ShowBoard(current);
                ApplyKind(normal.kind);
                // Aviso grande al entrar en un especial nuevo o al crecer la cuadrícula
                if (normal.kind.fx != Effect.None && normal.kind.fx != previous.fx) ShowBanner(normal.kind.Banner);
                else if (lastBoardSize > 0 && current.size != lastBoardSize) ShowBanner($"{current.size}×{current.size}");
                lastBoardSize = current.size;
            }
            else if (normal != null)
            {
                current = ColorBoardGenerator.GenerateWith(cfg, normal.GridSize, normal.MinSeparation, cfg.normalSameFamily, f => cfg.families[f].spawnWeight,
                    mode == Mode.Online ? DuelBoardRng() : rng);
                ShowBoard(current);
                var variant = normal.BoardVariant;
                ApplyKind(new BoardKind(Shape.Square, variant == NormalRun.Variant.Stripes ? Effect.Stripes : variant == NormalRun.Variant.Flash ? Effect.Flash : Effect.None));
            }
            else
            {
                current = ColorBoardGenerator.Generate(run, rng);
                ShowBoard(current);
            }
            boardShownAt = Time.time;
        }

        // Forma de las fichas y de la muestra, y efecto de la muestra:
        //  · Rayas blancas u oscuras por encima de la muestra.
        //  · Memoria: el color se ve unos segundos (con un anillo que se vacía) y luego se oculta.
        //  · Encoger: la muestra se hace pequeña hasta desaparecer.
        //  · Tambaleo y giro: la muestra se balancea o gira.
        // En memoria y encoger, al fallar se vuelve a ver el color un momento.
        private void ApplyKind(BoardKind kind)
        {
            boardKind = kind;
            fxTime = 0f;
            int count = current != null ? current.size * current.size : 0;
            float tileRadius = v.tiles.Count > 0 ? v.tiles[0].image.pixelsPerUnitMultiplier : 0.5f;
            for (int i = 0; i < count && i < v.tiles.Count; i++) ColorifyView.SetShape(v.tiles[i].image, kind.shape, tileRadius, v.TileSize);
            ColorifyView.SetShape(v.swatch, kind.shape, 0.35f, ColorifyView.Layout.SwatchSize);
            ColorifyView.SetShape(v.swatchShadow, kind.shape, 0.35f, ColorifyView.Layout.SwatchSize);

            bool stripes = kind.fx == Effect.Stripes || kind.fx == Effect.DarkStripes;
            v.swatchStripes.gameObject.SetActive(stripes);
            if (stripes)
            {
                v.swatchStripes.sprite = ColorifyView.StripesSprite(cfg.normalStripeCoverage, kind.shape);
                v.swatchStripes.color = kind.fx == Effect.DarkStripes ? new Color(0.09f, 0.08f, 0.08f, 1f) : Color.white;
                v.swatchStripes.preserveAspect = true;
            }
            flashLeft = kind.fx == Effect.Flash ? cfg.normalFlashSeconds : kind.fx == Effect.Shrink ? cfg.normalShrinkSeconds : 0f;
            flashRevealLeft = 0f;
            v.swatchRing.gameObject.SetActive(kind.fx == Effect.Flash);
            v.swatchRing.fillAmount = 1f;
            if (kind.fx == Effect.Flash) v.FitRing(kind.shape);
            SetSwatchTransform(0f, 1f, Vector2.zero);
            SetSwatchHidden(false);
        }

        private void SetSwatchTransform(float degrees, float scale, Vector2 offset)
        {
            var rot = Quaternion.Euler(0f, 0f, degrees);
            var s = new Vector3(scale, scale, 1f);
            v.swatch.rectTransform.localRotation = rot;
            v.swatch.rectTransform.localScale = s;
            v.swatch.rectTransform.anchoredPosition = v.swatchBase + offset;
            v.swatchShadow.rectTransform.localRotation = rot;
            v.swatchShadow.rectTransform.localScale = s;
            v.swatchShadow.rectTransform.anchoredPosition = v.shadowBase + offset;
        }

        // La muestra vuelve a verse entera (al perder o al acabar la ronda)
        private void RevealSwatch()
        {
            if (boardKind.fx != Effect.Flash && boardKind.fx != Effect.Shrink) return;
            flashLeft = 0f;
            flashRevealLeft = 0f;
            v.swatchRing.gameObject.SetActive(false);
            SetSwatchTransform(0f, 1f, Vector2.zero);
            SetSwatchHidden(false);
        }

        // Tras un fallo en memoria o encoger, si la muestra ya no se ve, se enseña un momento
        private void PeekSwatchAfterMiss()
        {
            if ((boardKind.fx != Effect.Flash && boardKind.fx != Effect.Shrink) || flashLeft > 0f) return;
            flashRevealLeft = cfg.normalFlashOnMiss;
            SetSwatchTransform(0f, 1f, Vector2.zero);
            SetSwatchHidden(false);
            juice.Punch(v.swatch.transform, 0.12f, 0.2f);
        }

        private void SetSwatchHidden(bool hidden)
        {
            if (current == null) return;
            v.swatch.color = hidden ? UIKit.PaperDark : current.TargetColor;
            v.swatchHidden.gameObject.SetActive(hidden);
        }

        private void UpdateBoardFx(float dt)
        {
            fxTime += dt;
            switch (boardKind.fx)
            {
                case Effect.Flash:
                case Effect.Shrink:
                {
                    bool shrink = boardKind.fx == Effect.Shrink;
                    if (flashLeft > 0f)
                    {
                        flashLeft -= dt;
                        float k = Mathf.Clamp01(flashLeft / Mathf.Max(0.01f, shrink ? cfg.normalShrinkSeconds : cfg.normalFlashSeconds));
                        if (shrink) SetSwatchTransform(0f, Mathf.Max(0.001f, k * (0.85f + 0.15f * k)), Vector2.zero);   // se acelera al final
                        else v.swatchRing.fillAmount = k;
                        if (flashLeft <= 0f)
                        {
                            v.swatchRing.gameObject.SetActive(false);
                            SetSwatchTransform(0f, 1f, Vector2.zero);
                            SetSwatchHidden(true);
                            if (shrink) juice.PopIn(v.swatch.transform, 0f, 0.18f, 0.7f);
                        }
                    }
                    else if (flashRevealLeft > 0f)
                    {
                        flashRevealLeft -= dt;
                        if (flashRevealLeft <= 0f) SetSwatchHidden(true);
                    }
                    break;
                }
                case Effect.Wobble:
                {
                    float deg = cfg.normalWobbleDegrees * Mathf.Sin(fxTime * 7.5f) * (0.8f + 0.2f * Mathf.Sin(fxTime * 2.1f));
                    var off = new Vector2(16f * Mathf.Sin(fxTime * 4.3f), 6f * Mathf.Sin(fxTime * 9.1f));
                    SetSwatchTransform(deg, 1f + 0.03f * Mathf.Sin(fxTime * 11f), off);
                    break;
                }
                case Effect.Spin:
                    SetSwatchTransform(-cfg.normalSpinSpeed * fxTime, 1f, Vector2.zero);
                    break;
                case Effect.MoveRight:
                case Effect.MoveLeft:
                {
                    // Cruza la pantalla, sale por un lado y vuelve a entrar por el otro, sin parar. Empieza en el centro.
                    float width = v.game.rect.width > 0f ? v.game.rect.width : ColorifyView.Layout.RefW;
                    float span = width + ColorifyView.Layout.SwatchSize * 1.15f;
                    float dir = boardKind.fx == Effect.MoveRight ? 1f : -1f;
                    float x = Mathf.Repeat(fxTime * cfg.normalMoveSpeed + span * 0.5f, span) - span * 0.5f;
                    SetSwatchTransform(0f, 1f, new Vector2(dir * x, 0f));
                    break;
                }
            }
        }

        private void ShowBoard(ColorBoard b)
        {
            boardKind = BoardKind.Plain;
            flashLeft = flashRevealLeft = 0f;
            v.swatchStripes.gameObject.SetActive(false);
            v.swatchRing.gameObject.SetActive(false);
            v.swatchHidden.gameObject.SetActive(false);
            SetSwatchTransform(0f, 1f, Vector2.zero);
            ColorifyView.SetShape(v.swatch, Shape.Square, 0.35f, ColorifyView.Layout.SwatchSize);
            ColorifyView.SetShape(v.swatchShadow, Shape.Square, 0.35f, ColorifyView.Layout.SwatchSize);
            v.LayoutTiles(b.size);
            for (int i = 0; i < b.size * b.size && i < v.tiles.Count; i++) ColorifyView.SetShape(v.tiles[i].image, Shape.Square, v.tiles[i].image.pixelsPerUnitMultiplier);
            for (int i = 0; i < b.tiles.Count; i++)
            {
                v.tiles[i].image.color = b.tiles[i].ToColor();
                juice.PopIn(v.tiles[i].transform, 0f, 0.12f, 0.88f);
            }
            v.swatch.color = b.TargetColor;
            juice.Punch(v.swatch.transform, 0.08f, 0.18f);
        }

        private void OnTilePressed(Tile tile)
        {
            if (state != State.Playing || current == null) return;
            if (mode == Mode.Race) { RaceTap(tile); return; }
            if (normal != null) { if (tile.index == current.correctIndex) NormalHit(tile); else Miss(tile); return; }
            if (tile.index == current.correctIndex) Hit(tile);
            else Miss(tile);
        }

        private void Hit(Tile tile)
        {
            float reaction = Time.time - boardShownAt;
            int fam = current.targetFamily;
            int pts = run.PointsFor(fam, reaction);
            run.roundScore += pts;
            run.totalScore += pts;
            run.hits++;
            hitsThisRound++;
            if (reaction < run.bestReaction) run.bestReaction = reaction;

            bool warm = cfg.families[fam].basePoints >= 45;
            Color col = current.TargetColor;
            juice.Punch(tile.transform, 0.2f);
            juice.Burst(tile.transform.position, col, warm ? 16 : 8, warm ? 1200f : 800f);
            juice.FloatText(tile.transform.position, "+" + UIKit.Thousands(pts), UIKit.Ink, warm ? 90f : 70f);
            if (warm) juice.Shake(v.board, 10f, 0.15f);
            sfx.Play(warm ? Sfx.Id.HitWarm : Sfx.Id.Hit, 1f + 0.025f * Mathf.Min(hitsThisRound, 20));
            Haptics.Pulse(warm ? 25 : 10);

            if (run.roundScore >= run.Target) { StartCoroutine(RoundCleared()); return; }
            NewBoard();
        }

        private void Miss(Tile tile)
        {
            float penalty;
            if (normal != null)
            {
                normal.misses++; normal.streak = 0; penalty = normal.MissPenalty;
                if (normal.specials && normal.chain > 1) { normal.chain = 1; v.multText.text = "x1"; juice.Shake((RectTransform)v.multChip.transform, 12f, 0.25f); }
            }
            else { run.wrongTaps++; penalty = roundTime * cfg.wrongTapPenaltyFraction; }
            wrongThisRound++;
            timeLeft -= penalty;
            if (normal != null)
            {
                int code = boardKind.Code(current.size);
                if (!dirBoard.Manipulated) RecordMiss(code);
                if (mode == Mode.Online) duel?.Miss(normal.hits, timeLeft, code);
                // Memoria y encoger: al fallar, la muestra se vuelve a ver un momento
                PeekSwatchAfterMiss();
            }
            juice.Shake((RectTransform)tile.transform, 22f, 0.25f);
            juice.Shake(v.board, 8f, 0.2f);
            juice.ColorFlash(v.timerFill, UIKit.Danger, 0.35f);
            juice.FloatText(v.timerBack.transform.position, "-" + penalty.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s", UIKit.Danger, 64f, 90f);
            sfx.Play(Sfx.Id.Wrong);
            Haptics.Pulse(50);
        }

        private void Update()
        {
            // El portal sabe en todo momento si se está jugando (CrazyGames: gameplayStart / gameplayStop)
            bool playing = state == State.Playing || state == State.Countdown || state == State.Resolving;
            if (playing != StorePlatform.GameplayActive) { if (playing) StorePlatform.GameplayStart(); else StorePlatform.GameplayStop(); }
            UpdateOnline();
            if (state == State.Playing && normal != null) normalPlayMs += Mathf.Min(Time.deltaTime, 0.1f) * 1000f;
            if (PausePressed() && !CoachActive)
            {
                if (state == State.Paused) Resume();
                else if ((state == State.Playing || state == State.Countdown) && mode != Mode.Race) Pause();
                else if (state != State.Playing && state != State.Countdown && state != State.Resolving) GoBack();
            }

#if UNITY_EDITOR
            // Trampa del Editor: +50.000 puntos acumulados para probar los desbloqueos de COLLECTION
            if (state == State.Menu && KeyPressed("u")) { save.lifetimePoints += 50000; save.Save(); RefreshMenuCollection(); Debug.Log("[Colorify] Puntos acumulados: " + save.lifetimePoints); }
#endif
            if (mode == Mode.Race) UpdateRace();
            else if (state == State.Playing)
            {
                // El director puede hacer que el tiempo real corra algo más deprisa (la barra sigue al tiempo real)
                float drain = director != null && normal != null ? director.DrainScale(dirBoard.mood) : 1f;
                timeLeft -= Mathf.Min(Time.deltaTime, 0.1f) * drain;
                if (normal != null) UpdateBoardFx(Mathf.Min(Time.deltaTime, 0.1f));
#if UNITY_EDITOR
                if (run != null && KeyPressed("n")) { run.roundScore = run.Target; StartCoroutine(RoundCleared()); return; }   // trampa: superar ronda
                if (KeyPressed("k")) timeLeft = 0f;                                                                 // trampa: perder
#endif
                int sec = Mathf.CeilToInt(timeLeft);
                if (timeLeft > 0 && timeLeft < 5f && sec != (int)lastTickSecond)
                {
                    lastTickSecond = sec;
                    sfx.Play(Sfx.Id.Tick, 1.2f, 0.7f);
                    juice.Punch(v.timerBack.transform, 0.06f, 0.15f);
                }
                if (timeLeft <= 0f)
                {
                    timeLeft = 0f;
                    if (mode == Mode.Online && normal != null) duel?.Out(normal.hits);
                    StartCoroutine(normal != null ? NormalOver() : RoundFailed());
                }
            }

            if (InRun && state != State.Menu) RefreshHud(instant: false);
        }

        private void RefreshHud(bool instant)
        {
            if (normal != null)
            {
                v.roundLabel.text = mode == Mode.Online ? "ONLINE DUEL" : "NORMAL";
                if (normal.specials)
                {
                    v.scoreText.text = $"{UIKit.Thousands(normal.points)} <size=60%><color=#{ColorUtility.ToHtmlStringRGB(UIKit.InkSoft)}>PTS</color></size>";
                    v.totalText.text = save.bestNormalPoints > 0 ? "BEST " + UIKit.Thousands(save.bestNormalPoints) : "";
                }
                else
                {
                    v.scoreText.text = $"{normal.hits} <size=60%><color=#{ColorUtility.ToHtmlStringRGB(UIKit.InkSoft)}>HITS</color></size>";
                    v.totalText.text = mode == Mode.Online ? DuelHudLine() : save.bestNormalHits > 0 ? "BEST " + save.bestNormalHits : "";
                }
                SetTimer(roundTime > 0 ? Mathf.Clamp01(timeLeft / roundTime) : 1f);
                return;
            }
            if (run == null) return;
            displayedRoundScore = instant ? run.roundScore : Mathf.Lerp(displayedRoundScore, run.roundScore, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
            if (Mathf.Abs(displayedRoundScore - run.roundScore) < 1f) displayedRoundScore = run.roundScore;
            v.scoreText.text = $"{UIKit.Thousands((long)displayedRoundScore)} <size=60%><color=#{ColorUtility.ToHtmlStringRGB(UIKit.InkSoft)}>/ {UIKit.Thousands((long)run.Target)}</color></size>";
            v.totalText.text = "TOTAL " + UIKit.Thousands(run.totalScore);
            v.roundLabel.text = "ROUND " + run.RoundLabel + (run.IsBossRound ? " · BOSS" : "");
            v.multText.text = "x" + run.Multiplier.ToString("0.#");
            float frac = roundTime > 0 ? Mathf.Clamp01(timeLeft / roundTime) : 1f;
            if (state != State.Playing && state != State.Paused) frac = 1f;
            SetTimer(frac);
        }

        private void SetTimer(float frac)
        {
            var fr = v.timerFill.rectTransform;
            fr.anchorMax = new Vector2(Mathf.Max(0.02f, frac), 1f);
            fr.offsetMin = fr.offsetMax = Vector2.zero;
            bool low = frac < 0.25f && state == State.Playing;
            if (low) v.timerFill.color = Color.Lerp(UIKit.Danger, UIKit.Ink, 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 14f));
            else v.timerFill.color = ColorifyView.TitleColors[2];
        }

        // =====================================================================
        // Fin de ronda
        // =====================================================================

        private IEnumerator RoundCleared()
        {
            state = State.Resolving;
            float left = timeLeft;
            bool fast = left / roundTime >= cfg.fastClearFraction;
            run.streak = fast ? run.streak + 1 : 0;

            Analytics.Log("round_end", ("stage", run.stage), ("round", run.roundInStage + 1), ("grid", run.GridSize),
                ("result", "clear"), ("fast", fast), ("time_left", left), ("round_score", (long)run.roundScore),
                ("target", (long)run.Target), ("hits", hitsThisRound), ("wrong_taps", wrongThisRound), ("mult", run.Multiplier));

            sfx.Play(Sfx.Id.Clear);
            Haptics.Pulse(40);
            v.stampText.text = "CLEAR!";
            v.stampSub.text = fast ? $"FAST!  MULT x{run.Multiplier:0.#}" : "Too slow: mult streak reset";
            juice.PopIn(v.stampText.transform, 0f, 0.35f, 1.8f);
            juice.PopIn(v.stampSub.transform, 0.15f, 0.3f, 0.5f);
            juice.Punch(v.multChip.transform, fast ? 0.35f : 0.1f, 0.35f);
            for (int i = 0; i < current.tiles.Count; i++)
                juice.Burst(v.tiles[i].transform.position, v.tiles[i].image.color, 3, 700f, 22f);
            yield return new WaitForSecondsRealtime(1.1f);
            v.stampText.text = v.stampSub.text = "";

            if (!run.victoryReached && run.GridSize >= cfg.maxGridSize)
            {
                run.victoryReached = true;
                Analytics.Log("run_victory", ("stage", run.stage), ("total_score", run.totalScore), ("duration_sec", RunDuration()));
                state = State.Victory;
                sfx.Play(Sfx.Id.Victory);
                Show(v.victory);
                yield break;
            }
            ShowCards();
        }

        private void AfterVictory() { sfx.Play(Sfx.Id.Click); Hide(v.victory); ShowCards(); }

        // Tras superar una ronda: 1 elección normal + 1 extra por cada ronda saltada desde la última pantalla de cartas.
        // Cada elección es una oferta nueva de 3 cartas, de la que se coge una.
        private int picksTotal, picksDone;

        private void ShowCards()
        {
            picksTotal = 1 + run.pendingExtraPicks;
            picksDone = 0;
            run.pendingExtraPicks = 0;
            OfferNextPick();
        }

        private void OfferNextPick()
        {
            state = State.Cards;
            v.cardsTitle.text = "ROUND " + run.RoundLabel + " CLEAR";
            v.cardsSub.text = picksTotal > 1
                ? $"Pick one upgrade  ·  {picksDone + 1} of {picksTotal}" + (picksDone > 0 ? "\n<size=80%>Extra pick from a skipped round</size>" : "")
                : "Pick one upgrade";
            DealOffer();
            if (picksDone == 0) Show(v.cards);
            else juice.Punch(v.cardsSub.transform, 0.15f);
        }

        private void DealOffer()
        {
            for (int i = v.cardsRow.childCount - 1; i >= 0; i--) Destroy(v.cardsRow.GetChild(i).gameObject);
            var offer = run.OfferCards(rng);
            string source = picksDone == 0 ? "choice" : "skip_extra";
            var size = new Vector2(960, 260);
            for (int i = 0; i < offer.Count; i++)
            {
                var card = offer[i];
                var b = ColorifyView.CardButton(v.cardsRow, card, run, size, () => PickCard(card, source));
                UIKit.Place((RectTransform)b.transform, 0.5f, 1f, size, new Vector2(0, -size.y * 0.5f - i * (size.y + 30)));
                juice.PopIn(b.transform, 0.08f * i, 0.3f, 0.7f);
            }
            ColorifyView.ColorOdds(v.cardsOdds, run);
            RefreshReroll();
        }

        private void RefreshReroll()
        {
            int left = run.RerollsLeft;
            var label = v.cardsReroll.GetComponentInChildren<TMPro.TextMeshProUGUI>();
            label.text = left > 0 ? $"REROLL  ·  {left} LEFT THIS STAGE" : "NO REROLLS LEFT THIS STAGE";
            v.cardsReroll.interactable = left > 0;
            v.cardsReroll.GetComponent<Image>().color = left > 0 ? ColorifyView.TitleColors[1] : UIKit.PaperDark;
        }

        // Cambia las 3 cartas de esta elección por otras 3 (uno por plazo)
        private void RerollCards()
        {
            if (state != State.Cards || !run.TryUseReroll()) return;
            sfx.Play(Sfx.Id.Card, 0.85f);
            Analytics.Log("card_reroll", ("stage", run.stage), ("round", run.roundInStage + 1));
            DealOffer();
        }

        private void PickCard(Card card, string source)
        {
            if (state != State.Cards) return;
            sfx.Play(Sfx.Id.Card);
            run.ApplyCard(card);
            Analytics.Log("card_pick", ("card_id", card.Id(cfg)), ("card_type", card.type.ToString()),
                ("stage", run.stage), ("source", source));
            picksDone++;
            if (picksDone < picksTotal) { OfferNextPick(); return; }
            run.AdvanceRound();
            Hide(v.cards);
            ShowNextRound();
        }

        private void ShowNextRound(string notice = null)
        {
            state = State.NextRound;
            v.nextTitle.text = "ROUND " + run.RoundLabel;
            v.nextBoss.text = run.IsBossRound ? "BOSS ROUND" : "";
            int n = run.GridSize;
            string info = $"Target  <b>{UIKit.Thousands((long)run.Target)}</b>\n{n}×{n} grid · {Mathf.RoundToInt(run.RoundTime)}s · mult x{run.Multiplier:0.#}";
            if (run.pendingExtraPicks > 0)
                info += $"\n<b>+{run.pendingExtraPicks} extra card pick{(run.pendingExtraPicks > 1 ? "s" : "")}</b> after your next clear";
            if (!string.IsNullOrEmpty(notice)) info = notice + "\n" + info;
            v.nextInfo.text = info;
            v.nextSkip.gameObject.SetActive(run.CanSkip);
            Show(v.nextRound);
        }

        private void PlayNextRound()
        {
            if (state != State.NextRound) return;
            sfx.Play(Sfx.Id.Click);
            Hide(v.nextRound);
            StartCoroutine(CountdownThen(BeginRound));
        }

        // Saltar: no juegas la ronda y no hay cartas ahora; a cambio, tras la siguiente ronda superada eliges una carta
        // extra (de una oferta nueva de 3) por cada ronda saltada. Si pierdes antes, las elecciones guardadas se pierden.
        // El multiplicador se conserva.
        private void SkipRound()
        {
            if (state != State.NextRound || !run.CanSkip) return;
            Analytics.Log("round_end", ("stage", run.stage), ("round", run.roundInStage + 1), ("grid", run.GridSize),
                ("result", "skip"), ("mult", run.Multiplier));
            run.pendingExtraPicks++;
            run.AdvanceRound();
            sfx.Play(Sfx.Id.Card);
            ShowNextRound("Round skipped");
            juice.Punch(v.nextTitle.transform, 0.2f);
        }

        private IEnumerator RoundFailed()
        {
            state = State.Resolving;
            Analytics.Log("round_end", ("stage", run.stage), ("round", run.roundInStage + 1), ("grid", run.GridSize),
                ("result", "fail"), ("round_score", (long)run.roundScore), ("target", (long)run.Target),
                ("hits", hitsThisRound), ("wrong_taps", wrongThisRound), ("mult", run.Multiplier));
            sfx.Play(Sfx.Id.Lose);
            Haptics.Pulse(80);
            juice.Shake(v.board, 26f, 0.4f);
            v.stampText.text = "TIME!";
            juice.PopIn(v.stampText.transform, 0f, 0.35f, 1.8f);
            yield return new WaitForSecondsRealtime(0.9f);
            v.stampText.text = "";
            ShowGameOver();
        }

        private void ShowGameOver()
        {
            state = State.GameOver;
            if (mode == Mode.Online && normal != null) { DuelAfterOut(); return; }
            if (normal != null) { ShowNormalGameOver(); return; }
            bool isRecord = run.totalScore > save.bestScore;
            v.overScore.text = UIKit.Thousands(run.totalScore);
            v.overBest.text = isRecord ? "NEW BEST!" : "BEST " + UIKit.Thousands(save.bestScore);
            v.overInfo.text = $"Reached round {run.RoundLabel}" + (run.victoryReached ? " · WIN" : "");
            var ids = new List<string>();
            foreach (var c in run.cards) ids.Add(c.Id(cfg));
            ColorifyView.MiniCards(v.overCardsRow, ids, cfg);
            if (overUnlock != null) overUnlock.text = "";
            ApplyFirstRunOverButtons(false);
            SetOverBest(v.overBest.text, isRecord);
            SetOverStats();
            SyncUnlockStrip();

            bool nearRecord = save.bestScore > 0 && run.totalScore >= save.bestScore * cfg.continueNearRecordFraction;
            bool everyFew = save.runsSinceContinueOffer >= cfg.continueEveryRuns - 1;
            bool offer = !run.continueUsed && ads.IsReady && (nearRecord || everyFew);
            v.overContinue.gameObject.SetActive(offer);
            if (offer) continueOffered = true;
            Show(v.gameOver);
            if (isRecord) juice.Punch(v.overBest.transform, 0.3f, 0.4f);
            // Sin oferta de continuar, la partida se guarda ya (por si el jugador cierra la pestaña aquí)
            if (!offer) FinishRun("lose");
        }

        private void ShowNormalGameOver()
        {
            bool isRecord = normal.points > save.bestNormalPoints;
            v.overScore.text = UIKit.Thousands(normal.points) + " <size=40%>PTS</size>";
            v.overBest.text = isRecord ? "NEW BEST!" : "BEST " + UIKit.Thousands(save.bestNormalPoints);
            v.overInfo.text = $"{normal.hits} {(normal.hits == 1 ? "hit" : "hits")}  ·  best combo x{normal.bestChain}  ·  {normal.misses} misses";
            ColorifyView.MiniCards(v.overCardsRow, null, cfg);
            ShowUnlockLine(normal.points);
            ApplyFirstRunOverButtons(firstRun && mode == Mode.Normal);
            bool nearRecord = save.bestNormalPoints > 0 && normal.points >= save.bestNormalPoints * cfg.continueNearRecordFraction;
            // «Te faltaron X puntos»: el récord a la vista invita a otra partida
            if (!isRecord && nearRecord)
                v.overBest.text = $"ONLY {UIKit.Thousands(save.bestNormalPoints - normal.points)} PTS FROM YOUR BEST!";
            overNearRecord = nearRecord || isRecord;
            SetOverBest(v.overBest.text, isRecord);
            SetOverStats(UIKit.Thousands(normal.hits), "HITS", "×" + normal.bestChain, "BEST COMBO", normal.misses.ToString(), "MISSES");
            SyncUnlockStrip();
            bool everyFew = save.runsSinceContinueOffer >= cfg.continueEveryRuns - 1;
            // Cerca del récord el «continuar» se ofrece siempre; a quien acepta casi siempre, hasta dos veces por partida
            int maxContinues = save.continueOffers >= 4 && save.continueAccepts >= 0.75f * save.continueOffers ? 2 : 1;
            bool offer = normal.continuesUsed < maxContinues && ads.IsReady && (nearRecord || isRecord || everyFew);
            v.overContinue.gameObject.SetActive(offer);
            if (offer) { continueOffered = true; save.continueOffers++; }
            SyncOverShare(isRecord, offer);
            Show(v.gameOver);
            if (isRecord) juice.Punch(v.overBest.transform, 0.3f, 0.4f);
            if (!offer) FinishRun("lose");
        }

        private void ContinueWithAd()
        {
            if (state == State.GameOver && normal != null) { ContinueNormal(); return; }   // el botón solo sale si quedan
            if (state != State.GameOver || run == null || run.continueUsed) return;
            SetContinueLabel("LOADING AD...", false);
            ads.ShowRewarded("continue", rewarded =>
            {
                Analytics.Log("continue_offer", ("accepted", true), ("rewarded", rewarded), ("stage", run.stage));
                if (!rewarded) { ContinueFailed(); return; }
                SetContinueLabel(ContinueLabel, true);
                run.continueUsed = true;
                Hide(v.gameOver);
                // Se repite la ronda con el tiempo completo y conservando los puntos ya hechos en ella
                StartCoroutine(CountdownThen(() =>
                {
                    roundTime = run.RoundTime;
                    timeLeft = roundTime;
                    lastTickSecond = -1;
                    NewBoard();
                    state = State.Playing;
                }));
            });
        }

        // Botón de continuar con anuncio: mientras carga lo dice, y si no hay anuncio (bloqueador, sin inventario,
        // anuncio cancelado) avisa un momento en vez de desaparecer sin más
        private const string ContinueLabel = "WATCH AD · ONE MORE TRY";

        private void SetContinueLabel(string text, bool interactable)
        {
            var label = v.overContinue.GetComponentInChildren<TMPro.TextMeshProUGUI>();
            if (label != null) label.text = text;
            v.overContinue.interactable = interactable;
        }

        private void ContinueFailed()
        {
            SetContinueLabel("NO AD AVAILABLE", false);
            StartCoroutine(HideContinueSoon());
        }

        private System.Collections.IEnumerator HideContinueSoon()
        {
            yield return new WaitForSecondsRealtime(1.8f);
            if (v.overContinue == null) yield break;
            v.overContinue.gameObject.SetActive(false);
            SetContinueLabel(ContinueLabel, true);
        }

        // Modo Normal: el anuncio devuelve el tiempo inicial una vez por partida
        private void ContinueNormal()
        {
            SetContinueLabel("LOADING AD...", false);
            ads.ShowRewarded("continue", rewarded =>
            {
                Analytics.Log("continue_offer", ("accepted", true), ("rewarded", rewarded), ("mode", "normal"), ("hits", normal.hits));
                if (!rewarded) { ContinueFailed(); return; }
                SetContinueLabel(ContinueLabel, true);
                normal.continueUsed = true;
                normal.continuesUsed++;
                save.continueAccepts++;
                Hide(v.gameOver);
                timeLeft = Mathf.Min(normal.StartTime, normal.MaxTime);
                // Bonus por volver (RunDirector): un empujón de puntos que hace apetecible el «continuar»
                long bonus = director != null ? director.ReviveBonus() : 0;
                if (bonus > 0)
                {
                    normal.points += bonus;
                    juice.FloatText(v.scoreText.transform.position + Vector3.down * 90f, "BONUS +" + UIKit.Thousands(bonus), ColorifyView.TitleColors[3], 90f, 200f);
                }
                StartCoroutine(CountdownThen(() =>
                {
                    lastTickSecond = -1;
                    NewBoard();
                    state = State.Playing;
                }));
            });
        }

        // Cierra la partida una sola vez: guardado local y evento game_end
        private void FinishRun(string result)
        {
            if (mode == Mode.Online && normal != null)
            {
                Analytics.Log("game_end", ("mode", "online"), ("level_id", "duel"), ("duration_sec", RunDuration()), ("result", result),
                    ("hits", normal.hits), ("misses", normal.misses), ("opp_hits", oppHits), ("ghost", oppInfo != null && oppInfo.ghost));
                normal = null;
                return;
            }
            if (normal != null)
            {
                SubmitOnline("points", normal.points, normal.hits == 1 ? "1 hit" : $"{normal.hits} hits", hitSamples, missSamples,
                    Mathf.RoundToInt(normalPlayMs), result == "quit" ? "quit" : "time");
                save.normalRunsPlayed++;
                save.lifetimePoints += normal.points;
                save.recentRunSeconds.Add(RunDuration());
                while (save.recentRunSeconds.Count > 7) save.recentRunSeconds.RemoveAt(0);
                if (normal.hits > save.bestNormalHits) save.bestNormalHits = normal.hits;
                if (normal.points > save.bestNormalPoints) save.bestNormalPoints = normal.points;
                StorePlatform.SubmitScore("best", save.bestNormalPoints);   // clasificación de la plataforma, si la tiene
                save.runsSinceContinueOffer = continueOffered ? 0 : save.runsSinceContinueOffer + 1;
                save.Save();
                Analytics.Log("game_end", ("mode", "normal"), ("level_id", "run"), ("duration_sec", RunDuration()), ("result", result),
                    ("hits", normal.hits), ("points", normal.points), ("best_combo", normal.bestChain), ("misses", normal.misses), ("best_streak", normal.bestStreak), ("grid", normal.GridSize),
                    ("continue_used", normal.continueUsed),
                    ("dir_ease", director != null ? director.EaseBoards : 0), ("dir_lethal", director != null ? director.LethalBoards : 0),
                    ("dir_cut_points", director != null ? director.CutPoints : 0));
                normal = null;
                director = null;
                return;
            }
            if (run == null) return;
            if (run.victoryReached && result != "quit") result = "win";
            var rec = new RunRecord
            {
                score = run.totalScore, stage = run.stage, round = run.roundInStage + 1, victory = run.victoryReached,
                date = System.DateTime.UtcNow.ToString("yyyy-MM-dd"),
            };
            foreach (var c in run.cards) rec.cards.Add(c.Id(cfg));
            SubmitOnline("survival", run.totalScore, $"Round {run.RoundLabel}" + (run.victoryReached ? " WIN" : ""), null, null);
            save.runsSinceContinueOffer = continueOffered ? 0 : save.runsSinceContinueOffer + 1;
            save.AddRun(rec);
            save.Save();

            Analytics.Log("game_end", ("mode", "survival"), ("level_id", "run"), ("duration_sec", RunDuration()), ("result", result),
                ("total_score", run.totalScore), ("stage_reached", run.stage), ("cards", run.cards.Count),
                ("continue_used", run.continueUsed));
            run = null;
        }

        private int RunDuration() => Mathf.RoundToInt(Time.realtimeSinceStartup - runStartedAt - pausedTotal);

        // =====================================================================
        // Pausa y ajustes
        // =====================================================================

        private void Pause()
        {
            if (state != State.Playing && state != State.Countdown) return;
            if ((mode == Mode.Online && normal != null) || mode == Mode.Race) return;   // en línea no se puede pausar
            stateBeforePause = state;
            state = State.Paused;
            pausedAt = Time.realtimeSinceStartup;
            RefreshToggles();
            Show(v.pause);
        }

        private void Resume()
        {
            if (state != State.Paused) return;
            sfx.Play(Sfx.Id.Click);
            pausedTotal += Time.realtimeSinceStartup - pausedAt;
            Hide(v.pause);
            state = stateBeforePause;
            if (state == State.Playing) boardShownAt = Time.time;   // no penaliza la velocidad por la pausa
        }

        private void QuitRun()
        {
            pausedTotal += Time.realtimeSinceStartup - pausedAt;
            StopAllCoroutines();
            v.countdownText.text = v.stampText.text = v.stampSub.text = "";
            FinishRun("quit");
            ShowMenu();
        }

        private void ToggleSound()
        {
            save.soundOn = !save.soundOn;
            Sfx.Enabled = save.soundOn;
            music.SetOn(save.soundOn);
            save.Save();
            sfx.Play(Sfx.Id.Click);
            RefreshToggles();
        }

        private void ToggleVibration()
        {
            save.vibrationOn = !save.vibrationOn;
            Haptics.Enabled = save.vibrationOn;
            save.Save();
            Haptics.Pulse(30);
            RefreshToggles();
        }

        private void RefreshToggles()
        {
            string s = save.soundOn ? "SOUND ON" : "SOUND OFF";
            if (v.menuSoundLabel != null) v.menuSoundLabel.text = s;
            if (menuSoundIcon != null) menuSoundIcon.sprite = UIKit.IconSprite(save.soundOn ? "audioOn" : "audioOff");
            if (v.pauseSoundLabel != null) v.pauseSoundLabel.text = s;
            if (v.pauseVibrationLabel != null) v.pauseVibrationLabel.text = save.vibrationOn ? "VIBRATION ON" : "VIBRATION OFF";
        }

        // Al cambiar de pestaña o bloquear el móvil, se pausa
        private void OnApplicationFocus(bool focus) { if (!focus) Pause(); }
        private void OnApplicationPause(bool paused) { if (paused) Pause(); }

        // =====================================================================
        // Teclado (ordenador): Esc o P para pausar (en los portales, solo P)
        // =====================================================================

        // En los portales, Esc es del navegador (salir de pantalla completa): solo P
        private static bool PausePressed()
        {
            bool esc = StorePlatform.AllowsEscapeKey;
#if ENABLE_INPUT_SYSTEM
            var k = Keyboard.current;
            return k != null && ((esc && k.escapeKey.wasPressedThisFrame) || k.pKey.wasPressedThisFrame);
#else
            return (esc && Input.GetKeyDown(KeyCode.Escape)) || Input.GetKeyDown(KeyCode.P);
#endif
        }

#if UNITY_EDITOR
        private static bool KeyPressed(string key)
        {
#if ENABLE_INPUT_SYSTEM
            var k = Keyboard.current;
            if (k == null) return false;
            return key == "n" ? k.nKey.wasPressedThisFrame : key == "k" ? k.kKey.wasPressedThisFrame : key == "u" && k.uKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(key);
#endif
        }
#endif
    }
}
