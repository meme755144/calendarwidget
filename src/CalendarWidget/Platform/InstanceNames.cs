using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CalendarWidget
{
    // 跨程序用的名稱：單一執行個體的鎖、接收指令的管道、資料檔的鎖。
    // 管道與資料檔的鎖名稱裡帶著「資料資料夾」的雜湊：測試時指到別的資料夾（CALENDARWIDGET_DATA），
    // 就會用另一組名稱，不會跟平常在跑的月曆互相干擾
    internal static class InstanceNames
    {
        public static string SingleInstance(bool demo)
        {
            string name = "CalendarWidget.SingleInstance";
            if (demo) name += ".Demo";
            else if (!string.IsNullOrEmpty(DataPaths.Override)) name += ".Test";
            return name;
        }

        public static string Pipe { get { return "CalendarWidget.Cmd." + Tag(); } }
        public static string DataLockName { get { return "CalendarWidget.DataLock." + Tag(); } }

        private static string Tag()
        {
            using (var sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(DataPaths.Dir.ToLowerInvariant()));
                return BitConverter.ToString(hash, 0, 4).Replace("-", "").ToLowerInvariant();
            }
        }

        // 月曆（含正在啟動的）是不是在執行：看單一執行個體的鎖存不存在
        public static bool WidgetRunning()
        {
            try
            {
                using (Mutex.OpenExisting(SingleInstance(false))) return true;
            }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }   // 存在，只是權限不同
        }
    }

    // 資料檔（本機行程等）的鎖：「月曆啟動時讀檔」與「沒有月曆在跑時由指令直接寫檔」要輪流，不能同時，
    // 不然指令剛寫進去的行程，會被剛啟動、還沒讀到的月曆下一次存檔蓋掉
    internal sealed class DataLock : IDisposable
    {
        private readonly Mutex _mutex;

        private DataLock(Mutex mutex) { _mutex = mutex; }

        // 拿不到（逾時）回傳 null；呼叫端自己決定要不要繼續
        public static DataLock TryAcquire(TimeSpan timeout)
        {
            var mutex = new Mutex(false, InstanceNames.DataLockName);
            try
            {
                if (mutex.WaitOne(timeout)) return new DataLock(mutex);
            }
            catch (AbandonedMutexException)
            {
                return new DataLock(mutex);   // 上一個拿鎖的程序當掉了，鎖現在是我們的
            }
            mutex.Dispose();
            return null;
        }

        public void Dispose()
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            _mutex.Dispose();
        }
    }
}
