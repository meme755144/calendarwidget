using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace CalendarWidget
{
    // 命令列新增本機行程：CalendarWidget.exe --add-local-event ...
    // 這個程序只活一下子：月曆正在執行就把請求交給它（不會多開月曆）；沒有在執行就直接寫資料檔。結束時印一行 JSON、
    // 用結束代碼說成功（0）或失敗（1）。
    // 注意：月曆是視窗程式，從終端機執行時，PowerShell 與 cmd 不會等它跑完。要拿到輸出與結束代碼，
    // PowerShell 請把輸出接起來（& .\CalendarWidget.exe ... | Out-String），Git Bash 直接執行就會等
    internal static class CommandLine
    {
        private static readonly TimeSpan WidgetStartingWait = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan ReplyWait = TimeSpan.FromSeconds(12);

        public static int Run(string[] args)
        {
            LocalEventCommand.RawFields raw;
            string error = LocalEventCommand.ParseArgs(args, out raw);
            if (error != null) return Fail(error);

            LocalEventRequest request;
            error = LocalEventCommand.Build(raw, out request);
            if (error != null) return Fail(error);

            // 最多試兩輪：第一輪發現月曆沒在跑、準備寫檔時月曆剛好啟動了，就改走管道
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (InstanceNames.WidgetRunning())
                {
                    string reply = SendToWidget(raw);
                    if (reply != null) return Finish(reply);
                    return Fail("the calendar widget is running but did not answer (it may still be starting up); try again in a few seconds");
                }

                using (var dataLock = DataLock.TryAcquire(TimeSpan.FromSeconds(5)))
                {
                    if (dataLock == null) return Fail("could not get the data file lock (another calendar widget or command is using it); try again");
                    if (InstanceNames.WidgetRunning()) continue;   // 拿到鎖的這一刻月曆啟動了：放掉鎖，重來走管道

                    var store = LocalEventStore.Load();
                    LocalEvent added = LocalEventCommand.Apply(store, request);
                    return Finish(LocalEventCommand.ResultJson(added.Id, "file"));
                }
            }
            return Fail("could not add the event; try again");
        }

        // 把請求送給執行中的月曆；連不上或沒回應回傳 null
        private static string SendToWidget(LocalEventCommand.RawFields raw)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", InstanceNames.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    pipe.Connect((int)WidgetStartingWait.TotalMilliseconds);   // 月曆還在啟動、管道還沒開，會一直試到逾時

                    byte[] request = Encoding.ASCII.GetBytes(LocalEventCommand.ToRequestJson(raw) + "\n");
                    pipe.Write(request, 0, request.Length);
                    pipe.Flush();

                    var buffer = new byte[4096];
                    int length = 0;
                    while (length < buffer.Length)
                    {
                        Task<int> read = pipe.ReadAsync(buffer, length, buffer.Length - length);
                        if (!read.Wait(ReplyWait)) return null;
                        if (read.Result == 0) break;
                        length += read.Result;
                        if (Array.IndexOf(buffer, (byte)'\n', 0, length) >= 0) break;
                    }
                    string text = Encoding.UTF8.GetString(buffer, 0, length).Trim();
                    return text.Length == 0 ? null : text;
                }
            }
            catch (TimeoutException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static int Fail(string message)
        {
            ConsoleOut.WriteLine(LocalEventCommand.ErrorJson(message));
            return 1;
        }

        // 月曆回的是已經組好的一行 JSON；結束代碼看裡面的 ok
        private static int Finish(string json)
        {
            ConsoleOut.WriteLine(json);
            return json.StartsWith("{\"ok\":true", StringComparison.Ordinal) ? 0 : 1;
        }
    }

    // 視窗程式沒有主控台，要把輸出印到呼叫它的終端機：
    // 輸出被接到管道或檔案時，標準輸出就已經有了；沒有的話，附加到父程序（終端機）的主控台再寫
    internal static class ConsoleOut
    {
        private const int STD_OUTPUT_HANDLE = -11;
        private const int ATTACH_PARENT_PROCESS = -1;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ_WRITE = 3;
        private const uint OPEN_EXISTING = 3;

        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        public static void WriteLine(string asciiText)
        {
            IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
            if (!IsUsable(handle))
            {
                AttachConsole(ATTACH_PARENT_PROCESS);
                handle = CreateFile("CONOUT$", GENERIC_WRITE, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (!IsUsable(handle)) return;   // 沒有任何地方可以印（例如從檔案總管雙按），就不印
            }

            byte[] bytes = Encoding.ASCII.GetBytes(asciiText + "\r\n");
            using (var stream = new FileStream(new SafeFileHandle(handle, false), FileAccess.Write, 1, false))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
        }

        private static bool IsUsable(IntPtr handle)
        {
            return handle != IntPtr.Zero && handle != new IntPtr(-1) && GetFileType(handle) != 0;
        }
    }
}
