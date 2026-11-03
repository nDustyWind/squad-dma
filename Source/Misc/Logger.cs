using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace squad_dma.Source.Misc
{
    public static class Logger
    {
        private static readonly bool IsDebugMode;
        private static readonly bool IsConsoleEnabled;

        static Logger()
        {
#if DEBUG
            IsDebugMode = true;
            IsConsoleEnabled = true;
#else
            IsDebugMode = false;
            IsConsoleEnabled = false;
#endif
        }

        [Conditional("DEBUG")]
        public static void Debug(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        {
            if (!IsDebugMode) return;
            WriteLog("DEBUG", message);
        }

        public static void Info(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        {
            WriteLog("INFO", message);
        }

        public static void Error(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        {
            Remember(message);
            WriteLog("ERROR", message);
        }

        private const int RecentMax = 12;
        private static readonly object RecentLock = new();
        private static readonly List<(DateTime At, string Text, int Count)> Recent = [];

        /// <summary>
        /// The latest errors, newest last, in every build: the diagnostics report shows them, so a user with no console can
        /// still say what went wrong. The same message in a row is counted, not repeated.
        /// </summary>
        public static string[] RecentProblems()
        {
            lock (RecentLock)
                return Recent.Select(r => $"{r.At:HH:mm:ss}  {r.Text}{(r.Count > 1 ? $"  (x{r.Count})" : "")}").ToArray();
        }

        private static void Remember(string message)
        {
            string text = message.Split('\n')[0].Trim();
            if (text.Length > 160) text = text[..160] + "...";
            lock (RecentLock)
            {
                if (Recent.Count > 0 && Recent[^1].Text == text)
                    Recent[^1] = (DateTime.Now, text, Recent[^1].Count + 1);
                else
                {
                    if (Recent.Count >= RecentMax) Recent.RemoveAt(0);
                    Recent.Add((DateTime.Now, text, 1));
                }
            }
        }

        private static void WriteLog(string level, string message)
        {
            if (!IsConsoleEnabled) return;
            
            var logMessage = $"[{level}] {message}";
            
            // Set color based on log level
            switch (level)
            {
                case "ERROR":
                    Console.ForegroundColor = ConsoleColor.Red;
                    break;
                case "DEBUG":
                    Console.ForegroundColor = ConsoleColor.Gray;
                    break;
                case "INFO":
                    Console.ForegroundColor = ConsoleColor.White;
                    break;
            }
            
            Console.WriteLine(logMessage);
            System.Diagnostics.Debug.WriteLine(logMessage);
            
            // Reset color
            Console.ResetColor();
        }
    }
} 