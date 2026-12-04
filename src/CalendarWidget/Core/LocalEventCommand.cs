using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CalendarWidget
{
    internal sealed class LocalEventRequest
    {
        public DateTime Date;
        public DateTime EndDate;   // 最後一天（含）；單日行程等於 Date
        public bool AllDay;
        public TimeSpan Start;
        public TimeSpan End;
        public string Title;
    }

    // 不經過畫面新增「本機行程」：
    //   CalendarWidget.exe --add-local-event --date 2026-12-10 [--end-date 2026-12-12] (--all-day | --start 14:00 --end 15:00) --title "標題"
    // 這個檔案只管「讀懂參數、檢查、組出回應」，不碰視窗與管道，方便單獨測試。
    // 指令的輸出是給程式讀的一行 JSON，一律只用 ASCII（非 ASCII 的字用 \uXXXX 跳脫）、錯誤訊息用英文：
    // 這樣不管終端機是哪個編碼，內容都不會變亂碼
    internal static class LocalEventCommand
    {
        public const string Switch = "--add-local-event";
        public const string PipeCommand = "add-local-event";
        public const int MaxTitleLength = 200;

        private static readonly DateTime MinDate = new DateTime(1900, 1, 1);
        private static readonly DateTime MaxDate = new DateTime(2100, 12, 31);
        private static readonly string[] ValueOptions = { "--date", "--end-date", "--start", "--end", "--title" };

        // 還沒檢查過的原始欄位（命令列或管道傳來的字串）
        public sealed class RawFields
        {
            public string Date, EndDate, Start, End, Title;
            public bool AllDay;
        }

        public static bool IsCommand(string[] args)
        {
            foreach (string a in args)
            {
                if (string.Equals(a, Switch, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // ---------- 命令列 → 欄位 ----------

        // 有問題就回傳要給呼叫端看的英文訊息，沒問題回傳 null
        public static string ParseArgs(string[] args, out RawFields raw)
        {
            raw = new RawFields();
            var seen = new HashSet<string>();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, Switch, StringComparison.OrdinalIgnoreCase)) continue;
                if (!a.StartsWith("--", StringComparison.Ordinal))
                    return "unexpected argument '" + Echo(a) + "' (options start with --; put values that contain spaces in quotes, e.g. --title \"Team meeting\")";

                string name = a, value = null;
                int eq = a.IndexOf('=');
                if (eq > 0) { name = a.Substring(0, eq); value = a.Substring(eq + 1); }
                name = name.ToLowerInvariant();
                if (!seen.Add(name)) return "option given twice: " + Echo(name);

                if (name == "--all-day")
                {
                    if (value != null) return "--all-day does not take a value";
                    raw.AllDay = true;
                    continue;
                }
                if (Array.IndexOf(ValueOptions, name) < 0)
                    return "unknown option: " + Echo(name) + " (supported: --date, --end-date, --all-day, --start, --end, --title)";

                if (value == null)
                {
                    // --title 後面接的如果是另一個選項，代表忘了給值，不要把選項名稱當成標題
                    if (i + 1 >= args.Length || IsKnownOption(args[i + 1])) return name + " needs a value";
                    value = args[++i];
                }
                switch (name)
                {
                    case "--date": raw.Date = value; break;
                    case "--end-date": raw.EndDate = value; break;
                    case "--start": raw.Start = value; break;
                    case "--end": raw.End = value; break;
                    case "--title": raw.Title = value; break;
                }
            }
            return null;
        }

        private static bool IsKnownOption(string text)
        {
            string name = text;
            int eq = text.IndexOf('=');
            if (eq > 0) name = text.Substring(0, eq);
            name = name.ToLowerInvariant();
            return name == "--all-day" || name == Switch || Array.IndexOf(ValueOptions, name) >= 0;
        }

        // ---------- 欄位 → 檢查過的要求 ----------

        // 規則跟畫面上的「新增行程」視窗一致（AddEventLogic）：結束日期不能早於開始日期、最長 60 天、
        // 有時間的行程同一天內結束要晚於開始。有問題就回傳英文訊息
        public static string Build(RawFields raw, out LocalEventRequest request)
        {
            request = null;

            string title = CleanTitle(raw.Title);
            if (raw.Title == null) return "--title is required";
            if (title.Length == 0) return "--title must not be empty";
            if (title.Length > MaxTitleLength) return "--title is too long (" + title.Length + " characters; the maximum is " + MaxTitleLength + ")";

            if (raw.Date == null) return "--date is required (format yyyy-MM-dd)";
            DateTime date;
            if (!TryParseDate(raw.Date, out date))
                return "--date '" + Echo(raw.Date) + "' is not a valid date; use yyyy-MM-dd between 1900-01-01 and 2100-12-31";

            DateTime endDate = date;
            if (raw.EndDate != null)
            {
                if (!TryParseDate(raw.EndDate, out endDate))
                    return "--end-date '" + Echo(raw.EndDate) + "' is not a valid date; use yyyy-MM-dd between 1900-01-01 and 2100-12-31";
                if (endDate < date) return "--end-date must not be earlier than --date";
            }
            int days = (int)(endDate - date).TotalDays + 1;
            if (days > AddEventLogic.MaxDays) return "the event spans " + days + " days; the maximum is " + AddEventLogic.MaxDays + " days";

            TimeSpan start = TimeSpan.Zero, end = TimeSpan.Zero;
            if (raw.AllDay)
            {
                if (raw.Start != null || raw.End != null) return "--all-day cannot be combined with --start or --end";
            }
            else
            {
                if (raw.Start == null || raw.End == null) return "give --all-day, or both --start and --end (HH:mm)";
                if (!AddEventLogic.TryParseTime(raw.Start, out start)) return "--start '" + Echo(raw.Start) + "' is not a valid time; use HH:mm (00:00-23:59)";
                if (!AddEventLogic.TryParseTime(raw.End, out end)) return "--end '" + Echo(raw.End) + "' is not a valid time; use HH:mm (00:00-23:59)";
                if (endDate == date && end <= start) return "--end must be later than --start when the event is on a single day";
            }

            request = new LocalEventRequest { Date = date, EndDate = endDate, AllDay = raw.AllDay, Start = start, End = end, Title = title };
            return null;
        }

        private static bool TryParseDate(string text, out DateTime date)
        {
            if (!DateTime.TryParseExact((text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return false;
            return date >= MinDate && date <= MaxDate;
        }

        // 標題裡的控制字元（Tab、換行等）換成空白；資料檔是用 Tab 分欄、一行一筆，這些字會弄壞格式
        private static string CleanTitle(string title)
        {
            if (title == null) return "";
            var sb = new StringBuilder(title.Length);
            foreach (char c in title)
                sb.Append(c < ' ' || c == (char)0x7f || c == (char)0x2028 || c == (char)0x2029 ? ' ' : c);
            return sb.ToString().Trim();
        }

        // 錯誤訊息裡回顯使用者給的值：只留 ASCII、最長 40 個字，免得把不該出現的東西原樣印出來
        private static string Echo(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in text ?? "")
            {
                if (sb.Length >= 40) { sb.Append("..."); break; }
                sb.Append(c >= ' ' && c < '\u007f' ? c : '?');
            }
            return sb.ToString();
        }

        // ---------- 新增 ----------

        public static LocalEvent Apply(LocalEventStore store, LocalEventRequest r)
        {
            return store.Add(r.Date, r.AllDay, r.Start, r.End, r.Title, r.EndDate);
        }

        // ---------- 管道上傳的 JSON ----------

        public static string ToRequestJson(RawFields raw)
        {
            var sb = new StringBuilder("{\"cmd\":\"" + PipeCommand + "\"");
            Field(sb, "date", raw.Date);
            Field(sb, "endDate", raw.EndDate);
            Field(sb, "start", raw.Start);
            Field(sb, "end", raw.End);
            Field(sb, "title", raw.Title);
            sb.Append(",\"allDay\":").Append(raw.AllDay ? "true" : "false").Append('}');
            return sb.ToString();
        }

        private static void Field(StringBuilder sb, string name, string value)
        {
            if (value != null) sb.Append(",\"").Append(name).Append("\":\"").Append(Escape(value)).Append('"');
        }

        // 收到的一行 JSON → 欄位。不是這個指令、格式不對就回傳英文訊息
        public static string FromRequestJson(string json, out RawFields raw)
        {
            raw = new RawFields();
            Dictionary<string, object> obj;
            try { obj = Json.ParseObject(json); }
            catch (ArgumentException) { return "the request is not valid JSON"; }
            catch (InvalidOperationException) { return "the request is not valid JSON"; }
            if (obj == null) return "the request is not a JSON object";
            if (Json.Str(obj, "cmd") != PipeCommand) return "unknown command";

            raw.Date = Json.Str(obj, "date");
            raw.EndDate = Json.Str(obj, "endDate");
            raw.Start = Json.Str(obj, "start");
            raw.End = Json.Str(obj, "end");
            raw.Title = Json.Str(obj, "title");
            raw.AllDay = Json.Bool(obj, "allDay");
            return null;
        }

        // ---------- 輸出 ----------

        public static string ResultJson(string id, string via)
        {
            return "{\"ok\":true,\"id\":\"" + Escape(id) + "\",\"via\":\"" + Escape(via) + "\"}";
        }

        public static string ErrorJson(string message)
        {
            return "{\"ok\":false,\"error\":\"" + Escape(message) + "\"}";
        }

        // JSON 字串的跳脫；非 ASCII 的字一律寫成 \uXXXX，整行只會有 ASCII
        public static string Escape(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in text ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || c > '~') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
