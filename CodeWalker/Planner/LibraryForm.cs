using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CodeWalker.Planner
{
    /// <summary>Сторона стратегии: хранится в файле строкой, показывается по-русски.</summary>
    public static class PlanSide
    {
        public const string Attack = "attack", Defense = "defense";
        public static readonly string[] Keys = { Attack, Defense, "" };
        public static readonly string[] Titles = { "Атака", "Защита", "Не указана" };
        public static int Index(string side) { int i = Array.IndexOf(Keys, side ?? ""); return i < 0 ? 2 : i; }
        public static string Title(string side) => Titles[Index(side)];
    }

    /// <summary>
    /// Библиотека стратегий: карточки всех файлов из папки, поиск, фильтр по стороне,
    /// открыть, карточка, копия, удалить (в корзину), показать в папке, импорт.
    /// </summary>
    public class LibraryForm : Form
    {
        private class Entry
        {
            public string Path, Name, Side, Note, Error;
            public int Stages, Players, Cars;
            public DateTime Modified;
        }

        private readonly string folder;
        private readonly List<Entry> all = new List<Entry>();
        private readonly List<Entry> shown = new List<Entry>();
        private readonly TextBox search;
        private readonly Segmented filter;
        private readonly ListBox list;
        private readonly Label empty;
        private readonly FlatButton openBtn, cardBtn, copyBtn, delBtn;

        /// <summary>Файл, который выбрали «Открыть»; null — ничего не открывать.</summary>
        public string ChosenPath { get; private set; }

        public LibraryForm(string folder)
        {
            this.folder = folder;
            Text = "Библиотека стратегий";
            Width = 760; Height = 600; MinimumSize = new Size(560, 400);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Bg; ForeColor = Theme.Fg; Font = Theme.Body;
            KeyPreview = true;

            var top = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Theme.Bg, Padding = new Padding(16, 12, 16, 8) };
            var title = new Label { Text = "Библиотека", Font = Theme.Title, ForeColor = Theme.Fg, AutoSize = true, Left = 16, Top = 12 };
            search = new TextBox { Left = 16, Top = 48, Width = 300, BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle };
            SetCue(search, "Поиск по названию и описанию");
            filter = new Segmented { Left = 330, Top = 44, Width = 360, Items = new[] { "Все", "Атака", "Защита", "Не указана" } };
            filter.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            top.Controls.AddRange(new Control[] { title, search, filter });

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Bg };
            openBtn = new FlatButton { Text = "Открыть", Primary = true, Width = 110, Top = 12 };
            cardBtn = new FlatButton { Text = "Карточка", Width = 100, Top = 12 };
            copyBtn = new FlatButton { Text = "Копия", Width = 84, Top = 12 };
            delBtn = new FlatButton { Text = "Удалить", Width = 90, Top = 12 };
            var folderBtn = new FlatButton { Text = "В папке", Width = 90, Top = 12, Left = 16 };
            var importBtn = new FlatButton { Text = "Импорт…", Width = 96, Top = 12, Left = 114 };
            bottom.Controls.AddRange(new Control[] { folderBtn, importBtn, delBtn, copyBtn, cardBtn, openBtn });
            bottom.Resize += (s, e) =>
            {
                openBtn.Left = bottom.Width - openBtn.Width - 16;
                cardBtn.Left = openBtn.Left - cardBtn.Width - 8;
                copyBtn.Left = cardBtn.Left - copyBtn.Width - 8;
                delBtn.Left = copyBtn.Left - delBtn.Width - 8;
            };

            list = new ListBox
            {
                Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 70,
                BackColor = Theme.Bg, ForeColor = Theme.Fg, BorderStyle = BorderStyle.None, IntegralHeight = false,
            };
            list.DrawItem += DrawItem;
            list.DoubleClick += (s, e) => Open();
            list.SelectedIndexChanged += (s, e) => UpdateButtons();
            empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Dim, Visible = false };
            var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 16, 0), BackColor = Theme.Bg };
            middle.Controls.Add(list);
            middle.Controls.Add(empty);

            Controls.Add(middle);
            Controls.Add(bottom);
            Controls.Add(top);

            search.TextChanged += (s, e) => ApplyFilter();
            filter.SelectedChanged += i => ApplyFilter();
            openBtn.Click += (s, e) => Open();
            cardBtn.Click += (s, e) => EditCard();
            copyBtn.Click += (s, e) => Copy();
            delBtn.Click += (s, e) => Delete();
            folderBtn.Click += (s, e) => ShowInFolder();
            importBtn.Click += (s, e) => Import();
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
                else if (e.KeyCode == Keys.Enter && list.Focused) { Open(); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete && list.Focused) { Delete(); e.Handled = true; }
            };

            Reload();
        }

        // ------------------------------------------------------------------ data

        private void Reload(string select = null)
        {
            all.Clear();
            Directory.CreateDirectory(folder);
            foreach (var f in Directory.GetFiles(folder, "*" + Plan.FileExtension))
            {
                var en = new Entry { Path = f, Modified = File.GetLastWriteTime(f), Name = System.IO.Path.GetFileNameWithoutExtension(f), Side = "", Note = "" };
                try
                {
                    var p = Plan.Load(f);
                    if (!string.IsNullOrWhiteSpace(p.Name)) en.Name = p.Name; en.Side = p.Side ?? ""; en.Note = p.Note ?? ""; en.Stages = p.Stages.Count;
                    foreach (var el in p.Stages[0].Elements)
                    {
                        if (el.Kind == PlanElementKind.Player) en.Players++;
                        else if (el.Kind == PlanElementKind.Car) en.Cars++;
                    }
                }
                catch (Exception ex) { en.Error = ex.Message; }
                all.Add(en);
            }
            all.Sort((a, b) => b.Modified.CompareTo(a.Modified)); // свежие сверху
            ApplyFilter(select);
        }

        private void ApplyFilter(string select = null)
        {
            string keep = select ?? (list.SelectedItem as Entry)?.Path;
            string q = search.Text.Trim();
            shown.Clear();
            foreach (var e in all)
            {
                if (filter.SelectedIndex > 0 && PlanSide.Index(e.Side) != filter.SelectedIndex - 1) continue;
                if (q.Length > 0 && e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                    && e.Note.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown.Add(e);
            }
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var e in shown) list.Items.Add(e);
            list.EndUpdate();
            int idx = shown.FindIndex(e => string.Equals(e.Path, keep, StringComparison.OrdinalIgnoreCase));
            if (idx < 0 && shown.Count > 0) idx = 0;
            if (idx >= 0) list.SelectedIndex = idx;
            empty.Visible = shown.Count == 0;
            list.Visible = shown.Count > 0;
            empty.Text = all.Count == 0
                ? "Здесь пока пусто.\nСохраните стратегию кнопкой «Сохранить» — она появится в библиотеке."
                : "Ничего не найдено.";
            UpdateButtons();
        }

        private Entry Current => list.SelectedItem as Entry;

        private void UpdateButtons()
        {
            bool has = Current != null;
            openBtn.Enabled = cardBtn.Enabled = copyBtn.Enabled = has && Current.Error == null;
            delBtn.Enabled = has;
        }

        // ------------------------------------------------------------------ drawing

        private void DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            var en = (Entry)list.Items[e.Index];
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, e.Bounds);
            var r = new RectangleF(e.Bounds.X, e.Bounds.Y + 3, e.Bounds.Width - 1, e.Bounds.Height - 7);
            using (var p = Theme.Round(r, 8)) using (var b = new SolidBrush(sel ? Theme.Hover : Theme.Raised)) g.FillPath(b, p);

            // цветная полоска стороны
            int si = PlanSide.Index(en.Side);
            var sideCol = si == 0 ? Color.FromArgb(232, 84, 84) : si == 1 ? Color.FromArgb(64, 132, 246) : Theme.Faint;
            using (var b = new SolidBrush(sideCol)) g.FillRectangle(b, r.X + 8, r.Y + 12, 4, r.Height - 24);

            int x = (int)r.X + 22, w = (int)r.Width - 30;
            TextRenderer.DrawText(g, en.Name, Theme.Label, new Rectangle(x, (int)r.Y + 8, w - 150, 20), Theme.Fg, TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
            TextRenderer.DrawText(g, en.Modified.ToString("dd.MM.yyyy HH:mm"), Theme.Small, new Rectangle(x + w - 150, (int)r.Y + 9, 150, 18), Theme.Dim, TextFormatFlags.Right);
            string meta = en.Error != null
                ? "Файл не читается: " + en.Error
                : $"{PlanSide.Title(en.Side)}  ·  {en.Stages} {Plural(en.Stages, "этап", "этапа", "этапов")}  ·  {en.Players} {Plural(en.Players, "метка", "метки", "меток")}  ·  {en.Cars} {Plural(en.Cars, "машина", "машины", "машин")}";
            TextRenderer.DrawText(g, meta, Theme.Small, new Rectangle(x, (int)r.Y + 29, w, 18), en.Error != null ? Color.FromArgb(232, 120, 120) : Theme.Dim, TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
            if (!string.IsNullOrWhiteSpace(en.Note))
                TextRenderer.DrawText(g, en.Note.Replace("\r", " ").Replace("\n", " "), Theme.Small, new Rectangle(x, (int)r.Y + 45, w, 16), Theme.Faint, TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
        }

        private static string Plural(int n, string one, string few, string many)
        {
            int m10 = n % 10, m100 = n % 100;
            if (m10 == 1 && m100 != 11) return one;
            if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return few;
            return many;
        }

        // ------------------------------------------------------------------ actions

        private void Open()
        {
            var en = Current;
            if (en == null || en.Error != null) return;
            ChosenPath = en.Path;
            DialogResult = DialogResult.OK;
            Close();
        }

        /// <summary>Файлы, у которых здесь поменяли карточку (если среди них открытый — его надо перечитать).</summary>
        public readonly HashSet<string> Edited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void EditCard()
        {
            var en = Current;
            if (en == null || en.Error != null) return;
            try
            {
                var p = Plan.Load(en.Path);
                if (!StrategyCardForm.Edit(this, p)) return;
                p.Save(en.Path);
                Edited.Add(en.Path);
                Reload(en.Path);
            }
            catch (Exception ex) { Fail("Не удалось изменить карточку", ex); }
        }

        private void Copy()
        {
            var en = Current;
            if (en == null || en.Error != null) return;
            try
            {
                var p = Plan.Load(en.Path);
                p.Name = p.Name + " (копия)";
                string path = UniquePath(p.Name);
                p.Save(path);
                Reload(path);
            }
            catch (Exception ex) { Fail("Не удалось сделать копию", ex); }
        }

        private void Delete()
        {
            var en = Current;
            if (en == null) return;
            if (MessageBox.Show(this, $"Удалить «{en.Name}»?\nФайл попадёт в Корзину, оттуда его можно вернуть.", "Удалить стратегию",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                if (!ToRecycleBin(en.Path)) throw new IOException("Корзина недоступна.");
                Reload();
            }
            catch (Exception ex) { Fail("Не удалось удалить", ex); }
        }

        private void ShowInFolder()
        {
            var en = Current;
            try
            {
                if (en != null) Process.Start("explorer.exe", "/select,\"" + en.Path + "\"");
                else Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex) { Fail("Не удалось открыть папку", ex); }
        }

        private void Import()
        {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "Импорт стратегий", Filter = "Стратегии (*" + Plan.FileExtension + ")|*" + Plan.FileExtension })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string last = null; var bad = new List<string>();
                foreach (var f in d.FileNames)
                {
                    try
                    {
                        var p = Plan.Load(f); // проверяем, что файл читается, и сохраняем в библиотеку своей копией
                        last = UniquePath(p.Name);
                        p.Save(last);
                    }
                    catch (Exception ex) { bad.Add(System.IO.Path.GetFileName(f) + ": " + ex.Message); }
                }
                Reload(last);
                if (bad.Count > 0)
                    MessageBox.Show(this, "Не получилось импортировать:\n" + string.Join("\n", bad), "Импорт", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private string UniquePath(string name)
        {
            foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            if (string.IsNullOrWhiteSpace(name)) name = "Стратегия";
            string path = System.IO.Path.Combine(folder, name.Trim() + Plan.FileExtension);
            for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(folder, $"{name.Trim()} {i}{Plan.FileExtension}");
            return path;
        }

        private void Fail(string what, Exception ex) =>
            MessageBox.Show(this, what + ":\n" + ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);

        // ------------------------------------------------------------------ win32

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        private const uint FO_DELETE = 3;
        private const ushort FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMATION = 0x10, FOF_SILENT = 0x4, FOF_NOERRORUI = 0x400;

        private static bool ToRecycleBin(string path)
        {
            var op = new SHFILEOPSTRUCT { wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        private static void SetCue(TextBox tb, string text) =>
            tb.HandleCreated += (s, e) => SendMessage(tb.Handle, 0x1501 /* EM_SETCUEBANNER */, (IntPtr)1, text);
    }

    /// <summary>Карточка стратегии: название, сторона, описание.</summary>
    public static class StrategyCardForm
    {
        public static bool Edit(IWin32Window owner, Plan plan)
        {
            using (var f = new Form { Text = "Карточка стратегии", Width = 460, Height = 380, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, BackColor = Theme.Bg, ForeColor = Theme.Fg, Font = Theme.Body })
            {
                Label L(string t, int y) => new Label { Text = t, Left = 16, Top = y, AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Label };
                var name = new TextBox { Left = 16, Top = 36, Width = 412, Text = plan.Name, BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle };
                var side = new Segmented { Left = 16, Top = 94, Width = 412, Items = PlanSide.Titles, SelectedIndex = PlanSide.Index(plan.Side) };
                var note = new TextBox { Left = 16, Top = 156, Width = 412, Height = 120, Multiline = true, ScrollBars = ScrollBars.Vertical, Text = plan.Note ?? "", BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle };
                var ok = new Button { Text = "Готово", Left = 246, Top = 294, Width = 86, Height = 30, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Color.White };
                var cancel = new Button { Text = "Отмена", Left = 342, Top = 294, Width = 86, Height = 30, DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, BackColor = Theme.Raised, ForeColor = Theme.Fg };
                ok.FlatAppearance.BorderSize = 0; cancel.FlatAppearance.BorderSize = 0;
                f.Controls.AddRange(new Control[] { L("Название", 14), name, L("Сторона", 72), side, L("Описание", 134), note, ok, cancel });
                f.AcceptButton = null; f.CancelButton = cancel; // Enter в описании — новая строка
                if (f.ShowDialog(owner) != DialogResult.OK) return false;
                if (!string.IsNullOrWhiteSpace(name.Text)) plan.Name = name.Text.Trim();
                plan.Side = PlanSide.Keys[side.SelectedIndex];
                plan.Note = note.Text.Trim();
                return true;
            }
        }
    }
}
