using System;
using System.Collections.Generic;
using UnityEngine;

namespace Colorify
{
    // Guardado local por StorePlatform: PlayerPrefs (en la web, IndexedDB del navegador) o, en Playgama, el
    // almacenamiento de su SDK, que es lo que exige. Sin cuentas ni nube propias.
    // Candidato a KovusPride.Save cuando exista el módulo.
    [Serializable]
    public class RunRecord
    {
        public long score;
        public int stage;
        public int round;
        public bool victory;
        public List<string> cards = new List<string>();
        public string date;
    }

    [Serializable]
    public class SaveData
    {
        public long bestScore;          // Supervivencia
        public int bestNormalHits;      // Normal (aciertos; lo usa el duelo para emparejar)
        public long bestNormalPoints;   // Normal (puntos, desde las formas y efectos especiales)
        public int normalRunsPlayed;
        public int runsPlayed;
        public int runsSinceContinueOffer;
        public int continueOffers, continueAccepts;              // para el «continuar» extra (RunDirector)
        public List<int> recentRunSeconds = new List<int>();     // duración de las últimas partidas de Normal
        public long lifetimePoints;                              // puntos acumulados en Normal (desbloqueos, Collection)
        public string theme = "paper";                           // tema de la interfaz elegido
        public int seenUnlocks;                                  // (antiguo) desbloqueos vistos por orden; ahora seenItems
        public List<string> seenItems = new List<string>();      // desbloqueos ya vistos en COLLECTION (aviso NEW)
        public bool collectionCoachDone;                         // tutorial de COLLECTION tras la primera partida ya hecho
        public bool ratePromptDone;                              // ya se ofreció «RATE» al batir el récord (Android, 0.03)
        public bool profileCoachDone;                            // tutorial del perfil (registrar el nombre) ya hecho
        public string emblem = "dot", nameColor = "ink";         // aspecto en el ranking (Emblems)
        public List<string> awards = new List<string>();         // emblemas de temporada ganados (los da el servidor)
        public List<string> seenAwards = new List<string>();     // los ya vistos (aviso NEW)
        public string localName = "";                            // (sin uso desde el 11/11) nombre registrado en Playgama
        public string platformName = "";                         // nombre del jugador en el ranking de la plataforma (Playgama)
        public bool soundOn = true;
        public bool vibrationOn = true;
        public List<RunRecord> topRuns = new List<RunRecord>();
        // Online: id anónimo y nombre generado («Teal Fox 42»); sin datos personales
        public string playerId = "";
        public string playerName = "";      // nombre generado (o el último elegido de las listas)
        public string accountName = "";     // con cuenta de Google: el nombre de la cuenta
        public string accountToken = "";    // sesión de la cuenta (no es la contraseña de Google; se puede revocar)
        public int onlineWins, onlineLosses;
        public int trophies;                // copia local de los trofeos (los manda el servidor)
        public int raceMaxPlayers = 8, raceRounds = 10, raceWins, racesPlayed;

        private const string Key = "colorify.save.v1";
        public const int MaxRuns = 10;

        public static SaveData Load()
        {
            try
            {
                string json = KovusPride.Publishing.StorePlatform.LoadString(Key, "");
                if (!string.IsNullOrEmpty(json)) return JsonUtility.FromJson<SaveData>(json) ?? new SaveData();
            }
            catch (Exception e) { Debug.LogWarning("[Colorify] Guardado ilegible, se empieza de cero: " + e.Message); }
            return new SaveData();
        }

        public void Save()
        {
            KovusPride.Publishing.StorePlatform.SaveString(Key, JsonUtility.ToJson(this));
        }

        // Devuelve la posición en el top local (0 = mejor) o -1 si no entra
        public int AddRun(RunRecord r)
        {
            runsPlayed++;
            if (r.score > bestScore) bestScore = r.score;
            topRuns.Add(r);
            topRuns.Sort((x, y) => y.score.CompareTo(x.score));
            if (topRuns.Count > MaxRuns) topRuns.RemoveRange(MaxRuns, topRuns.Count - MaxRuns);
            return topRuns.IndexOf(r);
        }
    }
}
