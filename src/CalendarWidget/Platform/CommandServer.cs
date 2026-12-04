using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace CalendarWidget
{
    // 月曆執行中接收「新增本機行程」指令的管道（命令列的 --add-local-event 會把請求送到這裡）。
    // - 只有目前這個 Windows 使用者連得上（管道的存取權限只給你的帳號）
    // - 一次只處理一個連線，一個請求一行 JSON，收到、處理、回一行 JSON 就斷線
    // - 收到的內容一律重新檢查（跟命令列用同一套規則），不信任傳來的東西
    // - 平常只是一條執行緒在等連線，閒置時不佔 CPU
    internal sealed class CommandServer
    {
        private const int MaxRequestBytes = 8192;
        private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(10);

        private readonly Dispatcher _ui;
        private readonly Func<LocalEventRequest, string> _addLocalEvent;   // 回傳新行程的 id
        private Thread _thread;

        public CommandServer(Dispatcher ui, Func<LocalEventRequest, string> addLocalEvent)
        {
            _ui = ui;
            _addLocalEvent = addLocalEvent;
        }

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "CalendarWidget command pipe" };
            _thread.Start();
        }

        private static NamedPipeServerStream Create()
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            return new NamedPipeServerStream(InstanceNames.Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, MaxRequestBytes, MaxRequestBytes, security);
        }

        private void Loop()
        {
            NamedPipeServerStream pipe = null;
            while (true)
            {
                try
                {
                    if (pipe == null) pipe = Create();
                    pipe.WaitForConnection();
                    Handle(pipe);
                    pipe.Disconnect();
                }
                catch (Exception ex)
                {
                    // 管道壞了（對方中途斷線等）：丟掉重建；建不起來（名稱被占走等）就記下來並放棄，不影響月曆本身
                    if (pipe != null) { try { pipe.Dispose(); } catch (IOException) { } pipe = null; }
                    if (!(ex is IOException) && !(ex is ObjectDisposedException) && !(ex is InvalidOperationException))
                    {
                        ErrorLog.Write(ex);
                        return;
                    }
                    Thread.Sleep(200);
                }
            }
        }

        private void Handle(NamedPipeServerStream pipe)
        {
            string reply;
            try
            {
                string line = ReadLine(pipe);
                reply = line == null ? LocalEventCommand.ErrorJson("the request was empty, too long, or did not arrive in time") : Process(line);
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is ObjectDisposedException) throw;
                ErrorLog.Write(ex);
                reply = LocalEventCommand.ErrorJson("internal error (" + ex.GetType().Name + "); see error.log");
            }

            byte[] bytes = Encoding.ASCII.GetBytes(reply + "\n");
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
            pipe.WaitForPipeDrain();
        }

        private string Process(string line)
        {
            LocalEventCommand.RawFields raw;
            string error = LocalEventCommand.FromRequestJson(line, out raw);
            if (error != null) return LocalEventCommand.ErrorJson(error);

            LocalEventRequest request;
            error = LocalEventCommand.Build(raw, out request);
            if (error != null) return LocalEventCommand.ErrorJson(error);

            string id = null, failure = null;
            try
            {
                // 加進月曆要在畫面的執行緒上做；等不到（畫面卡住）就放棄，不會之後才偷偷加進去
                _ui.Invoke(new Action(delegate
                {
                    try { id = _addLocalEvent(request); }
                    catch (Exception ex) { ErrorLog.Write(ex); failure = "the widget could not add the event (" + ex.GetType().Name + "); see error.log"; }
                }), DispatcherPriority.Normal, CancellationToken.None, UiTimeout);
            }
            catch (TimeoutException)
            {
                return LocalEventCommand.ErrorJson("the calendar widget is busy and did not add the event; try again");
            }
            return failure != null ? LocalEventCommand.ErrorJson(failure) : LocalEventCommand.ResultJson(id, "widget");
        }

        // 讀到換行為止（最多 8 KB、最多等 3 秒）；超過或逾時回傳 null
        private static string ReadLine(NamedPipeServerStream pipe)
        {
            var buffer = new byte[MaxRequestBytes];
            int length = 0;
            while (true)
            {
                Task<int> read = pipe.ReadAsync(buffer, length, buffer.Length - length);
                if (!read.Wait(ReadTimeout)) return null;
                int n = read.Result;
                if (n == 0) break;
                length += n;
                if (Array.IndexOf(buffer, (byte)'\n', 0, length) >= 0) break;
                if (length >= buffer.Length) return null;
            }
            string text = Encoding.UTF8.GetString(buffer, 0, length).Trim();
            return text.Length == 0 ? null : text;
        }
    }
}
