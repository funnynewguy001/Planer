using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace CodeWalker.Planner
{
    /// <summary>
    /// On/off switches for everything the planner draws over the map (Настройки → Слои).
    /// Written on the UI thread, read every frame on the render thread; plain bools are enough.
    /// Saved to %APPDATA%\WaveCaptPlanner2\layers.json.
    /// </summary>
    public static class Layers
    {
        // built-in zones (Data\zones.json)
        public static bool CaptZones = true;      // голубые круги капта (ZoneKind.CaptCircle) и контуры зон в режиме «Капт»
        public static bool Mcl = true;            // сетки / зоны МСЛ (контуры Area/Border в режиме «МСЛ»)
        public static bool Vzz = true;            // зоны ВЗЗ (контуры Area/Border в режиме «ВЗЗ»)
        public static bool Forbidden = true;      // запретки
        public static bool Shoot = true;          // прострелы
        public static bool Climb = true;          // залазы (стрелки)
        public static bool Spawns = true;         // спавны машин

        // Gucci Redux decals (ReduxMarks)
        public static bool ReduxMarks = true;

        // plan elements
        public static bool Players = true;
        public static bool Sectors = true;        // сектор стрельбы у игроков
        public static bool Cars = true;
        public static bool Numbers = true;
        public static bool Lines = true;          // стрелки и карандаш
        public static bool Circles = true;        // круги и круг мероприятия

        // text labels drawn by PositionLabels (another module reads this flag)
        public static bool PositionLabels = true;
        public static bool AllegriLabels = true;  // подписи всей карты (карта Allegri)

        /// <summary>Raised on the UI thread after a switch changes.</summary>
        public static event Action Changed;

        public static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WaveCaptPlanner2", "layers.json");

        static Layers()
        {
            Load();
        }

        /// <summary>Should a built-in zone of this kind be drawn in the given mode ("Капт", "МСЛ", "ВЗЗ", "*")?</summary>
        public static bool ShowZone(ZoneKind kind, string mode)
        {
            switch (kind)
            {
                case ZoneKind.CaptCircle: return CaptZones;
                case ZoneKind.Forbidden: return Forbidden;
                case ZoneKind.Shoot: return Shoot;
                case ZoneKind.Climb: return Climb;
                case ZoneKind.Spawn: return Spawns;
                default:
                    if (mode == "МСЛ") return Mcl;
                    if (mode == "ВЗЗ") return Vzz;
                    if (mode == "Капт") return CaptZones;
                    return true;
            }
        }

        /// <summary>Should a plan element of this kind be drawn (and be grabbable / erasable)?</summary>
        public static bool ShowElement(PlanElementKind kind)
        {
            switch (kind)
            {
                case PlanElementKind.Player: return Players;
                case PlanElementKind.Enemy: return Players;
                case PlanElementKind.Car: return Cars;
                case PlanElementKind.Number: return Numbers;
                case PlanElementKind.Arrow:
                case PlanElementKind.Line: return Lines;
                case PlanElementKind.Circle: return Circles;
                default: return true;
            }
        }

        private static FieldInfo[] Fields()
        {
            return Array.FindAll(typeof(Layers).GetFields(BindingFlags.Public | BindingFlags.Static), f => f.FieldType == typeof(bool));
        }

        public static bool Get(string name)
        {
            var f = typeof(Layers).GetField(name, BindingFlags.Public | BindingFlags.Static);
            return f != null && f.FieldType == typeof(bool) && (bool)f.GetValue(null);
        }

        public static void Set(string name, bool value)
        {
            var f = typeof(Layers).GetField(name, BindingFlags.Public | BindingFlags.Static);
            if (f == null || f.FieldType != typeof(bool)) return;
            f.SetValue(null, value);
            Save();
            Changed?.Invoke();
        }

        public static void Load()
        {
            try
            {
                var path = FilePath;
                if (!File.Exists(path)) return;
                var text = File.ReadAllText(path, Encoding.UTF8);
                foreach (Match m in Regex.Matches(text, "\"(\\w+)\"\\s*:\\s*(true|false)"))
                {
                    var f = typeof(Layers).GetField(m.Groups[1].Value, BindingFlags.Public | BindingFlags.Static);
                    if (f != null && f.FieldType == typeof(bool)) f.SetValue(null, m.Groups[2].Value == "true");
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var sb = new StringBuilder("{\r\n");
                var fields = Fields();
                for (int i = 0; i < fields.Length; i++)
                {
                    sb.Append("  \"").Append(fields[i].Name).Append("\": ").Append((bool)fields[i].GetValue(null) ? "true" : "false");
                    sb.Append(i + 1 < fields.Length ? ",\r\n" : "\r\n");
                }
                sb.Append("}\r\n");
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch { }
        }
    }
}
