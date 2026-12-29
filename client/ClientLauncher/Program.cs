using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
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
        private static string _fallbackLaunchLogPath;
        private static Assembly _gameAssembly;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--selftest-window-config")
            {
                return RunWindowConfigSelftest();
            }

            string gameDir = null;
            string configPath = null;
            bool windowModeSpecified = false;
            bool windowed = false;
            int windowWidth = 1280;
            int windowHeight = 720;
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
                else if (args[i] == "--windowed")
                {
                    windowModeSpecified = true;
                    windowed = true;
                }
                else if (args[i] == "--fullscreen")
                {
                    windowModeSpecified = true;
                    windowed = false;
                }
                else if ((args[i] == "--window-width" || args[i] == "--window-height") && i + 1 < args.Length)
                {
                    string option = args[i];
                    if (!int.TryParse(args[++i], out int value) ||
                        (option == "--window-width" && (value < 800 || value > 3840)) ||
                        (option == "--window-height" && (value < 600 || value > 2160)))
                    {
                        Console.Error.WriteLine("Window dimensions are invalid. Width: 800-3840, height: 600-2160.");
                        return 2;
                    }
                    if (option == "--window-width") windowWidth = value;
                    else windowHeight = value;
                    windowModeSpecified = true;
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
            string attemptId = Path.GetFileName(Path.GetDirectoryName(configPath));
            _fallbackLaunchLogPath = Path.Combine(
                Path.GetTempPath(), "TerrariaBot-" + attemptId + ".launcher.log");
            bool isRelaunch = string.Equals(
                Environment.GetEnvironmentVariable("TERRARIABOT_LAUNCHER_RELAUNCHED"),
                "1",
                StringComparison.Ordinal);
            if (!isRelaunch)
            {
                try { File.WriteAllText(_launchLogPath, string.Empty, new UTF8Encoding(false)); } catch { }
                try { File.WriteAllText(_fallbackLaunchLogPath, string.Empty, new UTF8Encoding(false)); } catch { }
                try { File.Delete(configPath + ".game.pid"); } catch { }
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
            if (windowModeSpecified)
                Log("requested_window_mode=" + (windowed ? "windowed" : "fullscreen") +
                    " requested_resolution=" + windowWidth + "x" + windowHeight);
            Log("content_asset PixelShader exists=" + File.Exists(pixelShaderPath) + " path=" + pixelShaderPath);

            // XNA resolves title assets relative to the application's title location.
            // Loading Terraria.exe with Assembly.LoadFrom does not change the process
            // application base. Stage the launcher and adapter beside the copied game,
            // then re-execute so the title location is the game copy, not the build folder.
            if (!runningFromGameDirectory)
            {
                return RelaunchFromGameDirectory(gameDir, configPath, gameArgs, windowModeSpecified, windowed, windowWidth, windowHeight);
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

            WindowConfigSnapshot windowConfig = null;
            if (windowModeSpecified)
            {
                try
                {
                    windowConfig = ApplyWindowConfig(windowed, windowWidth, windowHeight);
                    Log("window_config_applied mode=" + (windowed ? "windowed" : "fullscreen") +
                        " resolution=" + windowWidth + "x" + windowHeight +
                        " path=" + windowConfig.Path);
                }
                catch (Exception ex)
                {
                    Log("warning: failed to apply temporary window settings: " + ex);
                }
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
            finally
            {
                if (windowConfig != null)
                    RestoreWindowConfig(windowConfig);
            }
        }

        private static int RunWindowConfigSelftest()
        {
            try
            {
                string json = "{\n  \"Fullscreen\": true,\n  \"WindowMaximized\": true\n}";
                json = SetJsonScalar(json, "Fullscreen", "false");
                json = SetJsonScalar(json, "WindowMaximized", "false");
                json = SetJsonScalar(json, "WindowBorderless", "false");
                json = SetJsonScalar(json, "DisplayWidth", "1280");
                json = SetJsonScalar(json, "DisplayHeight", "720");

                string[] expected =
                {
                    "\\\"Fullscreen\\\"\\s*:\\s*false",
                    "\\\"WindowMaximized\\\"\\s*:\\s*false",
                    "\\\"WindowBorderless\\\"\\s*:\\s*false",
                    "\\\"DisplayWidth\\\"\\s*:\\s*1280",
                    "\\\"DisplayHeight\\\"\\s*:\\s*720",
                };
                foreach (string pattern in expected)
                {
                    if (!Regex.IsMatch(json, pattern))
                        throw new InvalidOperationException("Missing or incorrect window setting: " + pattern);
                }

                if (Regex.Matches(json, "\\\"Fullscreen\\\"").Count != 1 ||
                    Regex.Matches(json, "\\\"WindowMaximized\\\"").Count != 1 ||
                    Regex.Matches(json, "\\\"WindowBorderless\\\"").Count != 1 ||
                    Regex.Matches(json, "\\\"DisplayWidth\\\"").Count != 1 ||
                    Regex.Matches(json, "\\\"DisplayHeight\\\"").Count != 1)
                {
                    throw new InvalidOperationException("Window settings were duplicated.");
                }

                Console.WriteLine("ClientLauncher window config selftest passed.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ClientLauncher window config selftest failed: " + ex);
                return 1;
            }
        }

        private static int RelaunchFromGameDirectory(
            string gameDir,
            string configPath,
            System.Collections.Generic.List<string> gameArgs,
            bool windowModeSpecified,
            bool windowed,
            int windowWidth,
            int windowHeight)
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
                if (windowModeSpecified)
                {
                    childArguments.Add(windowed ? "--windowed" : "--fullscreen");
                    childArguments.Add("--window-width");
                    childArguments.Add(windowWidth.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    childArguments.Add("--window-height");
                    childArguments.Add(windowHeight.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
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

                startInfo.CreateNoWindow = true;
                using (Process child = Process.Start(startInfo))
                {
                    if (child == null)
                    {
                        throw new InvalidOperationException("Process.Start returned null for staged launcher.");
                    }

                    string pidPath = configPath + ".game.pid";
                    try
                    {
                        File.WriteAllText(
                            pidPath,
                            child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            new UTF8Encoding(false));
                    }
                    catch (Exception ex)
                    {
                        Log("warning: could not write game PID file: " + ex);
                    }

                    Log("game_directory_launcher_started pid=" + child.Id);
                    child.WaitForExit();
                    Log("game_directory_launcher_exit code=" + child.ExitCode);

                    try
                    {
                        if (File.Exists(pidPath))
                        {
                            string savedPid = File.ReadAllText(pidPath).Trim();
                            if (savedPid == child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                                File.Delete(pidPath);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("warning: could not remove game PID file: " + ex);
                    }

                    return child.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Log("error relaunching from game directory: " + ex);
                return 9;
            }
        }

        private sealed class WindowConfigSnapshot
        {
            internal string Path;
            internal bool Existed;
            internal byte[] OriginalBytes;
        }

        private static WindowConfigSnapshot ApplyWindowConfig(bool windowed, int width, int height)
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string path = Path.Combine(documents, "My Games", "Terraria", "config.json");
            bool existed = File.Exists(path);
            byte[] original = existed ? File.ReadAllBytes(path) : null;
            var snapshot = new WindowConfigSnapshot { Path = path, Existed = existed, OriginalBytes = original };

            try
            {
                string json = existed
                    ? File.ReadAllText(path, Encoding.UTF8)
                    : "{}";
                json = SetJsonScalar(json, "Fullscreen", windowed ? "false" : "true");
                json = SetJsonScalar(json, "WindowMaximized", "false");
                json = SetJsonScalar(json, "WindowBorderless", "false");
                json = SetJsonScalar(json, "DisplayWidth", width.ToString(System.Globalization.CultureInfo.InvariantCulture));
                json = SetJsonScalar(json, "DisplayHeight", height.ToString(System.Globalization.CultureInfo.InvariantCulture));

                string directory = Path.GetDirectoryName(path);
                if (!Directory.Exists(directory))
                    Directory.CreateDirectory(directory);
                File.WriteAllText(path, json, new UTF8Encoding(false));
                return snapshot;
            }
            catch
            {
                RestoreWindowConfig(snapshot);
                throw;
            }
        }

        private static string SetJsonScalar(string json, string key, string value)
        {
            string pattern = "(\"" + Regex.Escape(key) + "\"\\s*:\\s*)[^,}\\r\\n]+";
            var regex = new Regex(pattern, RegexOptions.IgnoreCase);
            if (regex.IsMatch(json))
                return regex.Replace(json, match => match.Groups[1].Value + value, 1);

            int open = json.IndexOf('{');
            int close = json.LastIndexOf('}');
            if (open < 0 || close <= open)
                throw new InvalidDataException("Terraria config.json is not a JSON object.");

            string before = json.Substring(0, close).TrimEnd();
            string separator = before.EndsWith("{", StringComparison.Ordinal) ? "" : ",";
            return before + separator + Environment.NewLine + "  \"" + key + "\": " + value +
                Environment.NewLine + json.Substring(close);
        }

        private static void RestoreWindowConfig(WindowConfigSnapshot snapshot)
        {
            try
            {
                if (snapshot.Existed)
                {
                    File.WriteAllBytes(snapshot.Path, snapshot.OriginalBytes);
                }
                else if (File.Exists(snapshot.Path))
                {
                    File.Delete(snapshot.Path);
                }
                Log("window_config_restored path=" + snapshot.Path);
            }
            catch (Exception ex)
            {
                Log("warning: failed to restore Terraria config.json: " + ex);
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
                try
                {
                    if (!string.IsNullOrEmpty(_fallbackLaunchLogPath))
                    {
                        File.AppendAllText(_fallbackLaunchLogPath, line + Environment.NewLine, new UTF8Encoding(false));
                    }
                }
                catch
                {
                }
            }
        }
    }
}
