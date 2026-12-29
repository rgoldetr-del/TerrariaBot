using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TerrariaBot.ClientRuntime;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// <summary>
/// Starts one genuine Terraria desktop client for the external-body path.
/// It deliberately does not simulate movement or physics. The adapter pipe is
/// kept open so the next layer can drive the real client's input and observe it.
/// </summary>
internal static class GenuineClientManager
{
    private sealed class RuntimeEntry
    {
        internal required string Name { get; init; }
        internal required string ConfigPath { get; init; }
        internal required string PipeName { get; init; }
        internal required Process Process { get; init; }
        internal required CancellationTokenSource ConnectCancellation { get; init; }
        internal Task? ConnectTask;
        internal AdapterPipeClient? Pipe;
        internal Exception? ConnectFailure;
        internal long LastTelemetryUtcTicks;
        internal int WorldSnapshots;
        internal int WorldDeltas;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, RuntimeEntry> Entries =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Starts exactly one client in the configured writable game copy. Multiple
    /// bots are intentionally rejected until per-bot game-copy isolation exists.
    /// </summary>
    internal static bool Start(string name, FInfo info)
    {
        if (string.IsNullOrWhiteSpace(name) || info == null)
            return false;

        if (!OperatingSystem.IsWindows())
        {
            Plugin.LogError("[genuine-client] Windows desktop runtime is required.");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(TShock.Config.Settings.ServerPassword))
        {
            Plugin.LogError("[genuine-client] server password is configured, but the genuine-client adapter currently supports TShock account /login only; refusing to start with an incomplete join flow.");
            return false;
        }

        string launcherPath;
        string gameDirectory;
        string adapterPath;
        try
        {
            launcherPath = Path.GetFullPath(Config.GenuineClientLauncherPath ?? string.Empty);
            gameDirectory = Path.GetFullPath(Config.GenuineClientGameDirectory ?? string.Empty);
            adapterPath = Path.Combine(Path.GetDirectoryName(launcherPath) ?? string.Empty, "ClientAdapter.dll");
        }
        catch (Exception ex)
        {
            Plugin.LogError("[genuine-client] invalid launcher/game-copy path.", ex);
            return false;
        }

        if (!File.Exists(launcherPath))
        {
            Plugin.LogError("[genuine-client] ClientLauncher.exe not found: " + launcherPath);
            return false;
        }
        if (!File.Exists(adapterPath))
        {
            Plugin.LogError("[genuine-client] ClientAdapter.dll must be beside ClientLauncher.exe: " + adapterPath);
            return false;
        }
        if (!File.Exists(Path.Combine(gameDirectory, "Terraria.exe")) ||
            !File.Exists(Path.Combine(gameDirectory, "Content", "PixelShader.xnb")))
        {
            Plugin.LogError("[genuine-client] configured game directory is not a complete writable Terraria copy: " + gameDirectory);
            return false;
        }
        if (string.IsNullOrEmpty(info.Password))
        {
            Plugin.LogError($"[genuine-client] account password is empty for '{name}'.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(Config.GenuineClientLauncherPath) ||
            string.IsNullOrWhiteSpace(Config.GenuineClientGameDirectory))
        {
            Plugin.LogError("[genuine-client] set GenuineClientLauncherPath and GenuineClientGameDirectory in the plugin config.");
            return false;
        }

        lock (Gate)
        {
            if (Entries.ContainsKey(name))
                return IsAlive(Entries[name].Process);

            if (Entries.Count > 0)
            {
                Plugin.LogError("[genuine-client] only one genuine client is currently supported; stop the active client before adding another.");
                return false;
            }

            string runtimeRoot = Path.Combine(TShock.SavePath, PluginName, "client-runtime");
            string instanceDirectory = Path.Combine(runtimeRoot, Guid.NewGuid().ToString("N"));
            string configPath = Path.Combine(instanceDirectory, "adapter.json");
            string logPath = Path.Combine(instanceDirectory, "adapter.log");
            string pipeName = "TerrariaBot.Adapter." + Guid.NewGuid().ToString("N");
            string sessionId = Guid.NewGuid().ToString("N");
            Process? startedProcess = null;

            try
            {
                Directory.CreateDirectory(instanceDirectory);
                var adapterConfig = new
                {
                    sessionId,
                    pipeName,
                    logPath,
                    autoJoinHost = "127.0.0.1",
                    autoJoinPort = Terraria.Netplay.ListenPort,
                    characterName = name,
                    accountPassword = info.Password,
                    createCharacter = true,
                    commandTtlMs = 750,
                    telemetryEveryTicks = 5,
                    autoJoinEnabled = true
                };
                File.WriteAllText(
                    configPath,
                    JsonSerializer.Serialize(adapterConfig, new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false));

                var startInfo = new ProcessStartInfo
                {
                    FileName = launcherPath,
                    WorkingDirectory = Path.GetDirectoryName(launcherPath) ?? Environment.CurrentDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                startInfo.ArgumentList.Add("--game");
                startInfo.ArgumentList.Add(gameDirectory);
                startInfo.ArgumentList.Add("--config");
                startInfo.ArgumentList.Add(configPath);
                startInfo.ArgumentList.Add("--windowed");
                startInfo.ArgumentList.Add("--window-width");
                startInfo.ArgumentList.Add("1280");
                startInfo.ArgumentList.Add("--window-height");
                startInfo.ArgumentList.Add("720");

                var process = new Process { StartInfo = startInfo };
                startedProcess = process;
                process.OutputDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        Plugin.Log($"[genuine-client:{name}] {e.Data}");
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        Plugin.LogError($"[genuine-client:{name}] {e.Data}");
                };

                if (!process.Start())
                {
                    process.Dispose();
                    startedProcess = null;
                    TryDelete(configPath);
                    Plugin.LogError($"[genuine-client] Process.Start returned false for '{name}'.");
                    return false;
                }

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                var entry = new RuntimeEntry
                {
                    Name = name,
                    ConfigPath = configPath,
                    PipeName = pipeName,
                    Process = process,
                    ConnectCancellation = new CancellationTokenSource()
                };
                Entries[name] = entry;
                entry.ConnectTask = ConnectPipeAsync(entry);

                Plugin.Log($"[genuine-client] started real Terraria process name='{name}' pid={process.Id} pipe='{pipeName}'. Physics and damage are handled by the genuine client.");
                return true;
            }
            catch (Exception ex)
            {
                if (startedProcess != null)
                {
                    try
                    {
                        if (IsAlive(startedProcess))
                            startedProcess.Kill(entireProcessTree: true);
                    }
                    catch { }
                    try { startedProcess.Dispose(); } catch { }
                }
                TryDelete(configPath);
                Plugin.LogError($"[genuine-client] start failed name='{name}'.", ex);
                return false;
            }
        }
    }

    private static async Task ConnectPipeAsync(RuntimeEntry entry)
    {
        try
        {
            AdapterPipeClient pipe = await AdapterPipeClient.ConnectAsync(
                entry.PipeName,
                TimeSpan.FromSeconds(90),
                entry.ConnectCancellation.Token).ConfigureAwait(false);

            bool keep;
            lock (Gate)
            {
                keep = Entries.TryGetValue(entry.Name, out RuntimeEntry? current) &&
                       ReferenceEquals(current, entry);
                if (keep)
                {
                    entry.Pipe = pipe;
                    pipe.FrameReceived += frame =>
                    {
                        lock (Gate)
                        {
                            if (frame.Kind == AdapterPipeProtocol.Telemetry)
                                entry.LastTelemetryUtcTicks = DateTime.UtcNow.Ticks;
                            else if (frame.Kind == AdapterPipeProtocol.WorldSnapshot)
                                entry.WorldSnapshots++;
                            else if (frame.Kind == AdapterPipeProtocol.WorldDelta)
                                entry.WorldDeltas++;
                        }
                    };
                }
            }

            if (!keep)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }

            AdapterHello hello = pipe.Hello!;
            Plugin.Log($"[genuine-client] IPC connected name='{entry.Name}' gameVersion='{hello.GameVersion}' clientPid={hello.ProcessId} session='{hello.SessionId}'.");
        }
        catch (OperationCanceledException) when (entry.ConnectCancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            lock (Gate)
                entry.ConnectFailure = ex;
            Plugin.LogError($"[genuine-client] IPC connection failed name='{entry.Name}' pipe='{entry.PipeName}'.", ex);
        }
    }

    /// <summary>Returns names of clients that exited or failed to establish IPC.</summary>
    internal static IReadOnlyList<string> Update()
    {
        var failed = new List<RuntimeEntry>();
        lock (Gate)
        {
            foreach (RuntimeEntry entry in Entries.Values.ToArray())
            {
                bool processExited = !IsAlive(entry.Process);
                bool connectFailed = entry.ConnectTask?.IsCompleted == true && entry.Pipe == null;
                bool pipeLost = entry.Pipe != null && !entry.Pipe.IsConnected;
                if (!processExited && !connectFailed && !pipeLost)
                    continue;

                Entries.Remove(entry.Name);
                failed.Add(entry);
            }
        }

        var names = new List<string>(failed.Count);
        foreach (RuntimeEntry entry in failed)
        {
            bool wasAlive = IsAlive(entry.Process);
            StopEntry(entry, stopProcess: wasAlive);
            names.Add(entry.Name);
            string reason = entry.ConnectFailure != null
                ? "IPC connection failed"
                : wasAlive ? "IPC disconnected" : "client process exited";
            Plugin.LogError($"[genuine-client] {entry.Name}: {reason}; runtime detached.");
        }
        return names;
    }

    internal static bool IsRunning(string name)
    {
        lock (Gate)
            return Entries.TryGetValue(name, out RuntimeEntry? entry) && IsAlive(entry.Process);
    }

    internal static bool Stop(string name)
    {
        RuntimeEntry? entry;
        lock (Gate)
        {
            if (!Entries.TryGetValue(name, out entry))
                return false;
            Entries.Remove(name);
        }

        StopEntry(entry, stopProcess: true);
        Plugin.Log($"[genuine-client] stopped '{name}'.");
        return true;
    }

    internal static void StopAll()
    {
        RuntimeEntry[] entries;
        lock (Gate)
        {
            entries = Entries.Values.ToArray();
            Entries.Clear();
        }
        foreach (RuntimeEntry entry in entries)
            StopEntry(entry, stopProcess: true);
    }

    private static void StopEntry(RuntimeEntry entry, bool stopProcess)
    {
        try { entry.ConnectCancellation.Cancel(); } catch { }
        if (entry.ConnectTask != null)
        {
            try { entry.ConnectTask.Wait(TimeSpan.FromSeconds(2)); }
            catch { }
        }

        if (entry.Pipe != null)
        {
            try { entry.Pipe.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception ex) { Plugin.LogError($"[genuine-client] pipe close failed name='{entry.Name}'.", ex); }
        }

        // The launcher process waits for its staged child. Close the child even if
        // the parent already exited unexpectedly, otherwise the actual game can orphan.
        CloseGameChild(entry.ConfigPath);

        if (stopProcess)
        {
            try
            {
                if (IsAlive(entry.Process))
                {
                    entry.Process.CloseMainWindow();
                    if (!entry.Process.WaitForExit(2500) && IsAlive(entry.Process))
                    {
                        entry.Process.Kill(entireProcessTree: true);
                        entry.Process.WaitForExit(5000);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogError($"[genuine-client] process stop failed name='{entry.Name}'.", ex);
                try
                {
                    if (IsAlive(entry.Process))
                        entry.Process.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }

        bool exited = !IsAlive(entry.Process);
        try { entry.Process.Dispose(); } catch { }
        entry.ConnectCancellation.Dispose();

        // The generated config contains a plaintext TShock password. Delete it as
        // soon as the game process is gone; keep adapter and launcher logs for diagnosis.
        if (exited)
            TryDelete(entry.ConfigPath);
        else
            Plugin.LogError($"[genuine-client] process '{entry.Name}' is still alive; keeping its config until it exits.");
    }

    private static void CloseGameChild(string configPath)
    {
        string pidPath = configPath + ".game.pid";
        try
        {
            if (!File.Exists(pidPath) ||
                !int.TryParse(File.ReadAllText(pidPath).Trim(), out int pid) ||
                pid <= 0)
                return;

            using Process child = Process.GetProcessById(pid);
            if (child.HasExited)
                return;

            child.CloseMainWindow();
            if (!child.WaitForExit(2500) && !child.HasExited)
            {
                Plugin.Log($"[genuine-client] game child pid={pid} did not close gracefully; stopping the child process tree.");
                child.Kill(entireProcessTree: true);
                child.WaitForExit(3000);
            }
        }
        catch (ArgumentException) { }
        catch (Exception ex)
        {
            Plugin.LogError("[genuine-client] unable to close game child window.", ex);
        }
    }

    private static bool IsAlive(Process process)
    {
        try { return !process.HasExited; }
        catch { return false; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }
}
