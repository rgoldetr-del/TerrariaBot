using System;
using System.Diagnostics;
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
            bool isRelaunch = string.Equals(
                Environment.GetEnvironmentVariable("TERRARIABOT_LAUNCHER_RELAUNCHED"),
                "1",
                StringComparison.Ordinal);
            if (!isRelaunch)
            {
                try { File.WriteAllText(_launchLogPath, string.Empty, new UTF8Encoding(false)); } catch { }
            }

            string exePath = Path.Combine(gameDir, "Terraria.exe");
            if (!File.Exists(exePath))
            {
                Log("error: Terraria.exe not found at " + exePath);
                return 3;
            }

            string appBaseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            bool runningFromGameDirectory = SameDirectory(appBaseDirectory, gameDir);
            string pixelShaderPath = Path.Combine(gameDir, "Content", "PixelShader.xnb");

            Log("launcher_start gameDir=" + gameDir + " config=" + configPath +
                " is64BitProcess=" + Environment.Is64BitProcess +
                " appBaseDirectory=" + appBaseDirectory +
                " currentDirectory=" + Environment.CurrentDirectory +
                " runningFromGameDirectory=" + runningFromGameDirectory);
            Log("gameArgs=" + string.Join(" ", gameArgs.ToArray()));
            Log("content_asset PixelShader exists=" + File.Exists(pixelShaderPath) + " path=" + pixelShaderPath);

            // XNA resolves title assets relative to the application's title location.
            // Loading Terraria.exe with Assembly.LoadFrom does not change the process
            // application base. Stage the launcher and adapter beside the copied game,
            // then re-execute so the title location is the game copy, not the build folder.
            if (!runningFromGameDirectory)
            {
                return RelaunchFromGameDirectory(gameDir, configPath, gameArgs);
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

        private static int RelaunchFromGameDirectory(
            string gameDir,
            string configPath,
            System.Collections.Generic.List<string> gameArgs)
        {
            try
            {
                string launcherSource = Assembly.GetExecutingAssembly().Location;
                string adapterSource = typeof(AdapterHost).Assembly.Location;
                string launcherTarget = Path.Combine(gameDir, Path.GetFileName(launcherSource));
                string adapterTarget = Path.Combine(gameDir, Path.GetFileName(adapterSource));

                if (!SamePath(launcherSource, launcherTarget))
                {
                    File.Copy(launcherSource, launcherTarget, true);
                }
                if (!SamePath(adapterSource, adapterTarget))
                {
                    File.Copy(adapterSource, adapterTarget, true);
                }

                string launcherConfigSource = launcherSource + ".config";
                if (File.Exists(launcherConfigSource))
                {
                    File.Copy(launcherConfigSource, launcherTarget + ".config", true);
                }

                var childArguments = new System.Collections.Generic.List<string>
                {
                    "--game", gameDir,
                    "--config", configPath
                };
                if (gameArgs != null && gameArgs.Count > 0)
                {
                    childArguments.Add("--");
                    childArguments.AddRange(gameArgs);
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = launcherTarget,
                    Arguments = BuildArguments(childArguments),
                    WorkingDirectory = gameDir,
                    UseShellExecute = false
                };
                startInfo.EnvironmentVariables["TERRARIABOT_LAUNCHER_RELAUNCHED"] = "1";

                Log("relaunching_from_game_directory launcher=" + launcherTarget +
                    " adapter=" + adapterTarget + " appBaseDirectory will be=" + gameDir);

                using (Process child = Process.Start(startInfo))
                {
                    if (child == null)
                    {
                        throw new InvalidOperationException("Process.Start returned null for staged launcher.");
                    }

                    child.WaitForExit();
                    Log("game_directory_launcher_exit code=" + child.ExitCode);
                    return child.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Log("error relaunching from game directory: " + ex);
                return 9;
            }
        }

        private static string BuildArguments(System.Collections.Generic.IEnumerable<string> arguments)
        {
            var builder = new StringBuilder();
            bool first = true;
            foreach (string argument in arguments)
            {
                if (!first)
                {
                    builder.Append(' ');
                }
                builder.Append(QuoteArgument(argument ?? string.Empty));
                first = false;
            }
            return builder.ToString();
        }

        // Implements Windows command-line quoting, including embedded quotes and
        // trailing backslashes, so paths with spaces survive the child-process launch.
        private static string QuoteArgument(string argument)
        {
            var builder = new StringBuilder();
            builder.Append('"');
            int backslashes = 0;

            for (int i = 0; i < argument.Length; i++)
            {
                char ch = argument[i];
                if (ch == (char)92)
                {
                    backslashes++;
                }
                else if (ch == '"')
                {
                    builder.Append((char)92, backslashes * 2 + 1);
                    builder.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        builder.Append((char)92, backslashes);
                        backslashes = 0;
                    }
                    builder.Append(ch);
                }
            }

            if (backslashes > 0)
            {
                builder.Append((char)92, backslashes * 2);
            }
            builder.Append('"');
            return builder.ToString();
        }

        private static bool SameDirectory(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
            {
                return false;
            }

            string normalizedLeft = Path.GetFullPath(left)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedRight = Path.GetFullPath(right)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SamePath(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
            {
                return false;
            }

            return string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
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
