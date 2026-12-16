using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Обновление из релизов GitHub: при запуске тихо смотрит последний релиз; если он новее —
    /// в верхней полосе появляется кнопка «Обновить до …». Нажали — скачивает установщик,
    /// ставит его тихо и Планер открывается заново. Сам, без нажатия, ничего не ставит:
    /// обновление закрывает программу, а стратегия может быть не сохранена.
    /// </summary>
    public static class Updater
    {
        private const string Repo = "funnynewguy001/Planer";
        private const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
        private const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";

        public static Version Current
        {
            get { var v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }
        }
        public static string CurrentText => Current.ToString(3);

        public class Info
        {
            public Version Version;
            public string Url, Name;
            public long Size;
            public string VersionText => Version.ToString(3);
        }

        /// <summary>Верхняя полоса показывает кнопку обновления (подставляет PlannerTopBar).</summary>
        public static Action<Info> Offer;
        /// <summary>Сразу начать обновление (кнопка «Проверить» в настройках → «Да»).</summary>
        public static Action<Info> StartNow;

        [DataContract] private class Release
        {
            [DataMember(Name = "tag_name")] public string Tag;
            [DataMember(Name = "draft")] public bool Draft;
            [DataMember(Name = "prerelease")] public bool Prerelease;
            [DataMember(Name = "assets")] public Asset[] Assets;
        }
        [DataContract] private class Asset
        {
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "browser_download_url")] public string Url;
            [DataMember(Name = "size")] public long Size;
        }

        private static HttpWebRequest Request(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "Planer-updater";
            r.Timeout = 15000;
            r.ReadWriteTimeout = 30000;
            return r;
        }

        /// <summary>Новый релиз или null, если у нас последняя версия. Ошибки сети — исключением.</summary>
        public static Info Check()
        {
            var req = Request(Api);
            req.Accept = "application/vnd.github+json";
            Release rel;
            using (var resp = req.GetResponse())
            using (var s = resp.GetResponseStream())
                rel = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(s);
            if (rel == null || rel.Draft || rel.Prerelease || string.IsNullOrEmpty(rel.Tag)) return null;
            if (!Version.TryParse(rel.Tag.TrimStart('v', 'V'), out var v)) return null;
            v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            if (v <= Current) return null;
            foreach (var a in rel.Assets ?? new Asset[0])
            {
                if (a?.Name == null || a.Url == null) continue;
                if (!a.Name.StartsWith("Planer-Setup", StringComparison.OrdinalIgnoreCase) || !a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (!a.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) continue; // только из релизов своего репозитория
                return new Info { Version = v, Url = a.Url, Name = a.Name, Size = a.Size };
            }
            return null;
        }

        /// <summary>Тихая проверка при запуске: если есть новая версия — показать кнопку.</summary>
        public static void CheckInBackground()
        {
            if (!Prefs.CheckUpdates) return;
            Task.Run(async () =>
            {
                await Task.Delay(4000); // карта сначала загружается
                Info info = null;
                try { info = Check(); } catch { } // нет сети — молча
                if (info != null) Offer?.Invoke(info);
            });
        }

        /// <summary>Скачивает установщик во временную папку; progress — проценты.</summary>
        public static string Download(Info info, Action<int> progress)
        {
            var dir = Path.Combine(Path.GetTempPath(), "Planer-update");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "Planer-Setup-" + info.VersionText + ".exe");
            var part = path + ".part";
            using (var resp = Request(info.Url).GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(part))
            {
                var buf = new byte[81920];
                long done = 0; int n, last = -1;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    dst.Write(buf, 0, n);
                    done += n;
                    int pct = info.Size > 0 ? (int)(done * 100 / info.Size) : 0;
                    if (pct != last) { last = pct; progress?.Invoke(pct); }
                }
                if (info.Size > 0 && done != info.Size) throw new IOException("Установщик скачался не полностью.");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
            return path;
        }

        /// <summary>Запускает тихую установку (после неё Планер откроется сам) и закрывает программу.</summary>
        public static void InstallAndExit(string setup)
        {
            Process.Start(new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART /update=1") { UseShellExecute = true });
            Environment.Exit(0);
        }

        /// <summary>Кнопка «Проверить обновления» в настройках.</summary>
        public static void CheckManually(Control owner)
        {
            Task.Run(() =>
            {
                Info info = null; string err = null;
                try { info = Check(); } catch (Exception ex) { err = ex.Message; }
                owner.BeginInvoke(new Action(() =>
                {
                    if (err != null) { MessageBox.Show(owner, "Не удалось проверить обновления:\n" + err, "Обновление", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                    if (info == null) { MessageBox.Show(owner, "У вас последняя версия — " + CurrentText + ".", "Обновление", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                    Offer?.Invoke(info);
                    if (MessageBox.Show(owner, "Вышла версия " + info.VersionText + " (у вас " + CurrentText + ").\nОбновить сейчас? Планер закроется и откроется уже новым.", "Обновление", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        StartNow?.Invoke(info);
                }));
            });
        }
    }
}
