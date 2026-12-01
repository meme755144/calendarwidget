using System;
using System.IO;
using System.Text;

namespace CalendarWidget
{
    // 意外的例外記到 %LOCALAPPDATA%\CalendarWidget\error.log，方便回報問題時附上。只存在你的電腦，不會自己傳到任何地方；
    // 內容是例外的類型、訊息與呼叫堆疊（堆疊裡可能有程式所在的資料夾路徑），回報時請自己看過再貼。
    // 檔案超過 256 KB 就從頭重寫，不會越長越大
    internal static class ErrorLog
    {
        private const long MaxBytes = 256 * 1024;
        private static readonly object Gate = new object();

        public static string FilePath { get { return Path.Combine(DataPaths.LocalDir, "error.log"); } }
        public static string RunLogPath { get { return Path.Combine(DataPaths.LocalDir, "run.log"); } }

        public static void Write(Exception ex)
        {
            Append(FilePath, MaxBytes, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  v" + AppInfo.VersionText + Environment.NewLine + ex + Environment.NewLine + Environment.NewLine);
        }

        // 啟動、結束、有人想關掉月曆視窗這類「程式什麼時候開、什麼時候關」的簡短紀錄（run.log，一行一筆，超過 64 KB 就從頭寫）。
        // 月曆如果某天自己不見了，看這個檔案就知道是正常結束（有「結束」那一行）、被系統結束、還是被別人直接殺掉（只有「啟動」沒有「結束」）
        public static void Note(string message)
        {
            Append(RunLogPath, 64 * 1024, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  v" + AppInfo.VersionText + "  " + message + Environment.NewLine);
        }

        private static void Append(string path, long maxBytes, string text)
        {
            if (Settings.ReadOnly) return;
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(DataPaths.LocalDir);
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > maxBytes) info.Delete();
                    File.AppendAllText(path, text, new UTF8Encoding(false));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
