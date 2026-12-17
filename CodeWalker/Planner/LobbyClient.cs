using System;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CodeWalker.Planner
{
    // Сообщение лобби (и приём, и отправка) — DataContractJsonSerializer сам экранирует строки.
    [DataContract]
    public class LobbyMsg
    {
        [DataMember(Name = "type")] public string type;
        [DataMember(Name = "data", EmitDefaultValue = false)] public string data;
        [DataMember(Name = "users", EmitDefaultValue = false)] public string[] users;
        [DataMember(Name = "message", EmitDefaultValue = false)] public string message;
    }

    /// <summary>Клиент лобби совместного редактирования: WebSocket к серверу otus-lobby.
    /// Шлёт свой план, получает чужой план и список участников. События приходят в поток UI.</summary>
    public class LobbyClient
    {
        private const string Base = "wss://158-180-46-189.sslip.io/lobby/ws";
        private ClientWebSocket ws;
        private CancellationTokenSource cts;
        private readonly SynchronizationContext ui;

        public string Code { get; private set; }
        public bool Connected { get; private set; }

        public event Action<string> PlanReceived;   // чужой план (строка json)
        public event Action<string[]> Presence;     // имена участников в лобби
        public event Action<string> Status;         // текст статуса для панели

        public LobbyClient() { ui = SynchronizationContext.Current; }

        private void Post(Action a)
        {
            if (ui != null) ui.Post(_ => { try { a(); } catch { } }, null);
            else a();
        }

        private static readonly DataContractJsonSerializer Ser = new DataContractJsonSerializer(typeof(LobbyMsg));

        public async void Connect(string code, string name)
        {
            Close();
            Code = code;
            cts = new CancellationTokenSource();
            ws = new ClientWebSocket();
            try
            {
                var url = Base + "?code=" + Uri.EscapeDataString(code) + "&name=" + Uri.EscapeDataString(name ?? "Гость");
                await ws.ConnectAsync(new Uri(url), cts.Token);
                Connected = true;
                Post(() => Status?.Invoke("Лобби " + code + " — подключено"));
                _ = ReceiveLoop();
            }
            catch (Exception e)
            {
                Post(() => Status?.Invoke("Не удалось подключиться к лобби: " + e.Message));
                Close();
            }
        }

        private async Task ReceiveLoop()
        {
            var buf = new byte[16384];
            var acc = new MemoryStream();
            try
            {
                while (ws != null && ws.State == WebSocketState.Open)
                {
                    acc.SetLength(0);
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token);
                        if (r.MessageType == WebSocketMessageType.Close) { Close(); break; }
                        acc.Write(buf, 0, r.Count);
                    } while (!r.EndOfMessage);
                    if (acc.Length == 0) continue;
                    Handle(acc.ToArray());
                }
            }
            catch { }
            Connected = false;
            Post(() => Status?.Invoke("Лобби: соединение закрыто"));
        }

        private void Handle(byte[] bytes)
        {
            LobbyMsg m;
            try { using (var ms = new MemoryStream(bytes)) m = (LobbyMsg)Ser.ReadObject(ms); }
            catch { return; }
            if (m == null || m.type == null) return;
            switch (m.type)
            {
                case "plan":
                    if (m.data != null) Post(() => PlanReceived?.Invoke(m.data));
                    break;
                case "presence":
                    var u = m.users ?? new string[0];
                    Post(() => Presence?.Invoke(u));
                    break;
                case "error":
                    Post(() => Status?.Invoke("Лобби: " + (m.message ?? "ошибка")));
                    break;
            }
        }

        public async void SendPlan(string planJson)
        {
            var sock = ws;
            if (sock == null || sock.State != WebSocketState.Open) return;
            byte[] bytes;
            try
            {
                using (var ms = new MemoryStream())
                {
                    Ser.WriteObject(ms, new LobbyMsg { type = "plan", data = planJson });
                    bytes = ms.ToArray();
                }
                await sock.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token);
            }
            catch { }
        }

        public void Close()
        {
            Connected = false;
            try { cts?.Cancel(); } catch { }
            try { ws?.Abort(); } catch { }
            try { ws?.Dispose(); } catch { }
            ws = null;
        }
    }
}
