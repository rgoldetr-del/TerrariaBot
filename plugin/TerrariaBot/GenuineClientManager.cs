using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Terraria;
using TerrariaBot.ClientRuntime;
using TerrariaBot.Contracts;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// <summary>
/// Starts one genuine Terraria desktop client for the external-body path.
/// It deliberately does not simulate movement or physics. The adapter pipe is
/// kept open so order execution can drive real keys and read client telemetry.
/// </summary>
internal static class GenuineClientManager
{
    private sealed class RuntimeEntry
    {
        internal required string Name { get; init; }
        internal required string ConfigPath { get; init; }
        internal required string DiagnosticsLogPath { get; init; }
        internal required string LauncherLogPath { get; init; }
        internal required string LauncherFallbackLogPath { get; init; }
        internal required string AdapterLogPath { get; init; }
        internal required string AdapterBootstrapLogPath { get; init; }
        internal required string PipeName { get; init; }
        internal required Process Process { get; init; }
        internal required CancellationTokenSource ConnectCancellation { get; init; }
        internal Task? ConnectTask;
        internal AdapterPipeClient? Pipe;
        internal Exception? ConnectFailure;
        internal long LastTelemetryUtcTicks;
        internal long IpcConnectedUtcTicks;
        internal long FirstInWorldTelemetryUtcTicks;
        internal long ServerLoginConfirmedUtcTicks;
        internal int WorldSnapshots;
        internal int WorldDeltas;
        internal string? LatestTelemetryJson;
        internal readonly object InputGate = new();
        internal long LastInputUtcTicks;
        internal AdapterInput LastInput;
        internal int LastAimTileX = int.MinValue;
        internal int LastAimTileY = int.MinValue;
        internal bool InputSendRunning;
        internal bool HasPendingInput;
        internal AdapterInput PendingInput;
        internal int PendingHotbar;
        internal int? PendingAimTileX;
        internal int? PendingAimTileY;
        internal long LastHotbarOrderSeq = -1;
        internal int LastHotbarSlot = -1;
        internal long LastReportedOrderSeq = -1;
        internal long LastBrainReportUtcTicks;
        internal DateTime NextJumpUtc;
        internal bool JumpHeld;
        internal bool JumpAirborne;
        internal DateTime JumpStartedUtc;
        internal bool JumpArmed;
        internal List<SurfaceWaypoint>? Route;
        internal int RouteIndex;
        internal bool RoutePlanned;
        internal string RouteKind = "";
        internal Microsoft.Xna.Framework.Point RouteGoal = new(-1, -1);
        internal bool RouteApproach;
        internal bool RouteIntermediateSegment;
        internal bool RouteSegmentCheckpointRecorded;
        internal int RouteMapMinX;
        internal int RouteMapMinY;
        internal int RouteMapMaxX;
        internal int RouteMapMaxY;
        internal ulong RouteWorldFingerprint;
        internal long RouteLastFingerprintCheckUtcTicks;
        internal long RouteLastPlanUtcTicks;
        internal long RouteLastProgressUtcTicks;
        internal List<SurfaceRouteEdge>? RouteEdges;
        internal int RouteEdgeProgressIndex;
        internal long LastFrontierOutcomeOrderSeq = -1;
        internal float RouteLastProgressX;
        internal float RouteLastProgressY;
        internal int RouteProgressWaypointIndex = -1;
        internal float RouteBestWaypointDistance = float.PositiveInfinity;
        internal int RouteReplans;
        internal int RoutePlanFailures;
        internal ulong RouteSignature;
        internal readonly HashSet<ulong> FailedRouteSignatures = [];
        internal bool HasGroundedSample;
        internal bool LastGroundedSample;
        internal bool PendingSupportRecovery;
        internal bool JumpFlightObserved;
        internal GenuineRecoveryCause LastRecoveryCause;
        internal int RecoveryEventCount;
        internal bool RouteTerminalFailure;
        internal bool RecoveryGoalActive;
        internal Microsoft.Xna.Framework.Point RecoveryGoal;
        internal Microsoft.Xna.Framework.Point RecoveryBlockedGoal;
        internal DateTime DropPulseUntilUtc;
        internal DateTime NextDropUtc;
        internal long LastDriveDiagnosticUtcTicks;
        internal string LastDriveDiagnosticKey = "";
        internal string LastHitboxMismatch = "";
        internal bool HasClientPose;
        internal float LastClientPoseX;
        internal float LastClientPoseY;
        internal long LastClientPoseTelemetryUtcTicks;
        internal bool ServerPoseDesyncPaused;
        internal long ServerPoseDesyncSinceUtcTicks;
        internal long ServerPoseResyncedSinceUtcTicks;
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

        if (string.IsNullOrWhiteSpace(Config.GenuineClientLauncherPath) ||
            string.IsNullOrWhiteSpace(Config.GenuineClientGameDirectory))
        {
            Plugin.LogError("[genuine-client] set GenuineClientLauncherPath and GenuineClientGameDirectory in the plugin config.");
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

        if (!Config.AutoRegister && TShock.UserAccounts.GetUserAccountByName(name) == null)
        {
            Plugin.LogError($"[genuine-client] TShock account '{name}' does not exist and AutoRegister is disabled; create the account first or enable AutoRegister.");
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

            // TShock.SavePath may be relative (for example, "tshock"). Resolve it
            // while still in the server process working directory. ClientLauncher
            // runs from its own directory and would otherwise resolve this path
            // against C:\\TerrariaBot\\ClientRuntime, losing the generated config.
            string runtimeRoot = Path.GetFullPath(Path.Combine(TShock.SavePath, PluginName, "client-runtime"));
            string instanceDirectory = Path.Combine(runtimeRoot, Guid.NewGuid().ToString("N"));
            string configPath = Path.Combine(instanceDirectory, "adapter.json");
            string logPath = Path.Combine(instanceDirectory, "adapter.log");
            string diagnosticsLogPath = Path.Combine(instanceDirectory, "manager.log");
            string launcherLogPath = configPath + ".launcher.log";
            string attemptId = Path.GetFileName(instanceDirectory);
            string launcherFallbackLogPath = Path.Combine(Path.GetTempPath(), "TerrariaBot-" + attemptId + ".launcher.log");
            string adapterBootstrapLogPath = Path.Combine(Path.GetTempPath(), "TerrariaBot-" + attemptId + ".adapter-bootstrap.log");
            string pipeName = "TerrariaBot.Adapter." + Guid.NewGuid().ToString("N");
            string sessionId = Guid.NewGuid().ToString("N");
            Process? startedProcess = null;

            try
            {
                Directory.CreateDirectory(instanceDirectory);
                WriteRuntimeDiagnostic(diagnosticsLogPath,
                    $"start_requested name='{name}' launcherExists={File.Exists(launcherPath)} adapterExists={File.Exists(adapterPath)} gameExeExists={File.Exists(Path.Combine(gameDirectory, "Terraria.exe"))} pixelShaderExists={File.Exists(Path.Combine(gameDirectory, "Content", "PixelShader.xnb"))} launcher='{launcherPath}' gameDirectory='{gameDirectory}' fallbackLauncherLog='{launcherFallbackLogPath}' adapterBootstrapLog='{adapterBootstrapLogPath}'");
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
                    recreateCharacterOnFirstLaunch = true,
                    characterInitializationMarkerPath = Path.Combine(
                        runtimeRoot,
                        "characters",
                        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name))) + ".initialized"),
                    characterBackupDirectory = Path.Combine(runtimeRoot, "character-backups"),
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

                var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                process.Exited += (_, _) =>
                {
                    string exitCode;
                    try { exitCode = process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                    catch (Exception ex) { exitCode = "unavailable:" + ex.GetType().Name; }
                    WriteRuntimeDiagnostic(diagnosticsLogPath,
                        $"launcher_process_exited exitCode={exitCode} launcherLog={DescribeFile(launcherLogPath)} launcherFallbackLog={DescribeFile(launcherFallbackLogPath)} adapterLog={DescribeFile(logPath)} adapterBootstrapLog={DescribeFile(adapterBootstrapLogPath)} gamePidFile={DescribeFile(configPath + ".game.pid")}");
                };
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
                    DiagnosticsLogPath = diagnosticsLogPath,
                    LauncherLogPath = launcherLogPath,
                    LauncherFallbackLogPath = launcherFallbackLogPath,
                    AdapterLogPath = logPath,
                    AdapterBootstrapLogPath = adapterBootstrapLogPath,
                    PipeName = pipeName,
                    Process = process,
                    ConnectCancellation = new CancellationTokenSource()
                };
                Entries[name] = entry;
                entry.ConnectTask = ConnectPipeAsync(entry);
                WriteRuntimeDiagnostic(diagnosticsLogPath,
                    $"launcher_process_started pid={process.Id} processName='{process.ProcessName}'");
                Plugin.Log($"[genuine-client] started real Terraria process name='{name}' pid={process.Id} pipe='{pipeName}'. Physics and damage are handled by the genuine client.");
                return true;
            }
            catch (Exception ex)
            {
                WriteRuntimeDiagnostic(diagnosticsLogPath,
                    $"start_failed exceptionType={ex.GetType().FullName} message='{ex.Message}' launcherLog={DescribeFile(launcherLogPath)} adapterLog={DescribeFile(logPath)}");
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
                            {
                                long receivedAt = DateTime.UtcNow.Ticks;
                                entry.LastTelemetryUtcTicks = receivedAt;
                                entry.LatestTelemetryJson = frame.Payload.GetRawText();
                                if (ReadBool(frame.Payload, "inWorld") &&
                                    ReadBool(frame.Payload, "playerActive"))
                                    Interlocked.CompareExchange(ref entry.FirstInWorldTelemetryUtcTicks, receivedAt, 0);
                            }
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

            Volatile.Write(ref entry.IpcConnectedUtcTicks, DateTime.UtcNow.Ticks);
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

    /// <summary>
    /// Sends AI decisions to the genuine client. Terraria itself resolves movement,
    /// collisions, damage and knockback; this method only selects real input keys.
    /// </summary>
    internal static void Drive()
    {
        RuntimeEntry[] entries;
        lock (Gate) entries = Entries.Values.ToArray();
        foreach (RuntimeEntry entry in entries)
            DriveEntry(entry);
    }

    private static void DriveEntry(RuntimeEntry entry)
    {
        AdapterPipeClient? pipe;
        string? telemetryJson;
        long telemetryTicks;
        lock (Gate)
        {
            if (!Entries.TryGetValue(entry.Name, out RuntimeEntry? current) ||
                !ReferenceEquals(current, entry))
                return;
            pipe = entry.Pipe;
            telemetryJson = entry.LatestTelemetryJson;
            telemetryTicks = entry.LastTelemetryUtcTicks;
        }

        if (pipe == null || !pipe.IsConnected || string.IsNullOrWhiteSpace(telemetryJson))
            return;

        DateTime now = DateTime.UtcNow;
        // Never steer from a stale client snapshot. Release keys and wait for the
        // genuine Terraria simulation to report again.
        if (now.Ticks - telemetryTicks > TimeSpan.FromMilliseconds(500).Ticks)
        {
            QueueInput(entry, pipe, default, 0, null, null, now);
            return;
        }

        float clientX, clientY, clientVelocityX, clientVelocityY;
        int adapterWidth, adapterHeight;
        string adapterStatus;
        string adapterBlockReason;
        string adapterAppliedKeys;
        string adapterInputBlockers;
        string adapterMouseBlockers;
        int adapterInputMode;
        bool adapterCursorIsBusy;
        bool adapterTriggerLeft;
        bool adapterTriggerRight;
        bool adapterTriggerJump;
        bool adapterControlLeft;
        bool adapterControlRight;
        bool adapterControlJump;
        float adapterGravity;
        float adapterRunAcceleration;
        float adapterRunSlowdown;
        float adapterMaxRunSpeed;
        float adapterAccRunSpeed;
        float adapterJumpSpeed;
        int adapterJumpHeight;
        int adapterJumpCounter;
        bool adapterReleaseJump;
        bool adapterOnWrongGround;
        bool adapterSliding;
        bool adapterWet;
        bool adapterHoneyWet;
        bool adapterLavaWet;
        float adapterGravDir;
        try
        {
            using JsonDocument document = JsonDocument.Parse(telemetryJson);
            JsonElement root = document.RootElement;
            string clientName = root.TryGetProperty("playerName", out JsonElement nameValue)
                ? nameValue.GetString() ?? string.Empty
                : string.Empty;
            if (!string.Equals(clientName, entry.Name, StringComparison.OrdinalIgnoreCase) ||
                !ReadBool(root, "inWorld") || !ReadBool(root, "playerActive") || ReadBool(root, "dead"))
            {
                QueueInput(entry, pipe, default, 0, null, null, now);
                return;
            }

            clientX = ReadFloat(root, "x");
            clientY = ReadFloat(root, "y");
            clientVelocityX = ReadFloat(root, "vx");
            clientVelocityY = ReadFloat(root, "vy");
            adapterWidth = ReadInt(root, "width");
            adapterHeight = ReadInt(root, "height");
            adapterStatus = ReadString(root, "status");
            adapterBlockReason = ReadString(root, "blockReason");
            adapterAppliedKeys = ReadString(root, "appliedKeys");
            adapterInputBlockers = DescribeInputBlockers(root);
            adapterMouseBlockers = DescribeMouseBlockers(root);
            adapterInputMode = ReadInt(root, "inputMode");
            adapterCursorIsBusy = ReadBool(root, "cursorIsBusy");
            adapterTriggerLeft = ReadBool(root, "triggerLeft");
            adapterTriggerRight = ReadBool(root, "triggerRight");
            adapterTriggerJump = ReadBool(root, "triggerJump");
            adapterControlLeft = ReadBool(root, "controlLeft");
            adapterControlRight = ReadBool(root, "controlRight");
            adapterControlJump = ReadBool(root, "controlJump");
            adapterGravity = ReadFloat(root, "gravity");
            adapterRunAcceleration = ReadFloat(root, "runAcceleration");
            adapterRunSlowdown = ReadFloat(root, "runSlowdown");
            adapterMaxRunSpeed = ReadFloat(root, "maxRunSpeed");
            adapterAccRunSpeed = ReadFloat(root, "accRunSpeed");
            adapterJumpSpeed = ReadFloat(root, "jumpSpeed");
            adapterJumpHeight = ReadInt(root, "jumpHeight");
            adapterJumpCounter = ReadInt(root, "jumpCounter");
            adapterReleaseJump = ReadBool(root, "releaseJump");
            adapterOnWrongGround = ReadBool(root, "onWrongGround");
            adapterSliding = ReadBool(root, "sliding");
            adapterWet = ReadBool(root, "wet");
            adapterHoneyWet = ReadBool(root, "honeyWet");
            adapterLavaWet = ReadBool(root, "lavaWet");
            adapterGravDir = ReadFloat(root, "gravDir");
            if (!float.IsFinite(clientX) || !float.IsFinite(clientY) ||
                !float.IsFinite(clientVelocityX) || !float.IsFinite(clientVelocityY) ||
                adapterWidth <= 0 || adapterHeight <= 0)
            {
                QueueInput(entry, pipe, default, 0, null, null, now);
                Plugin.LogError($"[genuine-client] invalid motion telemetry name='{entry.Name}'; all managed keys released.");
                return;
            }
        }
        catch (JsonException ex)
        {
            Plugin.LogError($"[genuine-client] invalid telemetry name='{entry.Name}'.", ex);
            QueueInput(entry, pipe, default, 0, null, null, now);
            return;
        }

        TSPlayer? connectedServerPlayer = TShock.Players.FirstOrDefault(p =>
            p != null && p.Active &&
            string.Equals(p.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
        if (connectedServerPlayer == null || !connectedServerPlayer.IsLoggedIn)
        {
            QueueInput(entry, pipe, default, 0, null, null, now);
            return;
        }
        Volatile.Write(ref entry.ServerLoginConfirmedUtcTicks, now.Ticks);
        Player? body = connectedServerPlayer.TPlayer;
        if (body == null || !body.active || body.dead)
        {
            QueueInput(entry, pipe, default, 0, null, null, now);
            return;
        }

        // Navigation uses the genuine local player's physical hitbox. Never
        // continue steering from a server proxy whose body dimensions disagree.
        if (adapterWidth != body.width || adapterHeight != body.height)
        {
            string mismatch = $"client={adapterWidth}x{adapterHeight} server={body.width}x{body.height}";
            if (!string.Equals(entry.LastHitboxMismatch, mismatch, StringComparison.Ordinal))
            {
                Plugin.LogError($"[genuine-client] hitbox mismatch name='{entry.Name}': {mismatch}; movement input released until dimensions match.");
                entry.LastHitboxMismatch = mismatch;
            }
            QueueInput(entry, pipe, default, 0, null, null, now);
            return;
        }
        if (entry.LastHitboxMismatch.Length > 0)
        {
            Plugin.Log($"[genuine-client] hitbox dimensions synchronized again name='{entry.Name}' size={adapterWidth}x{adapterHeight}.");
            entry.LastHitboxMismatch = "";
        }

        // Movement stays local-authoritative only while the server proxy tracks
        // the same pose. On a sustained large divergence (usually a lag spike),
        // release all input until the server catches up, then discard the old route.
        float serverPoseDeltaPixels = GenuineClientSteering.GetServerClientPoseDistance(
            clientX, clientY, body.position.X, body.position.Y);
        if (!UpdateServerClientPoseSync(entry, serverPoseDeltaPixels, now))
        {
            QueueInput(entry, pipe, default, 0, null, null, now);
            return;
        }

        // The server Player remains authoritative for tiles, NPCs and account
        // state. Position, velocity, grounding and braking come from the genuine
        // client's own post-physics telemetry to avoid network-lag steering.
        bool poseDiscontinuity = false;
        float previousClientPoseX = entry.LastClientPoseX;
        float previousClientPoseY = entry.LastClientPoseY;
        double poseTelemetryGapSeconds = 0d;
        if (entry.HasClientPose)
        {
            poseTelemetryGapSeconds = Math.Max(0d,
                (telemetryTicks - entry.LastClientPoseTelemetryUtcTicks) /
                (double)TimeSpan.TicksPerSecond);
            poseDiscontinuity = GenuineClientSteering.IsPositionDiscontinuity(
                previousClientPoseX, previousClientPoseY,
                clientX, clientY, poseTelemetryGapSeconds);
        }

        entry.HasClientPose = true;
        entry.LastClientPoseX = clientX;
        entry.LastClientPoseY = clientY;
        entry.LastClientPoseTelemetryUtcTicks = telemetryTicks;

        if (poseDiscontinuity)
        {
            entry.Route = null;
            entry.RouteIndex = 0;
            entry.RoutePlanned = false;
            entry.RouteIntermediateSegment = false;
            entry.RouteTerminalFailure = false;
            entry.RoutePlanFailures = 0;
            entry.RouteReplans = 0;
            entry.RouteSignature = 0UL;
            entry.FailedRouteSignatures.Clear();
            entry.HasGroundedSample = false;
            entry.LastGroundedSample = false;
            entry.JumpFlightObserved = false;
            entry.LastRecoveryCause = GenuineRecoveryCause.None;
            entry.RecoveryEventCount = 0;
            entry.RecoveryGoalActive = false;
            entry.RouteWorldFingerprint = 0UL;
            entry.RouteLastFingerprintCheckUtcTicks = 0;
            entry.JumpHeld = false;
            entry.JumpAirborne = false;
            entry.JumpStartedUtc = DateTime.MinValue;
            entry.JumpArmed = false;
            entry.NextJumpUtc = now;
            entry.DropPulseUntilUtc = DateTime.MinValue;
            entry.NextDropUtc = DateTime.MinValue;
            float poseDeltaX = clientX - previousClientPoseX;
            float poseDeltaY = clientY - previousClientPoseY;
            Plugin.Log($"[genuine-client] player pose discontinuity; discarded stale route and will plan from new telemetry name='{entry.Name}' previous=({previousClientPoseX:0.0},{previousClientPoseY:0.0}) current=({clientX:0.0},{clientY:0.0}) delta=({poseDeltaX:0.0},{poseDeltaY:0.0}) telemetryGapMs={poseTelemetryGapSeconds * 1000d:0}");
        }

        float clientCenterX = clientX + body.width * 0.5f;
        float clientCenterY = clientY + body.height * 0.5f;
        float clientFeetY = clientY + body.height;

        // A full vanilla input gate means the client deliberately ignored every
        // managed key. Pause route progress rather than treating UI time as a stall.
        // Partial use-item blocking is intentionally excluded: movement is still valid.
        if (GenuineClientSteering.IsAdapterInputBlocked(adapterStatus))
        {
            entry.RouteLastProgressUtcTicks = now.Ticks;
            entry.RouteLastProgressX = clientCenterX;
            entry.RouteLastProgressY = clientCenterY;
            entry.DropPulseUntilUtc = DateTime.MinValue;
            entry.NextDropUtc = DateTime.MinValue;
            entry.HasGroundedSample = false;
            entry.JumpFlightObserved = false;
            QueueInput(entry, pipe, default, 0, null, null, now);
            return;
        }

        BrainOrderEnvelope order = BrainHttp.CurrentOrder(entry.Name);
        if (order.ContractVersion != BrainContract.CurrentVersion ||
            order.Seq <= 0 ||
            string.Equals(order.Kind, "idle", StringComparison.OrdinalIgnoreCase) ||
            (order.HasTtl && order.TtlTicks <= 0))
        {
            entry.HasGroundedSample = false;
            entry.JumpFlightObserved = false;
            QueueInput(entry, pipe, default, 0, null, null, now);
            if (order.Seq > 0 && order.HasTtl && order.TtlTicks <= 0)
                ReportOrder(entry, order, "expired", "idle", true, body, clientX, clientY, now);
            return;
        }

        if (order.Seq != entry.LastReportedOrderSeq)
        {
            entry.RouteReplans = 0;
            entry.RoutePlanFailures = 0;
            entry.RouteSignature = 0UL;
            entry.FailedRouteSignatures.Clear();
            entry.LastRecoveryCause = GenuineRecoveryCause.None;
            entry.HasGroundedSample = false;
            entry.JumpFlightObserved = false;
            entry.RouteTerminalFailure = false;
            entry.RoutePlanned = false;
            entry.RecoveryGoalActive = false;
        }

        AdapterInput input;
        int? aimX = null;
        int? aimY = null;
        int hotbar = 0;
        string state;
        string action;
        bool done = false;

        if (order.Kind == "rest")
        {
            input = default;
            state = "idle";
            action = "resting";
        }
        else if (order.Kind == "jump")
        {
            input = new AdapterInput(Jump: true);
            state = "moving";
            action = "jumping";
        }
        else if (order.Kind is "goto" or "explore")
        {
            var target = new Microsoft.Xna.Framework.Point(order.X, order.Y);
            float dx = order.X * 16f + 8f - clientCenterX;
            float dy = order.Y * 16f + 8f - clientCenterY;
            done = Math.Abs(dx) <= 28f && Math.Abs(dy) <= 40f;
            if (done)
                NeedsDriver.ClearNavigationBlocked(entry.Name, order.X, order.Y);
            string tripWorldKey = NavigationLearning.WorldKey(
                Main.worldName, Main.maxTilesX, Main.maxTilesY);
            if (done)
            {
                entry.HasGroundedSample = false;
                entry.JumpFlightObserved = false;
            }
            else
            {
                NavigationLearning.BeginOrResumeTrip(
                    entry.Name, tripWorldKey, order.Kind,
                    order.X, order.Y, order.Seq,
                    clientCenterX, clientFeetY);
                NavigationLearning.RecordTripObservation(
                    entry.Name, tripWorldKey, order.Seq,
                    clientCenterX, clientFeetY);
            }

            AdapterInput routeInput = default;
            bool routeArrived = false;
            bool routeOk = done || TryFollowRoute(
                entry, body, clientX, clientY, clientVelocityX, clientVelocityY,
                order.Kind, target, approach: false, horizontalStopDistance: 20f,
                now, out routeInput, out routeArrived);
            bool terminalBlock = !done && !routeArrived && entry.RouteTerminalFailure;
            done |= routeArrived || terminalBlock;
            if (routeArrived || (done && !terminalBlock))
                NeedsDriver.ClearNavigationBlocked(entry.Name, order.X, order.Y);
            input = done ? default : routeOk ? routeInput : default;
            state = routeArrived ? "done" : terminalBlock ? "blocked" :
                done ? "done" : routeOk
                    ? (input.Left || input.Right || input.Jump ? "moving" : "acting")
                    : "blocked";
            action = done ? "idle" : "walking";

            if (done && string.Equals(state, "done", StringComparison.OrdinalIgnoreCase))
            {
                if (NavigationLearning.TryGetTripProgress(
                        entry.Name, tripWorldKey, out NavigationTripProgress tripProgress) &&
                    !tripProgress.IsCompleted &&
                    tripProgress.TargetX == order.X && tripProgress.TargetY == order.Y &&
                    string.Equals(tripProgress.OrderKind, order.Kind, StringComparison.OrdinalIgnoreCase))
                {
                    NavigationLearning.BeginOrResumeTrip(
                        entry.Name, tripWorldKey, order.Kind,
                        order.X, order.Y, order.Seq,
                        clientCenterX, clientFeetY);
                    NavigationLearning.CompleteTrip(entry.Name, tripWorldKey, order.Seq);
                }
            }
            else if (string.Equals(state, "blocked", StringComparison.OrdinalIgnoreCase))
            {
                NavigationLearning.MarkTripBlocked(entry.Name, tripWorldKey, order.Seq);
            }
        }
        else if (order.Kind is "fight" or "attack")
        {
            if (!TryReadFightTarget(order.Arg, out int npcSlot, out int npcType, out int weaponSlot) ||
                Main.npc == null || npcSlot < 0 || npcSlot >= Main.npc.Length)
            {
                input = default;
                state = "failed";
                action = "idle";
                done = true;
            }
            else
            {
                NPC npc = Main.npc[npcSlot];
                if (!NeedsDriver.IsValidCombatNpc(npc) || npc.type != npcType)
                {
                    input = default;
                    state = "done";
                    action = "idle";
                    done = true;
                }
                else
                {
                    float dx = npc.Center.X - clientCenterX;
                    float dy = npc.Center.Y - clientCenterY;
                    bool inRange = Math.Abs(dx) <= 420f && Math.Abs(dy) <= 280f;
                    if (inRange)
                    {
                        NeedsDriver.ClearNavigationBlocked(
                            entry.Name,
                            (int)Math.Floor(npc.Center.X / 16f),
                            (int)Math.Floor(npc.Center.Y / 16f));
                        entry.HasGroundedSample = false;
                        entry.JumpFlightObserved = false;
                    }
                    AdapterInput routeInput = default;
                    bool routeOk = inRange || TryFollowRoute(
                        entry, body, clientX, clientY, clientVelocityX, clientVelocityY,
                        "fight", new Microsoft.Xna.Framework.Point(
                            (int)Math.Floor(npc.Center.X / 16f),
                            (int)Math.Floor(npc.Center.Y / 16f)),
                        approach: false, horizontalStopDistance: 170f,
                        now, out routeInput, out _);

                    bool terminalBlock = !inRange && entry.RouteTerminalFailure;
                    done = terminalBlock;
                    input = inRange || terminalBlock ? default : routeOk ? routeInput : default;
                    input = input with { UseItem = inRange };
                    aimX = (int)Math.Floor(npc.Center.X / 16f);
                    aimY = (int)Math.Floor(npc.Center.Y / 16f);
                    if (GenuineClientSteering.ShouldSelectHotbar(
                        entry.LastHotbarOrderSeq, entry.LastHotbarSlot, order.Seq, weaponSlot))
                        hotbar = weaponSlot + 1;
                    state = inRange ? "acting" : terminalBlock ? "blocked" : routeOk ? "moving" : "blocked";
                    action = inRange ? "fighting" : terminalBlock ? "blocked" : "walking";
                }
            }
        }
        else if (order.Kind is "mine" or "gather")
        {
            if (!TryReadGatherTool(order.Arg, out int toolSlot) ||
                !WorldGen.InWorld(order.X, order.Y, 2))
            {
                input = default;
                state = "failed";
                action = "idle";
                done = true;
            }
            else
            {
                ITile? tile = Main.tile[order.X, order.Y];
                if (tile == null || !tile.active())
                {
                    input = default;
                    state = "done";
                    action = "idle";
                    done = true;
                }
                else
                {
                    int toolTileBoost = 0;
                    if (body.inventory != null && toolSlot < body.inventory.Length)
                    {
                        Item? gatherTool = body.inventory[toolSlot];
                        if (gatherTool != null && !gatherTool.IsAir)
                            toolTileBoost = gatherTool.tileBoost;
                    }

                    bool inReach = TileReachMath.IsInTileInteractionRange(
                        clientX, clientY, body.width, body.height,
                        order.X, order.Y,
                        Player.tileRangeX, Player.tileRangeY,
                        toolTileBoost);
                    if (inReach)
                    {
                        entry.HasGroundedSample = false;
                        entry.JumpFlightObserved = false;
                    }
                    AdapterInput routeInput = default;
                    bool routeOk = inReach || TryFollowRoute(
                        entry, body, clientX, clientY, clientVelocityX, clientVelocityY,
                        "gather", new Microsoft.Xna.Framework.Point(order.X, order.Y),
                        approach: true, horizontalStopDistance: 88f,
                        now, out routeInput, out _,
                        interactionTileBoost: toolTileBoost);
                    bool terminalBlock = !inReach && entry.RouteTerminalFailure;
                    done = terminalBlock;
                    input = inReach || terminalBlock ? default : routeOk ? routeInput : default;
                    input = input with { UseItem = inReach };
                    aimX = order.X;
                    aimY = order.Y;
                    if (GenuineClientSteering.ShouldSelectHotbar(
                        entry.LastHotbarOrderSeq, entry.LastHotbarSlot, order.Seq, toolSlot))
                        hotbar = toolSlot + 1;
                    state = inReach ? "acting" : terminalBlock ? "blocked" : routeOk ? "moving" : "blocked";
                    action = inReach ? "mining" : terminalBlock ? "blocked" : "walking";
                }
            }
        }
        else
        {
            input = default;
            state = "failed";
            action = "idle";
            done = true;
        }

        if (order.Kind == "explore" &&
            entry.LastFrontierOutcomeOrderSeq != order.Seq &&
            (done || string.Equals(state, "blocked", StringComparison.OrdinalIgnoreCase)))
        {
            string worldKey = NavigationLearning.WorldKey(
                Main.worldName, Main.maxTilesX, Main.maxTilesY);
            if (done && string.Equals(state, "done", StringComparison.OrdinalIgnoreCase))
                NavigationLearning.RecordFrontierVisited(entry.Name, worldKey, order.X, order.Y);
            else if (string.Equals(state, "blocked", StringComparison.OrdinalIgnoreCase))
                NavigationLearning.RecordFrontierFailure(entry.Name, worldKey, order.X, order.Y);

            // Orders may remain visible to the controller until the brain
            // acknowledges completion. An exploration result must be learned once.
            entry.LastFrontierOutcomeOrderSeq = order.Seq;
        }

        LogDriveDiagnostics(
            entry, order, input, body,
            clientX, clientY, clientVelocityX, clientVelocityY,
            adapterStatus, adapterBlockReason, adapterAppliedKeys, adapterInputBlockers,
            adapterMouseBlockers, adapterInputMode, adapterCursorIsBusy,
            adapterTriggerLeft, adapterTriggerRight, adapterTriggerJump,
            adapterControlLeft, adapterControlRight, adapterControlJump,
            adapterGravity, adapterRunAcceleration, adapterRunSlowdown,
            adapterMaxRunSpeed, adapterAccRunSpeed, adapterJumpSpeed,
            adapterJumpHeight, adapterJumpCounter, adapterReleaseJump,
            adapterOnWrongGround, adapterSliding,
            adapterWet, adapterHoneyWet, adapterLavaWet, adapterGravDir, now);

        if (QueueInput(entry, pipe, input, hotbar, aimX, aimY, now) && hotbar > 0)
        {
            entry.LastHotbarOrderSeq = order.Seq;
            entry.LastHotbarSlot = hotbar - 1;
        }

        if (order.Seq != entry.LastReportedOrderSeq ||
            now.Ticks - entry.LastBrainReportUtcTicks >= TimeSpan.FromMilliseconds(250).Ticks)
            ReportOrder(entry, order, state, action, done, body, clientX, clientY, now);
    }

    private static bool UpdateServerClientPoseSync(
        RuntimeEntry entry,
        float serverPoseDeltaPixels,
        DateTime now)
    {
        bool desynchronized = GenuineClientSteering.IsServerClientPoseDesynchronized(
            serverPoseDeltaPixels, entry.ServerPoseDesyncPaused);

        if (!entry.ServerPoseDesyncPaused)
        {
            if (!desynchronized)
            {
                entry.ServerPoseDesyncSinceUtcTicks = 0;
                return true;
            }

            if (entry.ServerPoseDesyncSinceUtcTicks == 0)
                entry.ServerPoseDesyncSinceUtcTicks = now.Ticks;

            if (now.Ticks - entry.ServerPoseDesyncSinceUtcTicks <
                TimeSpan.FromMilliseconds(350).Ticks)
                return true;

            entry.ServerPoseDesyncPaused = true;
            entry.ServerPoseResyncedSinceUtcTicks = 0;
            Plugin.Log(
                $"[genuine-client] server/client pose desync; releasing input name='{entry.Name}' " +
                $"delta={serverPoseDeltaPixels:0.0}px pauseAt={GenuineClientSteering.ServerPoseDesyncPauseDistancePixels:0}px");
            return false;
        }

        if (desynchronized)
        {
            entry.ServerPoseResyncedSinceUtcTicks = 0;
            return false;
        }

        if (entry.ServerPoseResyncedSinceUtcTicks == 0)
            entry.ServerPoseResyncedSinceUtcTicks = now.Ticks;

        if (now.Ticks - entry.ServerPoseResyncedSinceUtcTicks <
            TimeSpan.FromMilliseconds(500).Ticks)
            return false;

        entry.ServerPoseDesyncPaused = false;
        entry.ServerPoseDesyncSinceUtcTicks = 0;
        entry.ServerPoseResyncedSinceUtcTicks = 0;
        ResetRouteAfterServerResync(entry);
        Plugin.Log(
            $"[genuine-client] server/client pose synchronized; replanning from client pose name='{entry.Name}' " +
            $"delta={serverPoseDeltaPixels:0.0}px");
        return true;
    }

    private static void ResetRouteAfterServerResync(RuntimeEntry entry)
    {
        entry.Route = null;
        entry.RouteEdges = null;
        entry.RouteIndex = 0;
        entry.RouteEdgeProgressIndex = 0;
        entry.RouteProgressWaypointIndex = -1;
        entry.RoutePlanned = false;
        entry.RouteIntermediateSegment = false;
        entry.RouteSegmentCheckpointRecorded = false;
        entry.RouteTerminalFailure = false;
        entry.RoutePlanFailures = 0;
        entry.RouteReplans = 0;
        entry.RouteSignature = 0UL;
        entry.FailedRouteSignatures.Clear();
        entry.HasGroundedSample = false;
        entry.LastGroundedSample = false;
        entry.PendingSupportRecovery = false;
        entry.JumpFlightObserved = false;
        entry.JumpHeld = false;
        entry.JumpAirborne = false;
        entry.JumpStartedUtc = DateTime.MinValue;
        entry.JumpArmed = false;
        entry.NextJumpUtc = DateTime.UtcNow;
        entry.DropPulseUntilUtc = DateTime.MinValue;
        entry.NextDropUtc = DateTime.MinValue;
        entry.RecoveryGoalActive = false;
        entry.LastRecoveryCause = GenuineRecoveryCause.None;
    }

    private static bool TryFollowRoute(
        RuntimeEntry entry,
        Player player,
        float clientX,
        float clientY,
        float clientVelocityX,
        float clientVelocityY,
        string kind,
        Microsoft.Xna.Framework.Point target,
        bool approach,
        float horizontalStopDistance,
        DateTime now,
        out AdapterInput input,
        out bool arrived,
        int interactionTileBoost = 0)
    {
        input = default;
        arrived = false;
        if (entry.RecoveryGoalActive)
        {
            kind = "recovery";
            target = entry.RecoveryGoal;
            approach = false;
            interactionTileBoost = 0;
            horizontalStopDistance = 20f;
        }

        float clientCenterX = clientX + player.width * 0.5f;
        float clientCenterY = clientY + player.height * 0.5f;
        float clientFeetY = clientY + player.height;

        bool targetChanged = !entry.RoutePlanned ||
            !string.Equals(entry.RouteKind, kind, StringComparison.OrdinalIgnoreCase) ||
            entry.RouteApproach != approach ||
            Math.Abs(entry.RouteGoal.X - target.X) + Math.Abs(entry.RouteGoal.Y - target.Y) >= (kind == "fight" ? 3 : 1);

        if (targetChanged)
        {
            entry.RouteReplans = 0;
            entry.RoutePlanFailures = 0;
            entry.RouteSignature = 0UL;
            entry.FailedRouteSignatures.Clear();
            entry.HasGroundedSample = false;
            entry.JumpFlightObserved = false;
            entry.PendingSupportRecovery = false;
            entry.LastRecoveryCause = GenuineRecoveryCause.None;
            entry.RouteTerminalFailure = false;
            PlanRoute(entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
                kind, target, approach, now,
                    interactionTileBoost: interactionTileBoost);
        }
        else if (!entry.RouteTerminalFailure &&
                 entry.Route == null &&
                 now.Ticks - entry.RouteLastPlanUtcTicks > TimeSpan.FromSeconds(2).Ticks)
        {
            PlanRoute(entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
                kind, target, approach, now,
                    interactionTileBoost: interactionTileBoost);
        }

        if (entry.RouteTerminalFailure || entry.Route == null)
        {
            entry.HasGroundedSample = false;
            entry.JumpFlightObserved = false;
            // Once a recovery has physically reached its safe surface, the
            // original route is terminally blocked. Do not start another safe-
            // surface recovery on every subsequent tick; that creates an endless
            // walk between remembered nearby surfaces.
            // A missing route on the first planning pass is a destination/
            // geometry failure, not a character-safety event. Do not walk the bot
            // backwards to an old safe spot just because the requested target is
            // unreachable from the current start. Tactical recovery remains
            // available after observed movement/recovery failures.
            bool hasRecoveryFailureEvidence =
                entry.RouteReplans > 0 ||
                entry.RecoveryEventCount > 0 ||
                entry.LastRecoveryCause != GenuineRecoveryCause.None;
            if (!entry.RouteTerminalFailure &&
                hasRecoveryFailureEvidence &&
                !entry.RecoveryGoalActive &&
                TryStartSafeRecovery(entry, player, clientX, clientY,
                    clientVelocityX, clientVelocityY, target, now))
                return false;
            return false;
        }

        // Detect tile/liquid/shape/door changes inside this exact route-planning
        // snapshot. Rebuild from the live client pose before steering into stale geometry.
        if (now.Ticks - entry.RouteLastFingerprintCheckUtcTicks >= TimeSpan.FromSeconds(2).Ticks)
        {
            entry.RouteLastFingerprintCheckUtcTicks = now.Ticks;
            if (SurfaceNavigator.HasWorldChanged(
                entry.RouteMapMinX, entry.RouteMapMinY,
                entry.RouteMapMaxX, entry.RouteMapMaxY,
                entry.RouteWorldFingerprint))
            {
                Plugin.Log($"[genuine-client] navigation terrain changed; replanning name='{entry.Name}' kind='{kind}' target=({target.X},{target.Y})");
                PlanRoute(entry, player, clientX, clientY,
                    clientVelocityX, clientVelocityY, kind, target, approach, now,
                    interactionTileBoost: interactionTileBoost);
                if (entry.RouteTerminalFailure || entry.Route == null)
                {
                    if (!entry.RecoveryGoalActive &&
                        TryStartSafeRecovery(entry, player, clientX, clientY,
                            clientVelocityX, clientVelocityY, target, now))
                        return false;
                    return false;
                }
            }
        }

        // Recovery observations are built only from consecutive live client poses.
        // Paused input and target changes invalidate the previous sample, so UI time
        // and unrelated orders cannot be mistaken for lost support or a failed jump.
        bool groundedNow = IsGrounded(player, clientX, clientY, clientVelocityY);
        bool previouslyGrounded = entry.HasGroundedSample && entry.LastGroundedSample;
        entry.HasGroundedSample = true;
        entry.LastGroundedSample = groundedNow;

        if (entry.RouteIndex < entry.Route.Count)
        {
            SurfaceWaypoint activeWaypoint = entry.Route[entry.RouteIndex];
            float waypointCenterY = activeWaypoint.FootY - player.height * 0.5f;
            float waypointDx = activeWaypoint.CenterX - clientCenterX;
            bool lowerWalkDeparture = activeWaypoint.MoveKind == SurfaceMoveKind.Walk &&
                GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
                    walkWaypoint: true,
                    grounded: groundedNow || previouslyGrounded,
                    currentCenterY: clientCenterY,
                    targetCenterY: waypointCenterY,
                    horizontalDelta: waypointDx);
            // A Jump waypoint does not make every support loss expected. Only
            // an observed upward take-off confirms that the planned jump began;
            // walking off the edge while Jump is merely requested is a failure.
            if (activeWaypoint.MoveKind == SurfaceMoveKind.Jump &&
                !groundedNow &&
                clientVelocityY < -0.15f &&
                (entry.JumpHeld || entry.JumpAirborne))
                entry.JumpFlightObserved = true;

            bool expectedSupportLoss =
                (activeWaypoint.MoveKind == SurfaceMoveKind.Jump && entry.JumpFlightObserved) ||
                activeWaypoint.MoveKind is SurfaceMoveKind.Fall or
                    SurfaceMoveKind.DropThrough or SurfaceMoveKind.Climb ||
                lowerWalkDeparture;

            bool unexpectedJumpLanding = GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: activeWaypoint.MoveKind == SurfaceMoveKind.Jump,
                jumpWasAirborne: entry.JumpFlightObserved,
                grounded: groundedNow,
                currentCenterX: clientCenterX,
                currentFootY: clientFeetY,
                targetCenterX: activeWaypoint.CenterX,
                targetFootY: activeWaypoint.FootY);

            if (entry.RouteIndex != entry.RouteProgressWaypointIndex)
            {
                entry.RouteProgressWaypointIndex = entry.RouteIndex;
                entry.RouteBestWaypointDistance = GetRouteWaypointDistance(
                    activeWaypoint, clientCenterX, clientCenterY, player.height);
                entry.RouteLastProgressUtcTicks = now.Ticks;
            }
            else
            {
                float observedWaypointDistance = GetRouteWaypointDistance(
                    activeWaypoint, clientCenterX, clientCenterY, player.height);
                if (GenuineClientSteering.IsMeaningfulWaypointProgress(
                    entry.RouteBestWaypointDistance, observedWaypointDistance))
                {
                    entry.RouteBestWaypointDistance = observedWaypointDistance;
                    entry.RouteLastProgressUtcTicks = now.Ticks;
                    entry.RouteLastProgressX = clientCenterX;
                    entry.RouteLastProgressY = clientCenterY;
                }
            }

            // Capture progress time only after refreshing it from this same live
            // observation; otherwise a just-completed move could be classified as stale.
            DateTime lastProgressUtc = entry.RouteLastProgressUtcTicks > 0
                ? new DateTime(entry.RouteLastProgressUtcTicks, DateTimeKind.Utc)
                : DateTime.MinValue;
            GenuineRecoveryCause recoveryCause = GenuineClientSteering.DetectRecoveryCause(
                new GenuineRecoveryObservation(
                    MovementExpected: entry.RouteIndex < entry.Route.Count,
                    AdapterBlocked: false,
                    PreviouslyGrounded: previouslyGrounded,
                    Grounded: groundedNow,
                    ExpectedSupportLoss: expectedSupportLoss,
                    JumpWaypoint: activeWaypoint.MoveKind == SurfaceMoveKind.Jump,
                    JumpHeld: entry.JumpHeld,
                    JumpAirborne: entry.JumpFlightObserved,
                    JumpStartedUtc: entry.JumpStartedUtc,
                    LastProgressUtc: lastProgressUtc,
                    Now: now,
                    UnexpectedJumpLanding: unexpectedJumpLanding));

            // Do not ask the surface graph to plan from a transient unsupported
            // pose. Keep the existing airborne steering until Terraria lands the
            // player; then replan once from a real supported stance.
            if (entry.PendingSupportRecovery && groundedNow)
            {
                entry.PendingSupportRecovery = false;
                recoveryCause = GenuineRecoveryCause.UnexpectedSupportLoss;
            }
            else if (recoveryCause == GenuineRecoveryCause.UnexpectedSupportLoss && !groundedNow)
            {
                entry.PendingSupportRecovery = true;
                recoveryCause = GenuineRecoveryCause.None;
            }

            if (recoveryCause != GenuineRecoveryCause.None &&
                !TryRecoverFromRouteFailure(
                    entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
                    kind, target, approach, now, recoveryCause))
                return false;
        }

        // Consume waypoints by physical position, not by tile-center proximity.
        // Run-up waypoints require grounded arrival; jump/fall/drop waypoints are
        // consumed only after the actual client reaches their landing envelope.
        for (int consumed = 0; consumed < 3 && entry.RouteIndex < entry.Route.Count; consumed++)
        {
            SurfaceWaypoint waypoint = entry.Route[entry.RouteIndex];
            float dx = waypoint.CenterX - clientCenterX;
            float dy = waypoint.FootY - clientFeetY;
            float horizontalTolerance = waypoint.MoveKind switch
            {
                SurfaceMoveKind.RunUpStart => 6f,
                SurfaceMoveKind.RunUp => 10f,
                SurfaceMoveKind.Takeoff => 6f,
                SurfaceMoveKind.Climb => GenuineClientSteering.ClimbHorizontalArrivalTolerance,
                _ => GenuineClientSteering.WaypointHorizontalArrivalTolerance
            };
            float verticalTolerance = waypoint.MoveKind is SurfaceMoveKind.Jump or SurfaceMoveKind.Fall or SurfaceMoveKind.DropThrough
                ? 12f : 8f;

            bool reached = Math.Abs(dx) <= horizontalTolerance &&
                           Math.Abs(dy) <= verticalTolerance;
            bool groundedAtWaypoint = IsGrounded(
                player, clientX, clientY, clientVelocityY);
            if (waypoint.MoveKind == SurfaceMoveKind.RunUp)
            {
                int launchDirection = entry.RouteIndex + 1 < entry.Route.Count &&
                                      entry.Route[entry.RouteIndex + 1].MoveKind == SurfaceMoveKind.Jump
                    ? Math.Sign(entry.Route[entry.RouteIndex + 1].CenterX - waypoint.CenterX)
                    : Math.Sign(dx);
                reached = GenuineClientSteering.IsRunUpReady(
                    dx, dy, clientVelocityX, launchDirection, groundedAtWaypoint,
                    waypoint.MinimumLaunchSpeed > 0f
                        ? waypoint.MinimumLaunchSpeed
                        : GenuineClientSteering.MinimumRunUpLaunchSpeed);
            }
            else if (waypoint.MoveKind == SurfaceMoveKind.RunUpStart)
            {
                reached = GenuineClientSteering.IsRunUpStartReady(
                    dx, dy, groundedAtWaypoint);
            }
            else if (waypoint.MoveKind == SurfaceMoveKind.Takeoff)
            {
                reached = GenuineClientSteering.IsTakeoffReady(
                    dx, dy, groundedAtWaypoint,
                    onRope: SurfaceNavigator.IsPlayerOnRope(player, clientX, clientY));
            }
            if (waypoint.MoveKind is SurfaceMoveKind.Jump or SurfaceMoveKind.Fall or SurfaceMoveKind.DropThrough)
                reached &= IsGrounded(player, clientX, clientY, clientVelocityY);
            if (waypoint.MoveKind == SurfaceMoveKind.Climb)
                reached &= Math.Abs(clientVelocityY) < 1.5f || Math.Abs(dy) <= 8f;
            if (!reached)
                break;

            if (waypoint.MoveKind is not (SurfaceMoveKind.RunUpStart or SurfaceMoveKind.RunUp or SurfaceMoveKind.Takeoff))
            {
                string worldKey = NavigationLearning.WorldKey(
                    Main.worldName, Main.maxTilesX, Main.maxTilesY);
                if (TryGetWaypointTransitionIndex(
                    entry.RouteEdges, waypoint, entry.RouteEdgeProgressIndex,
                    out int completedEdgeIndex))
                {
                    for (int edgeIndex = entry.RouteEdgeProgressIndex;
                         edgeIndex <= completedEdgeIndex;
                         edgeIndex++)
                    {
                        SurfaceRouteEdge transition = entry.RouteEdges![edgeIndex];
                        NavigationLearning.RecordTransitionOutcome(
                            entry.Name, worldKey,
                            transition.FromCenterX, transition.FromFootY,
                            transition.ToCenterX, transition.ToFootY,
                            transition.MoveKind.ToString(), success: true);
                        Plugin.Log(
                            $"[genuine-client] engine-edge result=observed-success oracle=live-client " +
                            $"kind={transition.MoveKind} engineCandidate={transition.RequiresEngineConfirmation} " +
                            $"from=({transition.FromCenterX:0.0},{transition.FromFootY:0.0}) " +
                            $"graphTarget=({transition.ToCenterX:0.0},{transition.ToFootY:0.0}) " +
                            $"landingContact=({transition.EffectiveLandingCenterX:0.0},{transition.EffectiveLandingFootY:0.0}) " +
                            $"actual=({clientCenterX:0.0},{clientFeetY:0.0}) " +
                            $"velocity=({clientVelocityX:0.00},{clientVelocityY:0.00}) " +
                            $"route={entry.RouteSignature:X16} edge={edgeIndex}");
                    }

                    entry.RouteEdgeProgressIndex = completedEdgeIndex + 1;
                }

                NavigationLearning.RecordLandingOutcome(
                    entry.Name, worldKey,
                    waypoint.CenterX, waypoint.FootY, waypoint.MoveKind.ToString(),
                    success: true,
                    grounded: IsGrounded(player, clientX, clientY, clientVelocityY));
            }

            if (kind is "goto" or "explore")
            {
                NavigationLearning.RecordTripObservation(
                    entry.Name,
                    NavigationLearning.WorldKey(Main.worldName, Main.maxTilesX, Main.maxTilesY),
                    BrainHttp.CurrentOrder(entry.Name).Seq,
                    clientCenterX, clientFeetY,
                    confirmedWaypoint: true);
            }

            entry.RouteIndex++;
            // A physically completed waypoint closes the previous failure episode.
            // Old route signatures must not poison a later, legitimate episode.
            entry.RouteReplans = 0;
            entry.FailedRouteSignatures.Clear();
            entry.JumpFlightObserved = false;
            entry.RouteLastProgressUtcTicks = now.Ticks;
            entry.RouteLastProgressX = clientCenterX;
            entry.RouteLastProgressY = clientCenterY;
            entry.RouteProgressWaypointIndex = entry.RouteIndex;
            entry.RouteBestWaypointDistance = entry.RouteIndex < entry.Route.Count
                ? GetRouteWaypointDistance(entry.Route[entry.RouteIndex],
                    clientCenterX, clientCenterY, player.height)
                : float.PositiveInfinity;
            // Keep NextDropUtc across consecutive DropThrough waypoints. The
            // controller emits Down-only; a Jump chord would start an ordinary jump
            // after the initial releaseJump gate has been cleared.
            entry.DropPulseUntilUtc = DateTime.MinValue;
        }

        if (entry.RouteIndex >= entry.Route.Count)
        {
            if (entry.RouteIntermediateSegment &&
                !entry.RouteSegmentCheckpointRecorded &&
                kind is "goto" or "explore")
            {
                NavigationLearning.RecordTripObservation(
                    entry.Name,
                    NavigationLearning.WorldKey(Main.worldName, Main.maxTilesX, Main.maxTilesY),
                    BrainHttp.CurrentOrder(entry.Name).Seq,
                    clientCenterX, clientFeetY,
                    completedSegment: true);
                entry.RouteSegmentCheckpointRecorded = true;
            }

            float targetX = target.X * 16f + 8f;
            float targetY = target.Y * 16f + 8f;
            float rangeX;
            float rangeY;
            if (approach)
            {
                TileReachMath.GetCenterRangePixels(
                    player.width, player.height,
                    Player.tileRangeX, Player.tileRangeY,
                    interactionTileBoost,
                    out rangeX, out rangeY);
            }
            else
            {
                rangeX = kind == "fight" ? 420f : 28f;
                rangeY = kind == "fight" ? 280f : 40f;
            }
            arrived = Math.Abs(targetX - clientCenterX) <= rangeX &&
                      Math.Abs(targetY - clientCenterY) <= rangeY;

            if (arrived && entry.RecoveryGoalActive)
            {
                Microsoft.Xna.Framework.Point blockedGoal = entry.RecoveryBlockedGoal;
                entry.RecoveryGoalActive = false;
                entry.Route = null;
                entry.RoutePlanned = false;
                entry.RouteTerminalFailure = true;
                entry.RouteLastPlanUtcTicks = now.Ticks;
                NeedsDriver.MarkNavigationBlocked(entry.Name, blockedGoal.X, blockedGoal.Y);
                Plugin.Log($"[genuine-client] recovered to last safe surface name='{entry.Name}' safe=({target.X},{target.Y}); original target blocked=({blockedGoal.X},{blockedGoal.Y})");
                arrived = false;
                return false;
            }

            if (!arrived &&
                (entry.RouteIntermediateSegment ||
                 now.Ticks - entry.RouteLastPlanUtcTicks > TimeSpan.FromMilliseconds(700).Ticks))
            {
                // A segmented long-distance route is replanned immediately from
                // the newly observed client pose; do not pause at every segment end.
                PlanRoute(entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
                    kind, target, approach, now,
                    interactionTileBoost: interactionTileBoost);
            }

            if (entry.Route != null && entry.RouteIndex < entry.Route.Count)
                input = SteerForWaypoint(entry, player, clientX, clientY,
                    clientVelocityX, clientVelocityY, entry.Route[entry.RouteIndex],
                    horizontalStopDistance, now);
            return entry.Route != null;
        }

        if (entry.RouteIndex != entry.RouteProgressWaypointIndex)
        {
            entry.RouteProgressWaypointIndex = entry.RouteIndex;
            entry.RouteBestWaypointDistance = entry.RouteIndex < entry.Route.Count
                ? GetRouteWaypointDistance(entry.Route[entry.RouteIndex],
                    clientCenterX, clientCenterY, player.height)
                : float.PositiveInfinity;
            entry.RouteLastProgressUtcTicks = now.Ticks;
        }
        else if (entry.RouteIndex < entry.Route.Count)
        {
            float currentWaypointDistance = GetRouteWaypointDistance(
                entry.Route[entry.RouteIndex], clientCenterX, clientCenterY, player.height);
            if (GenuineClientSteering.IsMeaningfulWaypointProgress(
                entry.RouteBestWaypointDistance, currentWaypointDistance))
            {
                entry.RouteBestWaypointDistance = currentWaypointDistance;
                entry.RouteLastProgressUtcTicks = now.Ticks;
                entry.RouteLastProgressX = clientCenterX;
                entry.RouteLastProgressY = clientCenterY;
            }
        }

        if (entry.Route != null && entry.RouteIndex < entry.Route.Count)
            input = SteerForWaypoint(entry, player, clientX, clientY,
                clientVelocityX, clientVelocityY, entry.Route[entry.RouteIndex],
                horizontalStopDistance, now);

        return entry.Route != null;
    }

    private static bool TryGetWaypointTransitionIndex(
        IReadOnlyList<SurfaceRouteEdge>? routeEdges,
        SurfaceWaypoint waypoint,
        int firstEdgeIndex,
        out int transitionIndex)
    {
        transitionIndex = -1;
        if (routeEdges == null || routeEdges.Count == 0)
            return false;

        for (int index = Math.Clamp(firstEdgeIndex, 0, routeEdges.Count);
             index < routeEdges.Count;
             index++)
        {
            SurfaceRouteEdge candidate = routeEdges[index];
            if (candidate.MoveKind == waypoint.MoveKind &&
                Math.Abs(candidate.EffectiveLandingCenterX - waypoint.CenterX) <= 1f &&
                Math.Abs(candidate.EffectiveLandingFootY - waypoint.FootY) <= 1f)
            {
                transitionIndex = index;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetWaypointTransition(
        IReadOnlyList<SurfaceRouteEdge>? routeEdges,
        SurfaceWaypoint waypoint,
        int firstEdgeIndex,
        out SurfaceRouteEdge transition)
    {
        transition = default;
        if (!TryGetWaypointTransitionIndex(
                routeEdges, waypoint, firstEdgeIndex, out int index) ||
            routeEdges == null)
            return false;

        transition = routeEdges[index];
        return true;
    }

    private static bool TryGetFailedRouteTransition(
        IReadOnlyList<SurfaceRouteEdge>? routeEdges,
        int firstEdgeIndex,
        SurfaceWaypoint failedWaypoint,
        float clientCenterX,
        float clientFootY,
        out SurfaceRouteEdge transition)
    {
        if ((failedWaypoint.MoveKind is SurfaceMoveKind.Jump or
             SurfaceMoveKind.Fall or SurfaceMoveKind.DropThrough or
             SurfaceMoveKind.Climb) &&
            TryGetWaypointTransition(
                routeEdges, failedWaypoint, firstEdgeIndex, out transition))
            return true;

        transition = default;
        if (routeEdges == null || routeEdges.Count == 0)
            return false;

        float bestDistanceSquared = float.PositiveInfinity;
        bool found = false;
        for (int edgeIndex = Math.Clamp(firstEdgeIndex, 0, routeEdges.Count);
             edgeIndex < routeEdges.Count;
             edgeIndex++)
        {
            SurfaceRouteEdge candidate = routeEdges[edgeIndex];
            float dx = candidate.ToCenterX - candidate.FromCenterX;
            float dy = candidate.ToFootY - candidate.FromFootY;
            float lengthSquared = dx * dx + dy * dy;
            float projection = lengthSquared > 0.001f
                ? Math.Clamp(
                    ((clientCenterX - candidate.FromCenterX) * dx +
                     (clientFootY - candidate.FromFootY) * dy) / lengthSquared,
                    0f, 1f)
                : 0f;
            float nearestX = candidate.FromCenterX + dx * projection;
            float nearestY = candidate.FromFootY + dy * projection;
            float offsetX = nearestX - clientCenterX;
            float offsetY = nearestY - clientFootY;
            float distanceSquared = offsetX * offsetX + offsetY * offsetY;
            // Prefer the later edge on exact node-boundary ties: it is the next
            // transition the player would have entered, not the one just passed.
            if (distanceSquared <= bestDistanceSquared + 0.01f)
            {
                bestDistanceSquared = distanceSquared;
                transition = candidate;
                found = true;
            }
        }

        return found;
    }

    private static bool TryRecoverFromRouteFailure(
        RuntimeEntry entry,
        Player player,
        float clientX,
        float clientY,
        float clientVelocityX,
        float clientVelocityY,
        string kind,
        Microsoft.Xna.Framework.Point target,
        bool approach,
        DateTime now,
        GenuineRecoveryCause cause)
    {
        if (cause == GenuineRecoveryCause.None ||
            entry.Route == null ||
            entry.RouteIndex < 0 ||
            entry.RouteIndex >= entry.Route.Count)
            return false;

        SurfaceWaypoint failedWaypoint = entry.Route[entry.RouteIndex];
        string worldKey = NavigationLearning.WorldKey(
            Main.worldName, Main.maxTilesX, Main.maxTilesY);
        if ((cause is GenuineRecoveryCause.StalledWaypoint or
             GenuineRecoveryCause.FailedJumpTakeoff or
             GenuineRecoveryCause.UnexpectedJumpLanding) &&
            TryGetFailedRouteTransition(
                entry.RouteEdges, entry.RouteEdgeProgressIndex, failedWaypoint,
                clientX + player.width * 0.5f, clientY + player.height,
                out SurfaceRouteEdge failedTransition))
        {
            NavigationLearning.RecordTransitionOutcome(
                entry.Name, worldKey,
                failedTransition.FromCenterX, failedTransition.FromFootY,
                failedTransition.ToCenterX, failedTransition.ToFootY,
                failedTransition.MoveKind.ToString(), success: false,
                failureReason: cause.ToString(),
                failureCenterX: clientX + player.width * 0.5f,
                failureFootY: clientY + player.height);
            Plugin.Log(
                $"[genuine-client] engine-edge result=observed-failure oracle=live-client " +
                $"kind={failedTransition.MoveKind} engineCandidate={failedTransition.RequiresEngineConfirmation} " +
                $"from=({failedTransition.FromCenterX:0.0},{failedTransition.FromFootY:0.0}) " +
                $"graphTarget=({failedTransition.ToCenterX:0.0},{failedTransition.ToFootY:0.0}) " +
                $"landingContact=({failedTransition.EffectiveLandingCenterX:0.0},{failedTransition.EffectiveLandingFootY:0.0}) " +
                $"actual=({clientX + player.width * 0.5f:0.0},{clientY + player.height:0.0}) " +
                $"velocity=({clientVelocityX:0.00},{clientVelocityY:0.00}) " +
                $"cause={cause} route={entry.RouteSignature:X16} waypoint={entry.RouteIndex}/{entry.Route.Count}");
        }

        NavigationLearning.RecordLandingOutcome(
            entry.Name,
            worldKey,
            failedWaypoint.CenterX,
            failedWaypoint.FootY,
            failedWaypoint.MoveKind.ToString(),
            success: false,
            failureReason: cause.ToString(),
            failureCenterX: clientX + player.width * 0.5f,
            failureFootY: clientY + player.height);

        bool repeatedFailedRoute = false;
        if (entry.RouteSignature != 0UL)
        {
            repeatedFailedRoute = entry.FailedRouteSignatures.Contains(entry.RouteSignature);
            if (!repeatedFailedRoute)
            {
                if (entry.FailedRouteSignatures.Count >= 32)
                    entry.FailedRouteSignatures.Clear();
                entry.FailedRouteSignatures.Add(entry.RouteSignature);
            }
        }

        entry.LastRecoveryCause = cause;
        entry.RecoveryEventCount++;
        Plugin.Log(
            $"[genuine-client] tactical recovery cause={cause} attempt={entry.RouteReplans + 1} " +
            $"repeatedRoute={repeatedFailedRoute} route={entry.RouteSignature:X16} " +
            $"name='{entry.Name}' kind='{kind}' pose=({clientX:0.0},{clientY:0.0}) " +
            $"velocity=({clientVelocityX:0.00},{clientVelocityY:0.00}) " +
            $"waypoint={failedWaypoint.MoveKind}@({failedWaypoint.CenterX:0.0},{failedWaypoint.FootY:0.0})");

        if (GenuineClientSteering.ShouldEscalateRecovery(
            entry.RouteReplans, repeatedFailedRoute))
        {
            if (!entry.RecoveryGoalActive &&
                TryStartSafeRecovery(entry, player, clientX, clientY,
                    clientVelocityX, clientVelocityY, target, now))
                return false;

            Microsoft.Xna.Framework.Point blockedGoal = entry.RecoveryGoalActive
                ? entry.RecoveryBlockedGoal
                : target;
            entry.RecoveryGoalActive = false;
            entry.Route = null;
            entry.RouteIndex = 0;
            entry.RouteTerminalFailure = true;
            entry.RouteLastPlanUtcTicks = now.Ticks;
            NeedsDriver.MarkNavigationBlocked(entry.Name, blockedGoal.X, blockedGoal.Y);
            Plugin.Log(
                $"[genuine-client] route blocked after tactical recovery cause={cause} " +
                $"attempts={entry.RouteReplans} repeatedRoute={repeatedFailedRoute} " +
                $"name='{entry.Name}' target=({blockedGoal.X},{blockedGoal.Y})");
            return false;
        }

        entry.RouteReplans++;
        if (cause is GenuineRecoveryCause.FailedJumpTakeoff or GenuineRecoveryCause.UnexpectedJumpLanding)
        {
            // A failed takeoff is not retried in the same tick. Clear stale jump
            // memory and impose a short cooldown before a newly planned Jump edge.
            entry.JumpHeld = false;
            entry.JumpAirborne = false;
            entry.JumpStartedUtc = DateTime.MinValue;
            entry.JumpArmed = false;
            entry.JumpFlightObserved = false;
            entry.NextJumpUtc = now + GenuineClientSteering.FailedJumpTakeoffTimeout;
        }
        else if (cause == GenuineRecoveryCause.UnexpectedSupportLoss)
        {
            // Keep the airborne pose and vanilla velocity. The planner receives
            // this exact live state and can only steer from the resulting route.
            entry.JumpFlightObserved = false;
        }

        PlanRoute(entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
            kind, target, approach, now);
        if (entry.Route == null || entry.RouteTerminalFailure)
        {
            if (!entry.RecoveryGoalActive &&
                TryStartSafeRecovery(entry, player, clientX, clientY,
                    clientVelocityX, clientVelocityY, target, now))
                return false;
            return false;
        }

        // The new route is consumed in this same drive tick from the observed pose;
        // no synthetic movement, teleport or physics integration is performed.
        return true;
    }

    private static ulong CalculateRouteSignature(
        IReadOnlyList<SurfaceWaypoint>? route,
        string kind,
        Microsoft.Xna.Framework.Point target)
    {
        if (route == null || route.Count == 0)
            return 0UL;

        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;
        foreach (char character in kind)
        {
            hash ^= character;
            hash *= prime;
        }
        hash ^= unchecked((uint)target.X);
        hash *= prime;
        hash ^= unchecked((uint)target.Y);
        hash *= prime;

        foreach (SurfaceWaypoint waypoint in route)
        {
            hash ^= (byte)waypoint.MoveKind;
            hash *= prime;
            hash ^= unchecked((uint)BitConverter.SingleToInt32Bits(waypoint.CenterX));
            hash *= prime;
            hash ^= unchecked((uint)BitConverter.SingleToInt32Bits(waypoint.FootY));
            hash *= prime;
        }

        hash ^= (uint)route.Count;
        hash *= prime;
        return hash == 0UL ? 1UL : hash;
    }

    private static bool TryStartSafeRecovery(
        RuntimeEntry entry,
        Player player,
        float clientX,
        float clientY,
        float clientVelocityX,
        float clientVelocityY,
        Microsoft.Xna.Framework.Point blockedGoal,
        DateTime now)
    {
        if (entry.RecoveryGoalActive)
            return false;

        string worldKey = NavigationLearning.WorldKey(
            Main.worldName, Main.maxTilesX, Main.maxTilesY);
        IReadOnlyList<NavigationSafeSpot> safeSpots =
            NavigationLearning.GetSafeSpots(entry.Name, worldKey, maxCount: 16);
        if (!SurfaceNavigator.TryFindSafeRecoveryRoute(
                player, clientX, clientY, clientVelocityX, clientVelocityY,
                safeSpots,
                NavigationLearning.GetSnapshot(entry.Name, worldKey),
                out NavigationSafeSpot safeSpot,
                out Microsoft.Xna.Framework.Point safeTarget,
                out SurfaceRouteResult? safeRoute,
                out string recoveryDiagnostic) ||
            safeRoute == null)
        {
            Plugin.Log(
                $"[genuine-client] no remembered safe surface reachable name='{entry.Name}' " +
                $"original-target=({blockedGoal.X},{blockedGoal.Y}) reason=({recoveryDiagnostic})");
            return false;
        }

        float centerX = clientX + player.width * 0.5f;
        float feetY = clientY + player.height;
        entry.RecoveryGoalActive = true;
        entry.RecoveryGoal = safeTarget;
        entry.RecoveryBlockedGoal = blockedGoal;
        entry.Route = null;
        entry.RouteEdges = null;
        entry.RouteEdgeProgressIndex = 0;
        entry.RoutePlanned = false;
        entry.RouteTerminalFailure = false;
        entry.RoutePlanFailures = 0;
        entry.RouteReplans = 0;

        PlanRoute(entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
            "recovery", safeTarget, approach: false, now, precomputedResult: safeRoute);
        if (entry.RouteTerminalFailure || entry.Route == null)
        {
            entry.RecoveryGoalActive = false;
            entry.Route = null;
            entry.RouteEdges = null;
            entry.RoutePlanned = false;
            entry.RouteTerminalFailure = false;
            Plugin.Log(
                $"[genuine-client] selected safe surface became unavailable name='{entry.Name}' " +
                $"safe=({safeSpot.CenterX:0.0},{safeSpot.FootY:0.0}) reason=({recoveryDiagnostic})");
            return false;
        }

        // Do not blacklist the original goal merely because recovery began.
        // It is marked only after the bot physically reaches the safe surface.
        Plugin.Log(
            $"[genuine-client] recovery route planned name='{entry.Name}' " +
            $"from=({centerX:0.0},{feetY:0.0}) " +
            $"to-safe=({safeSpot.CenterX:0.0},{safeSpot.FootY:0.0}) " +
            $"safeSuccesses={safeSpot.Successes} safeFailures={safeSpot.Failures} " +
            $"original-target=({blockedGoal.X},{blockedGoal.Y})");
        return true;
    }

    private static float GetRouteWaypointDistance(
        SurfaceWaypoint waypoint,
        float clientCenterX,
        float clientCenterY,
        int playerHeight)
    {
        float dx = waypoint.CenterX - clientCenterX;
        float dy = waypoint.FootY - playerHeight * 0.5f - clientCenterY;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static AdapterInput SteerForWaypoint(
        RuntimeEntry entry,
        Player player,
        float clientX,
        float clientY,
        float clientVelocityX,
        float clientVelocityY,
        SurfaceWaypoint waypoint,
        float horizontalStopDistance,
        DateTime now)
    {
        float clientCenterX = clientX + player.width * 0.5f;
        float deltaX = waypoint.CenterX - clientCenterX;
        float targetCenterY = waypoint.MoveKind == SurfaceMoveKind.Climb
            ? GenuineClientSteering.GetClimbSteeringTargetCenterY(
                waypoint.FootY, player.height, deltaX)
            : waypoint.FootY - player.height * 0.5f;
        if (waypoint.MoveKind == SurfaceMoveKind.RunUp)
        {
            int launchDirection = entry.Route != null &&
                                  entry.RouteIndex + 1 < entry.Route.Count &&
                                  entry.Route[entry.RouteIndex + 1].MoveKind == SurfaceMoveKind.Jump
                ? Math.Sign(entry.Route[entry.RouteIndex + 1].CenterX - waypoint.CenterX)
                : Math.Sign(waypoint.CenterX - clientCenterX);
            return GenuineClientSteering.SteerForRunUp(
                waypoint.CenterX - clientCenterX,
                launchDirection,
                IsGrounded(player, clientX, clientY, clientVelocityY));
        }

        float stopDistance = waypoint.MoveKind switch
        {
            SurfaceMoveKind.RunUpStart => 2f,
            SurfaceMoveKind.Takeoff => 2f,
            SurfaceMoveKind.Climb => GenuineClientSteering.ClimbHorizontalStopDistance,
            SurfaceMoveKind.Jump => GenuineClientSteering.JumpHorizontalStopDistance,
            SurfaceMoveKind.Walk => GenuineClientSteering.GetWalkWaypointStopDistance(
                horizontalStopDistance,
                IsGrounded(player, clientX, clientY, clientVelocityY),
                waypoint.FootY - (clientY + player.height)),
            _ => Math.Clamp(horizontalStopDistance, 10f, 18f)
        };

        if (waypoint.MoveKind == SurfaceMoveKind.DropThrough)
        {
            bool grounded = IsGrounded(player, clientX, clientY, clientVelocityY);
            if (grounded && now >= entry.NextDropUtc)
            {
                entry.DropPulseUntilUtc = now + TimeSpan.FromMilliseconds(140);
                entry.NextDropUtc = now + GenuineClientSteering.DropThroughRetryDelay;
            }

            AdapterInput fallInput = SteerToward(
                entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
                waypoint.CenterX, targetCenterY, stopDistance, SurfaceMoveKind.Fall,
                jumpRequested: false, now);
            bool dropPressed = now < entry.DropPulseUntilUtc;
            return GenuineClientSteering.ApplyDropThroughPulse(fallInput, dropPressed);
        }

        bool groundedForJump = IsGrounded(
            player, clientX, clientY, clientVelocityY);
        bool jumpRequested = GenuineClientSteering.ShouldRequestWaypointJump(
            waypoint.MoveKind == SurfaceMoveKind.Jump,
            groundedForJump,
            deltaX,
            waypoint.FootY - (clientY + player.height));
        return SteerToward(
            entry, player, clientX, clientY, clientVelocityX, clientVelocityY,
            waypoint.CenterX, targetCenterY, stopDistance, waypoint.MoveKind,
            jumpRequested, now);
    }

    private static void PlanRoute(
        RuntimeEntry entry,
        Player player,
        float clientX,
        float clientY,
        float clientVelocityX,
        float clientVelocityY,
        string kind,
        Microsoft.Xna.Framework.Point target,
        bool approach,
        DateTime now,
        SurfaceRouteResult? precomputedResult = null,
        int interactionTileBoost = 0)
    {
        float clientCenterX = clientX + player.width * 0.5f;
        float clientCenterY = clientY + player.height * 0.5f;
        int startX = (int)Math.Floor(clientCenterX / 16f);
        int startY = (int)Math.Floor(clientCenterY / 16f);
        float rangeX;
        float rangeY;
        if (approach)
        {
            TileReachMath.GetCenterRangePixels(
                player.width, player.height,
                Player.tileRangeX, Player.tileRangeY,
                interactionTileBoost,
                out rangeX, out rangeY);
        }
        else
        {
            rangeX = kind == "fight" ? 420f : 28f;
            rangeY = kind == "fight" ? 280f : 40f;
        }

        SurfaceRouteResult? result;
        string routeDiagnostic;
        if (precomputedResult != null)
        {
            result = precomputedResult;
            routeDiagnostic = "reused validated remembered-safe-surface route";
        }
        else
        {
            result = SurfaceNavigator.FindRoute(
                player, clientX, clientY, clientVelocityX, clientVelocityY,
                target.X * 16f + 8f, target.Y * 16f + 8f, rangeX, rangeY,
                out routeDiagnostic,
                NavigationLearning.GetSnapshot(
                    entry.Name, NavigationLearning.WorldKey(
                        Main.worldName, Main.maxTilesX, Main.maxTilesY)),
                allowPartialFrontier: true,
                allowEngineVerifiedJumps: true);
        }
        List<SurfaceWaypoint>? waypoints = result?.Waypoints.ToList();

        entry.Route = waypoints;
        entry.RouteEdges = result?.TransitionEdges.ToList();
        entry.RouteEdgeProgressIndex = 0;
        entry.RouteSignature = CalculateRouteSignature(waypoints, kind, target);
        if (result == null)
        {
            entry.RoutePlanFailures++;
            if (GenuineClientSteering.ShouldTerminateRouteAfterPlanningFailure(entry.RoutePlanFailures))
            {
                entry.RouteTerminalFailure = true;
                NeedsDriver.MarkNavigationBlocked(entry.Name, target.X, target.Y);
                Plugin.Log($"[genuine-client] route blocked after {entry.RoutePlanFailures} planning attempts name='{entry.Name}' kind='{kind}' target=({target.X},{target.Y})");
            }
        }
        else
        {
            entry.RoutePlanFailures = 0;
            entry.RouteTerminalFailure = false;
        }
        entry.RouteIndex = 0;
        entry.RouteProgressWaypointIndex = 0;
        entry.RouteBestWaypointDistance = waypoints != null && waypoints.Count > 0
            ? GetRouteWaypointDistance(waypoints[0],
                clientCenterX, clientCenterY, player.height)
            : float.PositiveInfinity;
        entry.RoutePlanned = true;
        entry.RouteKind = kind;
        entry.RouteGoal = target;
        entry.RouteApproach = approach;
        entry.RouteIntermediateSegment = result?.IsIntermediateSegment ?? false;
        entry.RouteSegmentCheckpointRecorded = false;
        entry.RouteMapMinX = result?.MapMinX ?? 0;
        entry.RouteMapMinY = result?.MapMinY ?? 0;
        entry.RouteMapMaxX = result?.MapMaxX ?? 0;
        entry.RouteMapMaxY = result?.MapMaxY ?? 0;
        entry.RouteWorldFingerprint = result?.WorldFingerprint ?? 0UL;
        entry.RouteLastFingerprintCheckUtcTicks = now.Ticks;
        entry.RouteLastPlanUtcTicks = now.Ticks;
        entry.RouteLastProgressUtcTicks = now.Ticks;
        entry.RouteLastProgressX = clientCenterX;
        entry.RouteLastProgressY = clientCenterY;
        entry.DropPulseUntilUtc = DateTime.MinValue;

        string metrics = result == null
            ? string.Empty
            : $" expanded={result.ExpandedNodes} surfaces={result.SurfaceCount} " +
              $"airborneStart={result.StartedAirborne} intermediateSegment={result.IsIntermediateSegment} " +
              $"partialFrontier={result.IsPartialFrontier} " +
              $"engineVerificationSegment={result.IsEngineVerificationSegment} " +
              $"engineVerifiedCandidates={result.EngineVerifiedCandidateEdges} " +
              $"frontier={(result.TransitionEdges.Count == 0 ? "none" :
                  $"{result.TransitionEdges[^1].EffectiveLandingCenterX:0.0},{result.TransitionEdges[^1].EffectiveLandingFootY:0.0}")}";
        if (kind is "goto" or "explore")
        {
            NavigationLearning.RecordTripObservation(
                entry.Name,
                NavigationLearning.WorldKey(Main.worldName, Main.maxTilesX, Main.maxTilesY),
                BrainHttp.CurrentOrder(entry.Name).Seq,
                clientCenterX, clientY + player.height,
                replanned: true);
        }

        Plugin.Log(result == null
            ? $"[genuine-client] no surface route name='{entry.Name}' kind='{kind}' from=({startX},{startY}) to=({target.X},{target.Y}) reason=({routeDiagnostic})"
            : $"[genuine-client] surface route planned name='{entry.Name}' kind='{kind}' points={waypoints!.Count}{metrics} from=({startX},{startY}) to=({target.X},{target.Y})");
        if (result == null)
            TerrainDump.LogOnce(startX, startY, (int)target.X, (int)target.Y);
    }

    private static AdapterInput SteerToward(
        RuntimeEntry entry,
        Player player,
        float clientX,
        float clientY,
        float clientVelocityX,
        float clientVelocityY,
        float targetX,
        float targetY,
        float horizontalStopDistance,
        SurfaceMoveKind moveKind,
        bool jumpRequested,
        DateTime now)
    {
        float clientCenterX = clientX + player.width * 0.5f;
        float clientCenterY = clientY + player.height * 0.5f;
        bool grounded = IsGrounded(player, clientX, clientY, clientVelocityY);
        float dx = targetX - clientCenterX;
        float arrivalTolerance = moveKind switch
        {
            SurfaceMoveKind.RunUpStart => 6f,
            SurfaceMoveKind.Takeoff => 6f,
            SurfaceMoveKind.Climb => GenuineClientSteering.ClimbHorizontalArrivalTolerance,
            _ => GenuineClientSteering.WaypointHorizontalArrivalTolerance
        };
        bool walkingOffEdge = moveKind is SurfaceMoveKind.Fall or SurfaceMoveKind.Jump &&
            GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded, clientCenterY, targetY, dx);
        bool walkingDownStep = GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
            moveKind == SurfaceMoveKind.Walk, grounded, clientCenterY, targetY, dx);
        float verticalDelta = targetY - clientCenterY;
        bool jumpWaypoint = moveKind == SurfaceMoveKind.Jump;
        float effectiveStopDistance = moveKind == SurfaceMoveKind.RunUp ||
            walkingOffEdge || walkingDownStep
            ? 0f
            : jumpWaypoint
                ? GenuineClientSteering.GetWaypointSteeringStopDistance(
                    horizontalStopDistance, dx, clientVelocityX,
                    arrivalTolerance, verticalDelta, clientVelocityY)
                : GenuineClientSteering.GetWaypointBrakingStopDistance(
                    horizontalStopDistance, dx, clientVelocityX, arrivalTolerance);
        int horizontalDirectionOverride = jumpWaypoint
            ? GenuineClientSteering.GetJumpLandingCounterSteerDirection(
                dx, clientVelocityX, verticalDelta, clientVelocityY)
            : 0;
        // The surface graph has already classified this transition. A walk
        // edge may be a vanilla StepUp/slope contour, so do not inject a second,
        // reactive jump that would fight Terraria's own collision response.
        // Jump keys are requested only by explicit Jump waypoints.
        bool jumpEligible = grounded ||
            (moveKind == SurfaceMoveKind.Jump &&
             SurfaceNavigator.IsPlayerOnRope(player, clientX, clientY));
        GenuineSteeringPlan plan = GenuineClientSteering.Compute(
            clientCenterX, targetX, clientVelocityY,
            effectiveStopDistance, grounded, now,
            new GenuineSteeringMemory(
                entry.NextJumpUtc,
                entry.JumpHeld, entry.JumpAirborne, entry.JumpStartedUtc, entry.JumpArmed),
            jumpRequested,
            jumpEligible,
            horizontalDirectionOverride);
        entry.NextJumpUtc = plan.Memory.NextJumpUtc;
        entry.JumpHeld = plan.Memory.JumpHeld;
        entry.JumpAirborne = plan.Memory.JumpAirborne;
        entry.JumpStartedUtc = plan.Memory.JumpStartedUtc;
        entry.JumpArmed = plan.Memory.JumpArmed;

        AdapterInput input = plan.Input;
        if (moveKind == SurfaceMoveKind.Climb)
            input = input with
            {
                Up = targetY < clientCenterY,
                Down = targetY > clientCenterY,
                Jump = false
            };
        return input;
    }

    internal static bool IsGrounded(Player player, float clientX, float clientY)
        => IsGrounded(player, clientX, clientY, 0f);

    internal static bool IsGrounded(Player player, float clientX, float clientY, float verticalVelocity)
    {
        if (verticalVelocity < -0.15f || verticalVelocity > 0.65f)
            return false;

        int minX = (int)Math.Floor((clientX - 2f) / 16f) - 1;
        int maxX = (int)Math.Floor((clientX + player.width + 2f) / 16f) + 1;
        int feetY = (int)Math.Floor((clientY + player.height + 1f) / 16f);
        NavigationMap map = NavigationMap.Capture(minX, feetY - 2, maxX, feetY + 1);
        return map.HasSupportBelow(
            new Microsoft.Xna.Framework.Vector2(clientX, clientY + player.height - 1f),
            player.width, 4);
    }

    private static bool TryReadFightTarget(string arg, out int npcSlot, out int npcType, out int weaponSlot)
    {
        npcSlot = npcType = weaponSlot = 0;
        string[] parts = (arg ?? string.Empty).Split(',');
        return parts.Length >= 11 &&
               int.TryParse(parts[0], out npcSlot) &&
               int.TryParse(parts[1], out npcType) &&
               int.TryParse(parts[2], out weaponSlot) && weaponSlot is >= 0 and <= 9;
    }

    private static bool TryReadGatherTool(string arg, out int toolSlot)
    {
        toolSlot = 0;
        string[] parts = (arg ?? string.Empty).Split('|');
        return parts.Length >= 4 &&
               byte.TryParse(parts[1], out byte power) && power > 0 &&
               int.TryParse(parts[2], out int animation) && animation is >= 1 and <= 300 &&
               int.TryParse(parts[3], out toolSlot) && toolSlot is >= 0 and <= 9;
    }

    private static bool ReadBool(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static string ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int ReadInt(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement value) &&
           value.ValueKind == JsonValueKind.Number &&
           value.TryGetInt32(out int number)
            ? number
            : 0;

    private static void LogDriveDiagnostics(
        RuntimeEntry entry,
        BrainOrderEnvelope order,
        AdapterInput input,
        Player serverPlayer,
        float clientX,
        float clientY,
        float clientVelocityX,
        float clientVelocityY,
        string adapterStatus,
        string adapterBlockReason,
        string adapterAppliedKeys,
        string adapterInputBlockers,
        string adapterMouseBlockers,
        int adapterInputMode,
        bool adapterCursorIsBusy,
        bool adapterTriggerLeft,
        bool adapterTriggerRight,
        bool adapterTriggerJump,
        bool adapterControlLeft,
        bool adapterControlRight,
        bool adapterControlJump,
        float adapterGravity,
        float adapterRunAcceleration,
        float adapterRunSlowdown,
        float adapterMaxRunSpeed,
        float adapterAccRunSpeed,
        float adapterJumpSpeed,
        int adapterJumpHeight,
        int adapterJumpCounter,
        bool adapterReleaseJump,
        bool adapterOnWrongGround,
        bool adapterSliding,
        bool adapterWet,
        bool adapterHoneyWet,
        bool adapterLavaWet,
        float adapterGravDir,
        DateTime now)
    {
        if (order.Kind is not ("goto" or "explore" or "gather" or "mine" or "fight" or "attack"))
            return;

        string waypoint = "none";
        if (entry.Route != null && entry.RouteIndex >= 0 && entry.RouteIndex < entry.Route.Count)
        {
            SurfaceWaypoint point = entry.Route[entry.RouteIndex];
            waypoint = $"{point.MoveKind}@({point.CenterX:0.0},{point.FootY:0.0})";
        }

        string desired =
            (input.Left ? "L" : "") +
            (input.Right ? "R" : "") +
            (input.Up ? "U" : "") +
            (input.Down ? "D" : "") +
            (input.Jump ? "J" : "") +
            (input.UseItem ? "M1" : "") +
            (input.UseTile ? "M2" : "");
        if (desired.Length == 0)
            desired = "none";

        string key = $"{order.Kind}|{entry.RouteIndex}|{waypoint}|{desired}|{adapterStatus}|{adapterBlockReason}|{adapterAppliedKeys}|{adapterInputBlockers}|{adapterMouseBlockers}|{adapterInputMode}|{adapterCursorIsBusy}|{adapterTriggerLeft}|{adapterTriggerRight}|{adapterTriggerJump}|{adapterControlLeft}|{adapterControlRight}|{adapterControlJump}|{adapterGravity:0.00}|{adapterRunAcceleration:0.00}|{adapterRunSlowdown:0.00}|{adapterMaxRunSpeed:0.00}|{adapterAccRunSpeed:0.00}|{adapterJumpSpeed:0.00}|{adapterJumpHeight}|{(adapterJumpCounter > 0)}|{adapterReleaseJump}|{adapterOnWrongGround}|{adapterSliding}|{adapterWet}|{adapterHoneyWet}|{adapterLavaWet}|{adapterGravDir:0.00}";
        bool changed = !string.Equals(key, entry.LastDriveDiagnosticKey, StringComparison.Ordinal);
        if (!changed &&
            now.Ticks - entry.LastDriveDiagnosticUtcTicks < TimeSpan.FromMilliseconds(600).Ticks)
            return;

        entry.LastDriveDiagnosticKey = key;
        entry.LastDriveDiagnosticUtcTicks = now.Ticks;
        Plugin.Log(
            $"[genuine-client] drive name='{entry.Name}' order={order.Kind} route={entry.RouteIndex}/{entry.Route?.Count ?? 0} waypoint={waypoint} " +
            $"want={desired} client=({clientX:0.0},{clientY:0.0}) vel=({clientVelocityX:0.00},{clientVelocityY:0.00}) " +
            $"server=({serverPlayer.position.X:0.0},{serverPlayer.position.Y:0.0}) serverVel=({serverPlayer.velocity.X:0.00},{serverPlayer.velocity.Y:0.00}) " +
            $"adapter={adapterStatus} block='{adapterBlockReason}' applied='{adapterAppliedKeys}' " +
            $"inputBlockers='{adapterInputBlockers}' mouseBlockers='{adapterMouseBlockers}' " +
            $"inputMode={adapterInputMode}({DescribeInputMode(adapterInputMode)}) cursorBusy={adapterCursorIsBusy} " +
            $"trigger=(L:{adapterTriggerLeft},R:{adapterTriggerRight},J:{adapterTriggerJump}) " +
            $"control=(L:{adapterControlLeft},R:{adapterControlRight},J:{adapterControlJump}) " +
            $"motion=(g:{adapterGravity:0.00},runAcc:{adapterRunAcceleration:0.00},runSlow:{adapterRunSlowdown:0.00},runMax:{adapterMaxRunSpeed:0.00},accMax:{adapterAccRunSpeed:0.00},sharedJump=(speed:{adapterJumpSpeed:0.00},height:{adapterJumpHeight}),jumpCounter:{adapterJumpCounter},releaseJump:{adapterReleaseJump},wrongGround:{adapterOnWrongGround},sliding:{adapterSliding}) " +
            $"environment=(wet:{adapterWet},honey:{adapterHoneyWet},lava:{adapterLavaWet},gravDir:{adapterGravDir:0.00})");
    }

    private static string DescribeInputBlockers(JsonElement root)
    {
        var blockers = new List<string>();
        if (ReadBool(root, "isControlledByFilm")) blockers.Add("controlledByFilm");
        if (ReadBool(root, "blockInput")) blockers.Add("blockInput");
        if (ReadBool(root, "drawingPlayerChat")) blockers.Add("drawingPlayerChat");
        if (ReadBool(root, "editSign")) blockers.Add("editSign");
        if (ReadBool(root, "editChest")) blockers.Add("editChest");
        if (ReadInt(root, "inputMode") == 4) blockers.Add("inputMode=XBoxGamepadUI(4)");
        if (ReadBool(root, "cursorIsBusy")) blockers.Add("cursorIsBusy");
        return blockers.Count == 0 ? "none" : string.Join(",", blockers);
    }

    private static string DescribeInputMode(int mode)
        => mode switch
        {
            0 => "Keyboard",
            1 => "KeyboardUI",
            2 => "Mouse",
            3 => "XBoxGamepad",
            4 => "XBoxGamepadUI",
            _ => "Unknown"
        };

    private static string DescribeMouseBlockers(JsonElement root)
    {
        var blockers = new List<string>();
        if (ReadBool(root, "mouseInterface")) blockers.Add("mouseInterface");
        if (ReadBool(root, "blockMouse")) blockers.Add("blockMouse");
        return blockers.Count == 0 ? "none" : string.Join(",", blockers);
    }

    private static float ReadFloat(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement value) &&
           value.ValueKind == JsonValueKind.Number &&
           value.TryGetSingle(out float number)
            ? number
            : float.NaN;

    private static bool QueueInput(RuntimeEntry entry, AdapterPipeClient pipe, AdapterInput input,
        int hotbar, int? aimX, int? aimY, DateTime now)
    {
        bool startSender = false;
        lock (entry.InputGate)
        {
            bool changed = input != entry.LastInput ||
                aimX.GetValueOrDefault(int.MinValue) != entry.LastAimTileX ||
                aimY.GetValueOrDefault(int.MinValue) != entry.LastAimTileY;
            if (!changed && hotbar == 0 &&
                now.Ticks - entry.LastInputUtcTicks < TimeSpan.FromMilliseconds(100).Ticks)
                return false;

            entry.LastInput = input;
            entry.LastAimTileX = aimX.GetValueOrDefault(int.MinValue);
            entry.LastAimTileY = aimY.GetValueOrDefault(int.MinValue);
            entry.LastInputUtcTicks = now.Ticks;

            // Coalesce to the most recent desired key state while one pipe write is
            // in flight. Unlike the former SendPending gate, no changed direction is dropped.
            entry.PendingInput = input;
            if (hotbar > 0) entry.PendingHotbar = hotbar;
            entry.PendingAimTileX = aimX;
            entry.PendingAimTileY = aimY;
            entry.HasPendingInput = true;
            if (!entry.InputSendRunning)
            {
                entry.InputSendRunning = true;
                startSender = true;
            }
        }

        if (startSender)
            _ = FlushPendingInputsAsync(entry, pipe);
        return true;
    }

    private static async Task FlushPendingInputsAsync(RuntimeEntry entry, AdapterPipeClient pipe)
    {
        while (true)
        {
            AdapterInput input;
            int hotbar;
            int? aimX;
            int? aimY;
            lock (entry.InputGate)
            {
                if (!entry.HasPendingInput)
                {
                    entry.InputSendRunning = false;
                    return;
                }

                input = entry.PendingInput;
                hotbar = entry.PendingHotbar;
                aimX = entry.PendingAimTileX;
                aimY = entry.PendingAimTileY;
                entry.HasPendingInput = false;
                entry.PendingHotbar = 0;
                entry.PendingAimTileX = null;
                entry.PendingAimTileY = null;
            }

            if (!pipe.IsConnected)
            {
                lock (entry.InputGate)
                {
                    entry.HasPendingInput = false;
                    entry.InputSendRunning = false;
                }
                return;
            }

            try
            {
                await pipe.SendInputAsync(input, ttlMs: 300, hotbar: hotbar,
                    aimTileX: aimX, aimTileY: aimY).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Plugin.LogError($"[genuine-client] input send failed name='{entry.Name}'.", ex);
            }
        }
    }

    private static void ReportOrder(RuntimeEntry entry, BrainOrderEnvelope order,
        string state, string action, bool done, Player player,
        float clientX, float clientY, DateTime now)
    {
        var telemetry = new BrainTelemetryEnvelope(
            BrainContract.CurrentVersion,
            entry.Name,
            order.Seq,
            state,
            action,
            done,
            new[]
            {
                (int)Math.Floor((clientX + player.width * 0.5f) / 16f),
                (int)Math.Floor((clientY + player.height * 0.5f) / 16f)
            });
        BrainHttp.ReportExternalTelemetry(telemetry);
        entry.LastReportedOrderSeq = order.Seq;
        entry.LastBrainReportUtcTicks = now.Ticks;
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
                long nowTicks = DateTime.UtcNow.Ticks;
                long connectedTicks = Volatile.Read(ref entry.IpcConnectedUtcTicks);
                long telemetryTicks = Volatile.Read(ref entry.LastTelemetryUtcTicks);
                long firstInWorldTicks = Volatile.Read(ref entry.FirstInWorldTelemetryUtcTicks);
                long loginConfirmedTicks = Volatile.Read(ref entry.ServerLoginConfirmedUtcTicks);
                bool telemetryNeverStarted = connectedTicks > 0 && telemetryTicks <= 0 &&
                    nowTicks - connectedTicks > TimeSpan.FromMinutes(3).Ticks;
                bool telemetryStopped = telemetryTicks > 0 &&
                    nowTicks - telemetryTicks > TimeSpan.FromSeconds(15).Ticks;
                bool loginTimedOut = firstInWorldTicks > 0 && loginConfirmedTicks <= 0 &&
                    nowTicks - firstInWorldTicks > TimeSpan.FromMinutes(2).Ticks;
                bool telemetryTimedOut = telemetryNeverStarted || telemetryStopped || loginTimedOut;
                if (!processExited && !connectFailed && !pipeLost && !telemetryTimedOut)
                    continue;

                Entries.Remove(entry.Name);
                failed.Add(entry);
            }
        }

        var names = new List<string>(failed.Count);
        foreach (RuntimeEntry entry in failed)
        {
            bool wasAlive = IsAlive(entry.Process);
            string exitCode = "still-running";
            if (!wasAlive)
            {
                try { exitCode = entry.Process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                catch (Exception ex) { exitCode = "unavailable:" + ex.GetType().Name; }
            }
            WriteRuntimeDiagnostic(entry.DiagnosticsLogPath,
                $"manager_detach processWasAlive={wasAlive} exitCode={exitCode} launcherLog={DescribeFile(entry.LauncherLogPath)} launcherFallbackLog={DescribeFile(entry.LauncherFallbackLogPath)} adapterLog={DescribeFile(entry.AdapterLogPath)} adapterBootstrapLog={DescribeFile(entry.AdapterBootstrapLogPath)} gamePidFile={DescribeFile(entry.ConfigPath + ".game.pid")}");
            StopEntry(entry, stopProcess: wasAlive);
            names.Add(entry.Name);
            long connectedTicks = Volatile.Read(ref entry.IpcConnectedUtcTicks);
            long telemetryTicks = Volatile.Read(ref entry.LastTelemetryUtcTicks);
            bool telemetryNeverStarted = connectedTicks > 0 && telemetryTicks <= 0 &&
                DateTime.UtcNow.Ticks - connectedTicks > TimeSpan.FromMinutes(3).Ticks;
            long firstInWorldTicks = Volatile.Read(ref entry.FirstInWorldTelemetryUtcTicks);
            long loginConfirmedTicks = Volatile.Read(ref entry.ServerLoginConfirmedUtcTicks);
            bool telemetryStopped = telemetryTicks > 0 &&
                DateTime.UtcNow.Ticks - telemetryTicks > TimeSpan.FromSeconds(15).Ticks;
            bool loginTimedOut = firstInWorldTicks > 0 && loginConfirmedTicks <= 0 &&
                DateTime.UtcNow.Ticks - firstInWorldTicks > TimeSpan.FromMinutes(2).Ticks;
            string reason = loginTimedOut
                ? "TShock login did not complete within 2 minutes after entering the world"
                : telemetryNeverStarted
                    ? "client did not enter world or produce telemetry within 3 minutes"
                    : telemetryStopped
                        ? "client telemetry stopped for more than 15 seconds"
                        : entry.ConnectFailure != null
                        ? "IPC connection failed"
                        : wasAlive ? "IPC disconnected" : "client process exited";
            Plugin.LogError($"[genuine-client] {entry.Name}: {reason}; runtime detached.");
        }
        return names;
    }

    /// <summary>Returns non-secret live IPC diagnostics for /bot list.</summary>
    internal static bool TryGetStatus(string name, out string status)
    {
        RuntimeEntry? entry;
        lock (Gate)
        {
            if (!Entries.TryGetValue(name, out entry))
            {
                status = string.Empty;
                return false;
            }
        }

        string processState = IsAlive(entry.Process) ? "running" : "exited";
        string ipcState = entry.Pipe?.IsConnected == true
            ? "connected"
            : entry.ConnectFailure != null
                ? "failed:" + entry.ConnectFailure.GetType().Name
                : entry.ConnectTask?.IsCompleted == true ? "closed" : "connecting";
        long telemetryTicks = Volatile.Read(ref entry.LastTelemetryUtcTicks);
        string telemetryAge = telemetryTicks <= 0
            ? "none"
            : Math.Max(0, (DateTime.UtcNow.Ticks - telemetryTicks) / TimeSpan.TicksPerMillisecond) + "ms";

        TSPlayer? serverPlayer = TShock.Players.FirstOrDefault(p =>
            p != null && p.Active &&
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        string serverLogin = serverPlayer == null
            ? "not-connected"
            : serverPlayer.IsLoggedIn ? "logged-in" : "not-logged-in";

        int snapshots;
        int deltas;
        int lastOrder;
        lock (Gate)
        {
            snapshots = entry.WorldSnapshots;
            deltas = entry.WorldDeltas;
            lastOrder = entry.LastReportedOrderSeq > int.MaxValue
                ? int.MaxValue
                : (int)Math.Max(0, entry.LastReportedOrderSeq);
        }

        status = $"process={processState};ipc={ipcState};serverLogin={serverLogin};telemetry={telemetryAge};worldSnapshots={snapshots};worldDeltas={deltas};orderSeq={lastOrder}";
        return true;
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

    private static string DescribeFile(string path)
    {
        try
        {
            return File.Exists(path)
                ? "exists:" + new FileInfo(path).Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "missing";
        }
        catch (Exception ex)
        {
            return "error:" + ex.GetType().Name;
        }
    }

    private static void WriteRuntimeDiagnostic(string path, string message)
    {
        try
        {
            string line = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture) +
                " " + message + Environment.NewLine;
            File.AppendAllText(path, line, new UTF8Encoding(false));
        }
        catch
        {
            // Diagnostics must never prevent or interrupt client startup/shutdown.
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }
}
