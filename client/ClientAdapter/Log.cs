using System;
using System.IO;
using System.Text;

namespace TerrariaBot.ClientAdapter
{
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string _path;

        public static void Init(string path)
        {
            _path = path;
            if (!string.IsNullOrEmpty(_path))
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }
        }

        public static void Write(string message)
        {
            string line = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + " " + message;
            lock (Gate)
            {
                try
                {
                    if (!string.IsNullOrEmpty(_path))
                    {
                        File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false));
                    }
                }
                catch
                {
                    // Logging must never break the game loop.
                }
            }
        }
    }
}
