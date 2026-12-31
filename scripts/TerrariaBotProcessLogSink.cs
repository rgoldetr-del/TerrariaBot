using System;
using System.Diagnostics;
using System.IO;
using System.Text;

public static class TerrariaBotProcessLogSink
{
    private static readonly object Gate = new object();
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static DataReceivedEventHandler CreateHandler(string path, string prefix)
    {
        return CreateHandler(path, prefix, null);
    }

    public static DataReceivedEventHandler CreateHandler(string path, string prefix, string botLogPath)
    {
        string fullPath = Path.GetFullPath(path);
        string linePrefix = prefix ?? String.Empty;
        return delegate(object sender, DataReceivedEventArgs args)
        {
            if (args == null || args.Data == null) return;
            try
            {
                lock (Gate)
                {
                    string line = linePrefix + args.Data + Environment.NewLine;
                    File.AppendAllText(fullPath, line, Utf8);
                    if (!String.IsNullOrWhiteSpace(botLogPath) && IsBotLine(args.Data))
                    {
                        string botFullPath = Path.GetFullPath(botLogPath);
                        File.AppendAllText(botFullPath, line, Utf8);
                    }
                }
            }
            catch { }
        };
    }

    private static bool IsBotLine(string line)
    {
        if (String.IsNullOrEmpty(line)) return false;
        return line.IndexOf("[TerrariaBot]", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("[genuine-client]", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("[mobility-test]", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("[manual-route]", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("[bot]", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("[bt]", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("[brain]", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("[llm]", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
