using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Числовые настройки (Настройки → Курсор / Графика / тренировка). Пишутся на UI-потоке,
    /// читаются каждый кадр на потоке рендера. Хранятся в %APPDATA%\WaveCaptPlanner2\prefs.json.
    /// </summary>
    public static class Prefs
    {
        // тренировка: чувствительность мыши, %
        public static int TrainLookSens = 100;   // обычный обзор
        public static int TrainAimSens = 60;     // в прицеле (ПКМ)

        // курсор на земле
        public static int CursorSize = 100;      // размер кольца, %
        public static bool CursorShow = true;

        // прицел в тренировке
        public static int CrosshairSize = 100;   // %
        public static int CrosshairColor = 0;    // индекс в CrosshairColors

        // «как в моей игре»: время карты идёт по часам компьютера
        public static bool TimeFollowsClock = false;

        // правая кнопка мыши, зажатая и протянутая по карте, крутит время суток (солнце); по умолчанию выключено
        public static bool RightDragTime = false;
        public static bool CheckUpdates = true; // при запуске смотреть, нет ли новой версии на GitHub
        public static bool UseCleanMap = true;  // брать карту из чистой копии архивов (Planer-map), а не из игры с редуксами
        public static bool UseMajesticMapping = true; // здания Majestic (казино, ЛСПД и др.) из раздела «Маппинг» Miami Graphics

        /// <summary>Паки маппинга Majestic, скачанные Miami Graphics: cache\&lt;место&gt;\base\vN\dlc.rpf (берётся последняя версия).</summary>
        public static List<KeyValuePair<string, string>> FindMajesticMapping()
        {
            var res = new List<KeyValuePair<string, string>>();
            if (!UseMajesticMapping) return res;
            try
            {
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiamiGraphics", "cache");
                if (!Directory.Exists(cache)) return res;
                foreach (var place in Directory.GetDirectories(cache))
                {
                    var bas = Path.Combine(place, "base");
                    if (!Directory.Exists(bas)) continue;
                    string best = null; int bestV = -1;
                    foreach (var v in Directory.GetDirectories(bas))
                    {
                        var n = Path.GetFileName(v);
                        if (n.Length > 1 && n[0] == 'v' && int.TryParse(n.Substring(1), out int vi) && vi > bestV && File.Exists(Path.Combine(v, "dlc.rpf")))
                        { bestV = vi; best = Path.Combine(v, "dlc.rpf"); }
                    }
                    if (best != null) res.Add(new KeyValuePair<string, string>("mj_" + Path.GetFileName(place).ToLowerInvariant(), best));
                }
            }
            catch { }
            return res;
        }

        /// <summary>Здания Majestic из папки «Планер-здания» (рядом с программой или в корне любого диска) — чтобы
        /// другу НЕ нужен был Miami Graphics. Внутри — файлы *.rpf (по одному на место). Пусто — нет такой папки,
        /// тогда берём из кэша Miami Graphics (FindMajesticMapping).</summary>
        public static List<KeyValuePair<string, string>> FindBundledBuildings()
        {
            var res = new List<KeyValuePair<string, string>>();
            try
            {
                var cand = new List<string> { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Планер-здания") };
                try { foreach (var d in DriveInfo.GetDrives()) if (d.DriveType == DriveType.Fixed) cand.Add(Path.Combine(d.Name, "Планер-здания")); } catch { }
                foreach (var c in cand)
                {
                    if (!Directory.Exists(c)) continue;
                    foreach (var f in Directory.GetFiles(c, "*.rpf"))
                        res.Add(new KeyValuePair<string, string>("mjb_" + Path.GetFileNameWithoutExtension(f).ToLowerInvariant(), f));
                    if (res.Count > 0) break; // берём первую найденную папку
                }
            }
            catch { }
            return res;
        }

        /// <summary>
        /// Чистая копия архивов игры для Планера: папка Planer-map (в ней files.txt — список скопированных архивов)
        /// на любом диске или рядом с программой. null — нет, карта читается из игры как есть.
        /// </summary>
        public static string FindCleanMap()
        {
            if (!UseCleanMap) return null;
            var cand = new List<string> { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Planer-map") };
            try { foreach (var d in DriveInfo.GetDrives()) if (d.DriveType == DriveType.Fixed) cand.Add(Path.Combine(d.Name, "Planer-map")); } catch { }
            foreach (var c in cand)
                if (File.Exists(Path.Combine(c, "files.txt")) && Directory.Exists(Path.Combine(c, "update"))) return c;
            return null;
        }

        public static readonly string[] CrosshairNames = { "Белый", "Зелёный", "Красный", "Жёлтый" };
        public static readonly uint[] CrosshairColors = { 0xE6FFFFFF, 0xE650E650, 0xE63C3CFF, 0xE600E6FF }; // ABGR

        public static uint Crosshair => CrosshairColors[Math.Max(0, Math.Min(CrosshairColors.Length - 1, CrosshairColor))];

        public static event Action Changed;

        static Prefs() { Load(); }

        public static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WaveCaptPlanner2", "prefs.json");

        private static IEnumerable<FieldInfo> Fields()
        {
            foreach (var f in typeof(Prefs).GetFields(BindingFlags.Public | BindingFlags.Static))
                if (!f.IsInitOnly && (f.FieldType == typeof(int) || f.FieldType == typeof(bool))) yield return f;
        }

        public static void Set(string name, object value)
        {
            var f = typeof(Prefs).GetField(name, BindingFlags.Public | BindingFlags.Static);
            if (f == null || f.IsInitOnly) return;
            f.SetValue(null, value);
            Changed?.Invoke();
            // запись в файл — через полсекунды после последнего изменения (пока тянут ползунок, диск не дёргаем)
            lock (saveLock)
            {
                if (saveTimer == null) saveTimer = new System.Threading.Timer(_ => Save(), null, 500, System.Threading.Timeout.Infinite);
                else saveTimer.Change(500, System.Threading.Timeout.Infinite);
            }
        }
        private static readonly object saveLock = new object();
        private static System.Threading.Timer saveTimer;

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var text = File.ReadAllText(FilePath, Encoding.UTF8);
                foreach (Match m in Regex.Matches(text, "\"(\\w+)\"\\s*:\\s*(true|false|-?\\d+)"))
                {
                    var f = typeof(Prefs).GetField(m.Groups[1].Value, BindingFlags.Public | BindingFlags.Static);
                    if (f == null || f.IsInitOnly) continue;
                    string v = m.Groups[2].Value;
                    if (f.FieldType == typeof(bool) && (v == "true" || v == "false")) f.SetValue(null, v == "true");
                    else if (f.FieldType == typeof(int) && int.TryParse(v, out int n)) f.SetValue(null, n);
                }
            }
            catch { }
        }

        public static void Save()
        {
            lock (saveLock)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var parts = new List<string>();
                foreach (var f in Fields())
                {
                    var v = f.GetValue(null);
                    parts.Add($"  \"{f.Name}\": {(v is bool b ? (b ? "true" : "false") : v.ToString())}");
                }
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, "{\r\n" + string.Join(",\r\n", parts) + "\r\n}\r\n", new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch { }
        }
    }

    /// <summary>Переключатели графики CodeWalker для вкладки «Графика»: WorldForm подставляет свои галочки.</summary>
    public static class GraphicsHooks
    {
        public struct Item { public string Title; public Func<bool> Get; public Action<bool> Set; }
        public static readonly List<Item> Items = new List<Item>();
        public static Func<int> GetFov;     // градусы
        public static Action<int> SetFov;
        public static Func<int> GetDetail;  // дальность прорисовки 0..20
        public static Action<int> SetDetail;
    }
}
