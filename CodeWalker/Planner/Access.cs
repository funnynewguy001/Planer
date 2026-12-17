using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Вход в Планер только по ключу создателя (как в Otus): программа показывает код компьютера,
    /// человек отправляет его боту @CassHelperbot, создатель жмёт «Месяц / 7 дней / Навсегда», бот присылает ключ.
    /// Ключ работает только на этом ПК.
    /// Ключ = base64url(payload) + "." + base64url(подпись ECDSA P-256, r||s), payload = {"p":"planer","h":код,"e":срок|0,"u":метка}.
    /// </summary>
    public static class Access
    {
        // публичный ключ создателя; приватный — только у бота на сервере и в папке «Планер-ключи» создателя
        private const string PubX = "sF+i4JsEhXbBDlxnrHnOMhF1p7T6tiR3pGdr3jOkzfU=";
        private const string PubY = "ZAdHTgOA/xxGW94hUdTEmA8GejD7q3ecdoAieYtZ5Rg=";
        public const string Bot = "CassHelperbot";

        // админка Otus (вкладка «Планер»): кто пользуется, закрыть доступ
        private const string ReportUrl = "https://damp-meadow-2f13.melnik29001.workers.dev/planer/report";
        public static string Label = "";
        public const string SubscribeUrl = "https://boosty.to/planerpro";   // оплата подписки и пробный период

        public static string LicensePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Planer", "license.key");

        /// <summary>Код компьютера XXXX-XXXX-XXXX-XXXX (тот же, что показывает Otus).</summary>
        public static string ComputerCode()
        {
            string raw = null;
            try
            {
                using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hk.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                    raw = k?.GetValue("MachineGuid") as string;
            }
            catch { }
            if (string.IsNullOrEmpty(raw)) raw = Environment.MachineName;
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                var hex = BitConverter.ToString(h).Replace("-", "").ToUpperInvariant();
                return hex.Substring(0, 4) + "-" + hex.Substring(4, 4) + "-" + hex.Substring(8, 4) + "-" + hex.Substring(12, 4);
            }
        }

        private static byte[] UnB64u(string s)
        {
            s = s.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
        }

        private static string Field(string json, string name)
        {
            // payload маленький и подписан нами — хватает простого разбора
            var tag = "\"" + name + "\":";
            int i = json.IndexOf(tag, StringComparison.Ordinal);
            if (i < 0) return null;
            i += tag.Length;
            while (i < json.Length && json[i] == ' ') i++;
            if (i < json.Length && json[i] == '"')
            {
                int j = json.IndexOf('"', i + 1);
                return j < 0 ? null : json.Substring(i + 1, j - i - 1);
            }
            int e = i;
            while (e < json.Length && (char.IsDigit(json[e]) || json[e] == '-')) e++;
            return json.Substring(i, e - i);
        }

        /// <summary>Проверка ключа. true — message = метка; false — message = почему нет.</summary>
        public static bool Verify(string key, out string message)
        {
            message = "Ключ неверный или повреждён.";
            try
            {
                key = (key ?? "").Trim();
                var parts = key.Split('.');
                if (parts.Length != 2) return false;
                var payload = UnB64u(parts[0]);
                var sig = UnB64u(parts[1]);
                var prm = new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = Convert.FromBase64String(PubX), Y = Convert.FromBase64String(PubY) }
                };
                using (var ec = ECDsa.Create(prm))
                    if (!ec.VerifyData(payload, sig, HashAlgorithmName.SHA256)) return false;
                var json = Encoding.UTF8.GetString(payload);
                if (Field(json, "p") != "planer") return false;
                if (Field(json, "h") != ComputerCode()) { message = "Этот ключ выдан для другого компьютера."; return false; }
                long.TryParse(Field(json, "e") ?? "0", out var exp);
                if (exp > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) { message = "Срок ключа закончился. Попроси новый в боте."; return false; }
                message = Field(json, "u") ?? "";
                return true;
            }
            catch { return false; }
        }

        /// <summary>Вызывается при запуске (Program.Main). false — ключа нет, программа закрывается.</summary>
        public static bool EnsureAccess()
        {
            string saved = null;
            try { if (File.Exists(LicensePath)) saved = File.ReadAllText(LicensePath); } catch { }
            string why = null;
            if (!string.IsNullOrEmpty(saved))
            {
                if (Verify(saved, out var m)) { Label = m; return true; }
                why = m;
            }
            using (var f = new AccessForm(why))
                return f.ShowDialog() == DialogResult.OK;
        }

        /// <summary>Отметка «запустил» для админки; закрыт доступ — показать причину и выйти. Без сети — ничего.</summary>
        public static void ReportInBackground()
        {
            var code = ComputerCode();
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            var body = "{\"code\":\"" + code + "\",\"version\":\"" + ver.Major + "." + ver.Minor + "." + ver.Build +
                       "\",\"label\":\"" + (Label ?? "").Replace("\\", "").Replace("\"", "") + "\"}";
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                    var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(ReportUrl);
                    req.Method = "POST"; req.ContentType = "application/json"; req.Timeout = 8000;
                    var bytes = Encoding.UTF8.GetBytes(body);
                    using (var st = req.GetRequestStream()) st.Write(bytes, 0, bytes.Length);
                    string resp;
                    using (var r = req.GetResponse())
                    using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) resp = sr.ReadToEnd();
                    if (resp.Contains("\"blocked\":true"))
                    {
                        var msg = Field(resp, "message");
                        MessageBox.Show("Доступ к Планеру закрыт создателем." + (string.IsNullOrEmpty(msg) ? "" : "\n\nПричина: " + System.Text.RegularExpressions.Regex.Unescape(msg)),
                            "Планер", MessageBoxButtons.OK, MessageBoxIcon.Stop);
                        Environment.Exit(0);
                    }
                }
                catch { }
            });
        }

        internal static bool Save(string key)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LicensePath));
                File.WriteAllText(LicensePath, key.Trim());
                return true;
            }
            catch { return false; }
        }
    }

    internal class AccessForm : Form
    {
        public AccessForm(string why)
        {
            Text = "Планер — вход";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 20, 24);
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 10f);
            ClientSize = new Size(460, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var code = Access.ComputerCode();
            var info = new Label
            {
                Left = 20, Top = 16, Width = 420, Height = 48,
                Text = "Планер открывается только по ключу. Нажми «Получить ключ» — откроется бот в Telegram, " +
                       "после подтверждения создателя ключ придёт туда."
            };
            var codeBox = new TextBox
            {
                Left = 20, Top = 72, Width = 300, ReadOnly = true, Text = code,
                Font = new Font("Consolas", 14f, FontStyle.Bold), BackColor = Color.FromArgb(32, 35, 42), ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            var copy = Btn("Копировать", 330, 72, 110);
            copy.Click += (s, e) => { try { Clipboard.SetText(code); copy.Text = "Скопировано"; } catch { } };
            var get = Btn("Получить ключ в Telegram", 20, 112, 420);
            get.BackColor = Color.FromArgb(38, 132, 200);
            get.Click += (s, e) =>
            {
                try { Process.Start("https://t.me/" + Access.Bot + "?start=pl_" + code.Replace("-", "")); } catch { }
            };
            var link = new LinkLabel
            {
                Left = 20, Top = 148, Width = 420, Height = 22, Text = "Ключи выдаёт бот: t.me/" + Access.Bot,
                LinkColor = Color.FromArgb(110, 180, 255), ActiveLinkColor = Color.White
            };
            link.LinkArea = new LinkArea(17, link.Text.Length - 17);
            link.LinkClicked += (s, e) => { try { Process.Start("https://t.me/" + Access.Bot + "?start=pl_" + code.Replace("-", "")); } catch { } };
            var keyLabel = new Label { Left = 20, Top = 176, Width = 420, Height = 22, Text = "Ключ из бота:" };
            var keyBox = new TextBox
            {
                Left = 20, Top = 200, Width = 420, Height = 54, Multiline = true,
                BackColor = Color.FromArgb(32, 35, 42), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle
            };
            var status = new Label { Left = 20, Top = 262, Width = 420, Height = 40, ForeColor = Color.FromArgb(255, 120, 120), Text = why ?? "" };
            var ok = Btn("Войти", 230, 312, 100);
            var cancel = Btn("Выход", 340, 312, 100);
            var sub = Btn("Оформить подписку", 20, 312, 190);
            sub.BackColor = Color.FromArgb(241, 95, 44);
            sub.Click += (s, e) => { try { Process.Start(Access.SubscribeUrl); } catch { } };
            ok.BackColor = Color.FromArgb(47, 111, 235);
            ok.Click += (s, e) =>
            {
                if (Access.Verify(keyBox.Text, out var msg))
                {
                    Access.Label = msg;
                    Access.Save(keyBox.Text);
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else status.Text = msg;
            };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            AcceptButton = ok; CancelButton = cancel;
            Controls.AddRange(new Control[] { info, codeBox, copy, get, link, keyLabel, keyBox, status, sub, ok, cancel });
        }

        private static Button Btn(string text, int x, int y, int w)
        {
            var b = new Button
            {
                Text = text, Left = x, Top = y, Width = w, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(40, 44, 52), ForeColor = Color.White
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }
    }
}
