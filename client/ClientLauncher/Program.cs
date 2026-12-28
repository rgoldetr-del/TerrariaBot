using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using TerrariaBot.ClientAdapter;

namespace TerrariaBot.ClientLauncher
{
    /// <summary>
    /// Option A managed launcher: hosts the unmodified Terraria.exe assembly in a net48 x86
    /// process, attaches ClientAdapter to genuine Main events, then invokes WindowsLaunch.Main.
    /// The installed game directory is never modified; pass a copy via --game.
    /// </summary>
    internal static class Program
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string path);

        private static readonly object LogGate = new object();
        private static string _launchLogPath;
        private static Assembly _gameAssembly;

        [STAThread]
        private static int Main(string[] args)
        {
            string gameDir = null;
            string configPath = null;
            var gameArgs = new System.Collections.Generic.List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--game" && i + 1 < args.Length)
                {
                    gameDir = args[++i];
                }
                else if (args[i] == "--config" && i + 1 < args.Length)
                {
                    configPath = args[++i];
                }
                else if (args[i] == "--")
                {
                    for (int j = i + 1; j < args.Length; j++)
                    {
                        gameArgs.Add(args[j]);
                    }
                    break;
                }
                else
                {
                    gameArgs.Add(args[i]);
                }
            }

            if (string.IsNullOrEmpty(gameDir) || string.IsNullOrEmpty(configPath))
            {
                Console.Error.WriteLine("Usage: ClientLauncher.exe --game <terraria-copy-dir> --config <adapter-config.json> [-- <game args>]");
                return 2;
            }

            gameDir = Path.GetFullPath(gameDir);
            configPath = Path.GetFullPath(configPath);
            _launchLogPath = configPath + ".launcher.log";
            try { File.WriteAllText(_launchLogPath, string.Empty, new UTF8Encoding(false)); } catch { }

            Log("launcher_start gameDir=" + gameDir + " config=" + configPath + " is64BitProcess=" + Environment.Is64BitProcess);
            Log("gameArgs=" + string.Join(" ", gameArgs.ToArray()));

            string exePath = Path.Combine(gameDir, "Terraria.exe");
            if (!File.Exists(exePath))
            {
                Log("error: Terraria.exe not found at " + exePath);
                return 3;
            }

            Environment.CurrentDirectory = gameDir;
            SetDllDirectory(gameDir);
            AppDomain.CurrentDomain.AssemblyResolve += ResolveFromGameDir;

            // Preload the native libraries that WindowsLaunch.Main looks up by bare name.
            foreach (string lib in new[] { "msvcr100.dll", "msvcp100.dll", "d3dx9_41.dll", "X3DAudio1_7.dll" })
            {
                string full = Path.Combine(gameDir, lib);
                IntPtr h = LoadLibraryEx(full, IntPtr.Zero, 0);
                Log("preload " + lib + " handle=" + h.ToInt64());
            }

            Assembly gameAssembly;
            try
            {
                gameAssembly = Assembly.LoadFrom(exePath);
                _gameAssembly = gameAssembly;
                Log("loaded assembly " + gameAssembly.FullName + " location=" + gameAssembly.Location);
            }
            catch (Exception ex)
            {
                Log("error loading Terraria.exe: " + ex);
                return 4;
            }

            try
            {
                AdapterHost.Start(gameAssembly, configPath);
                Log("adapter_start_returned");
            }
            catch (Exception ex)
            {
                Log("error starting adapter: " + ex);
                return 5;
            }

            Type windowsLaunch = gameAssembly.GetType("Terraria.WindowsLaunch", true);
            MethodInfo mainMethod = windowsLaunch.GetMethod("Main", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (mainMethod == null)
            {
                Log("error: Terraria.WindowsLaunch.Main not found");
                return 6;
            }

            try
            {
                Log("invoking Terraria.WindowsLaunch.Main");
                mainMethod.Invoke(null, new object[] { gameArgs.ToArray() });
                Log("WindowsLaunch.Main returned normally");
                return 0;
            }
            catch (TargetInvocationException tie)
            {
                Log("WindowsLaunch.Main threw: " + (tie.InnerException ?? tie));
                return 7;
            }
            catch (Exception ex)
            {
                Log("WindowsLaunch.Main failed: " + ex);
                return 8;
            }
        }

        private static Assembly ResolveFromGameDir(object sender, ResolveEventArgs args)
        {
            try
            {
                string name = new AssemblyName(args.Name).Name + ".dll";
                string candidate = Path.Combine(Environment.CurrentDirectory, name);
                if (File.Exists(candidate))
                {
                    return Assembly.LoadFrom(candidate);
                }

                // Terraria.exe embeds its managed dependencies (XNA/FNA wrappers, ReLogic, ...)
                // as manifest resources; WindowsLaunch.Main installs the same resolver.
                Assembly host = _gameAssembly;
                if (host != null)
                {
                    string resourceName = Array.Find(host.GetManifestResourceNames(), e => e.EndsWith(name));
                    if (resourceName != null)
                    {
                        using (Stream stream = host.GetManifestResourceStream(resourceName))
                        {
                            if (stream != null)
                            {
                                byte[] bytes = new byte[stream.Length];
                                stream.Read(bytes, 0, bytes.Length);
                                return Assembly.Load(bytes);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static void Log(string message)
        {
            string line = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + " " + message;
            lock (LogGate)
            {
                try
                {
                    if (!string.IsNullOrEmpty(_launchLogPath))
                    {
                        File.AppendAllText(_launchLogPath, line + Environment.NewLine, new UTF8Encoding(false));
                    }
                }
                catch
                {
                }
            }
        }
    }
}
