using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using SharpDX;

namespace CodeWalker.Planner
{
    public enum PlanTool
    {
        Camera = 1,
        Arrow = 2,
        Pencil = 3,
        Player = 4,
        Number = 5,
        Circle = 6,
        Eraser = 7,
        Car = 8,
        EventCircle = 9,
        ZoneDraw = 10,      // hidden zone editor
        Enemy = 11,         // противник
    }

    public enum PlanElementKind
    {
        Player,
        Arrow,
        Line,
        Number,
        Circle,
        Car,
        Enemy,      // противник (красный)
    }

    [DataContract]
    public struct PlanPoint
    {
        [DataMember(Name = "x")] public float X;
        [DataMember(Name = "y")] public float Y;
        [DataMember(Name = "z")] public float Z;
        // Взгляд персонажа на этой точке (радианы). 0 — нет: идёт лицом по движению.
        [DataMember(Name = "f", EmitDefaultValue = false)] public float Yaw;

        public PlanPoint(Vector3 v) { X = v.X; Y = v.Y; Z = v.Z; Yaw = 0f; }
        public Vector3 ToVector3() => new Vector3(X, Y, Z);
    }

    /// <summary>One thing drawn on the map. Which fields matter depends on Kind.</summary>
    [DataContract]
    public class PlanElement
    {
        [DataMember(Name = "kind")] public PlanElementKind Kind;
        /// <summary>Один и тот же игрок/машина во всех этапах имеет один Id — по нему идёт проигрывание.</summary>
        [DataMember(Name = "id")] public int Id;
        [DataMember(Name = "color")] public uint Color = 0xFFFF7A1E; // ABGR
        [DataMember(Name = "points")] public List<PlanPoint> Points = new List<PlanPoint>();

        // Player
        [DataMember(Name = "yaw")] public float Yaw;            // radians, 0 = +Y (north), counter-clockwise
        [DataMember(Name = "sector")] public bool ShowSector = true;
        [DataMember(Name = "sectorAngle")] public float SectorAngle = 10f; // degrees, full width
        [DataMember(Name = "sectorRange")] public float SectorRange = 120f; // metres
        [DataMember(Name = "car")] public int CarId;   // в какой машине сидит (Id машины), 0 — на земле
        [DataMember(Name = "seat")] public int Seat;   // 0 водитель, 1 рядом, 2–3 сзади
        [DataMember(Name = "target", EmitDefaultValue = false)] public int TargetId; // Id противника, которого игрок убивает в конце маршрута

        // Car: путь точками (без самой машины — путь начинается от неё)
        [DataMember(Name = "path")] public List<PlanPoint> Path = new List<PlanPoint>();

        // Line / arrow / circle
        [DataMember(Name = "width")] public float Width = 3f;
        [DataMember(Name = "radius")] public float Radius;

        // Number
        [DataMember(Name = "number")] public int Number;
        [DataMember(Name = "size")] public float Size = 32f;

        // Ник участника (над головой метки игрока/противника); пусто — не показывается
        [DataMember(Name = "nick", EmitDefaultValue = false)] public string Nick;

        // Скорость машины по маршруту, км/ч. 0 — авто (как раньше, в 1,8 раза быстрее людей).
        [DataMember(Name = "speed", EmitDefaultValue = false)] public float Speed;

        // Наклон взгляда (сектора/линии стрельбы) вверх(+)/вниз(-), радианы. 0 — горизонтально.
        [DataMember(Name = "pitch", EmitDefaultValue = false)] public float Pitch;

        public Vector3 Anchor => Points.Count > 0 ? Points[0].ToVector3() : Vector3.Zero;

        public PlanElement Clone()
        {
            var c = (PlanElement)MemberwiseClone();
            c.Points = new List<PlanPoint>(Points);
            c.Path = new List<PlanPoint>(Path ?? new List<PlanPoint>());
            return c;
        }

        private static readonly System.Reflection.FieldInfo[] AllFields =
            typeof(PlanElement).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        /// <summary>Переписать в этот объект все поля из a (списки — копиями). Сам объект остаётся тем же.</summary>
        internal void CopyFrom(PlanElement a)
        {
            foreach (var f in AllFields) f.SetValue(this, f.GetValue(a));
            Points = new List<PlanPoint>(a.Points);
            Path = new List<PlanPoint>(a.Path ?? new List<PlanPoint>());
        }
    }

    [DataContract]
    public class PlanStage
    {
        [DataMember(Name = "name")] public string Name = "Подготовка";
        [DataMember(Name = "elements")] public List<PlanElement> Elements = new List<PlanElement>();

        public PlanStage Clone()
        {
            var s = new PlanStage { Name = Name };
            foreach (var e in Elements) s.Elements.Add(e.Clone());
            return s;
        }
    }

    [DataContract]
    public class Plan
    {
        public const int CurrentFormat = 1;
        public const string FileExtension = ".plan";

        [DataMember(Name = "format")] public int Format = CurrentFormat;
        [DataMember(Name = "name")] public string Name = "Новая стратегия";
        [DataMember(Name = "side")] public string Side = "";
        [DataMember(Name = "note")] public string Note = "";
        [DataMember(Name = "camera")] public PlanPoint? CameraPosition;
        [DataMember(Name = "stages")] public List<PlanStage> Stages = new List<PlanStage>();
        [DataMember(Name = "nextId")] public int NextId;

        public Plan()
        {
            Stages.Add(new PlanStage());
        }

        public Plan Clone()
        {
            var p = (Plan)MemberwiseClone();
            p.Stages = new List<PlanStage>();
            foreach (var s in Stages) p.Stages.Add(s.Clone());
            return p;
        }

        public void Save(string path)
        {
            var ser = new DataContractJsonSerializer(typeof(Plan));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, this);
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, ms.ToArray());
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
        }

        /// <summary>План в строку JSON (для лобби — передача по сети).</summary>
        public string ToJson()
        {
            var ser = new DataContractJsonSerializer(typeof(Plan));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, this);
                return System.Text.Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        /// <summary>План из строки JSON (из лобби). Чинит пустые списки и Id, как при загрузке файла.</summary>
        public static Plan FromJson(string json)
        {
            var ser = new DataContractJsonSerializer(typeof(Plan));
            using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
            {
                var p = (Plan)ser.ReadObject(ms);
                if (p.Stages == null || p.Stages.Count == 0) p.Stages = new List<PlanStage> { new PlanStage() };
                foreach (var s in p.Stages)
                {
                    if (s.Elements == null) s.Elements = new List<PlanElement>();
                    foreach (var e in s.Elements)
                    {
                        if (e.Points == null) e.Points = new List<PlanPoint>();
                        if (e.Path == null) e.Path = new List<PlanPoint>();
                    }
                }
                PlanController.EnsureIds(p);
                return p;
            }
        }

        public static Plan Load(string path)
        {
            var ser = new DataContractJsonSerializer(typeof(Plan));
            using (var fs = File.OpenRead(path))
            {
                var p = (Plan)ser.ReadObject(fs);
                if (p.Format > CurrentFormat)
                    throw new InvalidDataException("Файл сохранён более новой версией программы.");
                if (p.Stages == null || p.Stages.Count == 0) p.Stages = new List<PlanStage> { new PlanStage() };
                foreach (var s in p.Stages)
                {
                    if (s.Elements == null) s.Elements = new List<PlanElement>();
                    foreach (var e in s.Elements)
                    {
                        if (e.Points == null) e.Points = new List<PlanPoint>();
                        if (e.Path == null) e.Path = new List<PlanPoint>();
                    }
                }
                if (string.IsNullOrEmpty(p.Name)) p.Name = Path.GetFileNameWithoutExtension(path);
                PlanController.EnsureIds(p);
                return p;
            }
        }
    }
}
