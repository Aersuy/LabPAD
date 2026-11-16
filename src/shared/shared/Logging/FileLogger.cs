using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace shared.Logging
{
    public class FileLogger
    {
        // One log file can have several writers: two receivers started with the same
        // name, or the part 1 and 2 clients, which all write the file their compose
        // service names. An append holds the file against other processes, so a short
        // retry rides out that overlap instead of letting it reach the caller.
        private const int AppendAttempts = 5;
        private static readonly TimeSpan AppendRetryDelay = TimeSpan.FromMilliseconds(20);

        private readonly string _filePath;
        private readonly object _lock = new();

        public FileLogger(string filePath)
        { 
            _filePath = filePath;
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }
        public void Log(string layer, string level, string message)
        {
            string line = Format(layer, level, message);

            lock (_lock)
            {
                Console.WriteLine(line);
                Append(line);
            }
        }

        private static string Format(string layer, string level, string message) =>
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{layer}] [{level}] {message}";

        // The line is already on the console, so a file that stays locked costs the
        // file copy of that one line and not the process: a logger must not be what
        // takes a client down.
        private void Append(string line)
        {
            for (int attempt = 1; attempt <= AppendAttempts; attempt++)
            {
                try
                {
                    File.AppendAllText(_filePath, line + Environment.NewLine);
                    return;
                }
                catch (IOException) when (attempt < AppendAttempts)
                {
                    Thread.Sleep(AppendRetryDelay);
                }
                catch (IOException ex)
                {
                    Console.WriteLine(Format("Logger", "Warning", $"{_filePath} stayed locked: {ex.Message}"));
                }
            }
        }
    }
}
