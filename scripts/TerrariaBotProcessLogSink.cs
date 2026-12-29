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
        string fullPath = Path.GetFullPath(path);
        string linePrefix = prefix ?? String.Empty;
        return delegate(object sender, DataReceivedEventArgs args)
        {
            if (args == null || args.Data == null) return;
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(fullPath, linePrefix + args.Data + Environment.NewLine, Utf8);
                }
            }
            catch { }
        };
    }
}
