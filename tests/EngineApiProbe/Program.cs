using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Program
{
    private static readonly string[] InterestingFieldFragments =
    [
        "position", "velocity", "width", "height", "control", "jump",
        "gravdir", "direction", "itemanimation", "itemtime", "itemuse",
        "mount", "grappl", "rocket", "wet", "lava", "dead", "active",
        "tile", "maxtiles", "netmode", "dedserv", "localplayer",
        "gamepad", "mouse", "keyboard", "wing", "acc", "buff",
        "life", "damage", "defense", "stat",
        "slope", "halfbrick", "liquid", "wall", "actuator",
        "platform", "rope", "solid", "frame", "hasTile"
    ];

    private static readonly string[] InterestingMethodFragments =
    [
        "update", "movement", "jump", "collision", "tilecollision",
        "solidcollision", "slope", "stepup", "walkdown", "hurt",
        "getdata", "senddata", "playercontrols", "syncplayer", "readplayer", "writeplayer",
        "itemcheck", "useitem", "checkmana", "newprojectile",
        "projectile", "strike", "checkdead", "ai", "spawn",
        "inworld", "placetile", "killtile", "initialize",
        "dedserv", "playerinput", "triggers", "cursorisbusy", "currentinputmode", "mount", "grapple",
        "wing", "accessor", "buff", "equipment",
        "tile", "solid", "slope", "stepup", "platform",
        "rope", "place", "kill", "clear", "inworld"
    ];

    private static readonly string[] LifecycleMethodFragments =
    [
        "update", "updateplayer", "updatemovement", "updatephysics",
        "movement", "physics", "jump", "fall", "collision", "controls",
        "getdata", "senddata", "playercontrols", "syncplayer",
        "itemcheck", "updateplayervisuals", "updatenpc", "ai",
        "tilecollision", "solidcollision", "newprojectile",
        "tile", "slope", "stepup", "fall", "platform", "rope",
        "initialize", "place", "kill", "inworld"
    ];

    private static readonly TypeSpec[] TargetTypes =
    [
        new("Terraria.Main", "world and global game-loop state"),
        new("Terraria.Player", "player state, movement, equipment and item use"),
        new("Terraria.Tile", "vanilla tile implementation"),
        new("Terraria.ITile", "OTAPI/TShock tile-provider interface"),
        new("Terraria.Collision", "vanilla tile/entity collision helpers"),
        new("Terraria.WorldGen", "world/tile construction and world bounds"),
        new("Terraria.ID.TileID", "vanilla tile identifiers and tile sets"),
        new("Terraria.NPC", "NPC state and AI"),
        new("Terraria.Projectile", "projectile state and AI"),
        new("Terraria.Item", "item defaults and item behaviour"),
        new("Terraria.MessageBuffer", "incoming packet decoding and player-control handling"),
        new("Terraria.NetMessage", "outgoing packet encoding and player synchronization"),
        new("Terraria.RemoteClient", "server-side remote player connection state"),
        new("Terraria.ID.MessageID", "network packet identifiers"),
        new("Terraria.GameInput.PlayerInput", "client input sampling"),
        new("Terraria.GameInput.Triggers", "client control trigger state"),
        new("Terraria.GameInput.TriggersPack", "trigger collection reset and key state"),
        new("Terraria.GameInput.TriggersSet", "trigger values and key status backing store"),
        new("Terraria.GameInput.InputMode", "input modes and movement-copy gating"),
        new("Terraria.ID.ItemID", "item identifiers"),
        new("Terraria.ID.NPCID", "NPC identifiers")
    ];

    private static int Main(string[] args)
    {
        try
        {
            Options options = ParseArguments(args);
            if (options.SelfTest)
                return RunSelfTest();

            if (options.Assemblies.Count == 0)
            {
                PrintUsage();
                return 2;
            }

            string outputDirectory = Path.GetFullPath(options.OutputDirectory);
            Directory.CreateDirectory(outputDirectory);

            var reports = new List<AssemblyReport>();
            foreach (string input in options.Assemblies)
            {
                string path = Path.GetFullPath(input);
                if (!File.Exists(path))
                    throw new FileNotFoundException("Game assembly was not found.", path);

                AssemblyReport report = ScanAssembly(path, options.SearchDirectories);
                reports.Add(report);

                string fileName = $"{SanitizeFileName(report.AssemblyName)}-{SanitizeFileName(report.AssemblyVersion)}.json";
                string reportPath = Path.Combine(outputDirectory, fileName);
                File.WriteAllText(reportPath, JsonSerializer.Serialize(report, JsonOptions));
                PrintSummary(report, reportPath);
            }

            string indexPath = Path.Combine(outputDirectory, "index.json");
            File.WriteAllText(indexPath, JsonSerializer.Serialize(reports, JsonOptions));
            Console.WriteLine();
            Console.WriteLine($"Reports saved to: {outputDirectory}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"ERROR: {exception.GetType().Name}: {exception.Message}");
            return 1;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static Options ParseArguments(string[] args)
    {
        var options = new Options();
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            switch (argument)
            {
                case "--self-test":
                    options.SelfTest = true;
                    break;
                case "--client":
                case "--server":
                    if (++index >= args.Length)
                        throw new ArgumentException($"Missing path after {argument}.");
                    options.Assemblies.Add(args[index]);
                    break;
                case "--out":
                    if (++index >= args.Length)
                        throw new ArgumentException("Missing path after --out.");
                    options.OutputDirectory = args[index];
                    break;
                case "--search-dir":
                    if (++index >= args.Length)
                        throw new ArgumentException("Missing path after --search-dir.");
                    options.SearchDirectories.Add(args[index]);
                    break;
                case "--help":
                case "-h":
                    PrintUsage();
                    Environment.Exit(0);
                    break;
                default:
                    throw new ArgumentException($"Unknown argument: {argument}");
            }
        }

        return options;
    }

    private static AssemblyReport ScanAssembly(string path, IEnumerable<string> extraSearchDirectories)
    {
        string[] searchDirectories = BuildSearchDirectories(path, extraSearchDirectories);
        using var resolver = new DefaultAssemblyResolver();
        foreach (string directory in searchDirectories)
            resolver.AddSearchDirectory(directory);

        Console.WriteLine($"  Assembly resolver directories: {string.Join("; ", searchDirectories)}");

        using ModuleDefinition module = ModuleDefinition.ReadModule(
            path,
            new ReaderParameters
            {
                AssemblyResolver = resolver,
                InMemory = true,
                ReadingMode = ReadingMode.Deferred,
                ReadSymbols = false
            });

        string assemblyName = module.Assembly?.Name.Name
            ?? Path.GetFileNameWithoutExtension(path);
        string assemblyVersion = module.Assembly?.Name.Version?.ToString() ?? "unknown";

        var typeReports = new List<TypeReport>();
        foreach (TypeSpec spec in TargetTypes)
        {
            TypeDefinition? type = module.GetType(spec.FullName);
            if (type == null)
            {
                typeReports.Add(new TypeReport(
                    spec.FullName,
                    spec.Purpose,
                    false,
                    null,
                    [],
                    [],
                    []));
                continue;
            }

            var fields = type.Fields
                .Where(field => type.IsEnum || type.FullName == "Terraria.ID.MessageID" ||
                    ContainsAny(field.Name, InterestingFieldFragments))
                .OrderBy(field => field.Name, StringComparer.Ordinal)
                .Take(type.FullName == "Terraria.ID.MessageID" ? 512 : type.IsEnum ? 128 : 160)
                .Select(field => new FieldReport(
                    field.Name,
                    field.FieldType.FullName,
                    field.IsStatic,
                    field.Attributes.ToString(),
                    field.HasConstant
                        ? Convert.ToString(field.Constant, System.Globalization.CultureInfo.InvariantCulture)
                        : null))
                .ToArray();

            var methods = type.Methods
                .Where(method => ContainsAny(method.Name, InterestingMethodFragments))
                .OrderBy(method => MethodSortKey(method.Name))
                .ThenBy(method => method.Name, StringComparer.Ordinal)
                .Take(600)
                .Select(DescribeMethod)
                .ToArray();

            typeReports.Add(new TypeReport(
                type.FullName,
                spec.Purpose,
                true,
                type.BaseType?.FullName,
                fields,
                methods,
                type.Interfaces.Select(x => x.InterfaceType.FullName).ToArray()));
        }

        var references = module.AssemblyReferences
            .Select(reference => new AssemblyReferenceReport(
                reference.Name,
                reference.Version.ToString()))
            .OrderBy(reference => reference.Name, StringComparer.Ordinal)
            .ToArray();

        CallSiteReport[] relevantCallSites = FindRelevantCallSites(module);
        PlayerUpdateDependencyAudit playerUpdateAudit = AuditPlayerUpdateDependencies(module);
        FieldAccessReport[] relevantFieldAccesses = FindRelevantFieldAccesses(module);
        MethodBodyReport[] importantMethodBodies = CaptureImportantMethodBodies(module);

        return new AssemblyReport(
            path,
            assemblyName,
            assemblyVersion,
            module.Name,
            module.Mvid.ToString("D"),
            module.Architecture.ToString(),
            module.Runtime.ToString(),
            DateTimeOffset.UtcNow,
            typeReports.ToArray(),
            references,
            relevantCallSites,
            relevantFieldAccesses,
            importantMethodBodies,
            playerUpdateAudit.Methods,
            playerUpdateAudit.FieldAccesses,
            playerUpdateAudit.ExternalCalls,
            playerUpdateAudit.Complete,
            playerUpdateAudit.MaxDepthReached);
    }

    private static CallSiteReport[] FindRelevantCallSites(ModuleDefinition module)
    {
        var callSites = new List<CallSiteReport>();

        foreach (TypeDefinition callerType in EnumerateTypes(module.Types))
        {
            foreach (MethodDefinition callerMethod in callerType.Methods)
            {
                if (!callerMethod.HasBody)
                    continue;

                foreach (Instruction instruction in callerMethod.Body.Instructions)
                {
                    if (instruction.Operand is not MethodReference target ||
                        !IsRelevantCallTarget(target))
                        continue;

                    callSites.Add(new CallSiteReport(
                        callerType.FullName,
                        callerMethod.FullName,
                        target.FullName));
                }
            }
        }

        return callSites
            .OrderBy(site => site.TargetMethod, StringComparer.Ordinal)
            .ThenBy(site => site.CallerType, StringComparer.Ordinal)
            .ThenBy(site => site.CallerMethod, StringComparer.Ordinal)
            .ToArray();
    }

    private const int PlayerUpdateDependencyMethodLimit = 20000;
    private const int PlayerUpdateDependencyDepthLimit = 16;

    private sealed record PlayerUpdateDependencyAudit(
        string[] Methods,
        FieldAccessReport[] FieldAccesses,
        string[] ExternalCalls,
        bool Complete,
        int MaxDepthReached);

    private static PlayerUpdateDependencyAudit AuditPlayerUpdateDependencies(ModuleDefinition module)
    {
        var methodsByFullName = EnumerateTypes(module.Types)
            .SelectMany(type => type.Methods)
            .Where(method => method.HasBody)
            .GroupBy(method => method.FullName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var methodsBySimpleSignature = methodsByFullName.Values
            .GroupBy(method => BuildMethodLookupKey(
                method.DeclaringType.FullName, method.Name, method.Parameters.Count),
                StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        MethodDefinition? entry = methodsByFullName.Values.FirstOrDefault(method =>
            method.DeclaringType.FullName == "Terraria.Player" && method.Name == "Update");
        if (entry == null)
            return new PlayerUpdateDependencyAudit([], [], [], false, 0);

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<(MethodDefinition Method, int Depth)>();
        var externalCalls = new HashSet<string>(StringComparer.Ordinal);
        bool complete = true;
        int maxDepthReached = 0;
        pending.Enqueue((entry, 0));

        while (pending.Count > 0)
        {
            if (visited.Count >= PlayerUpdateDependencyMethodLimit)
            {
                complete = false;
                break;
            }

            (MethodDefinition method, int depth) = pending.Dequeue();
            if (!visited.Add(method.FullName))
                continue;

            maxDepthReached = Math.Max(maxDepthReached, depth);
            foreach (Instruction instruction in method.Body!.Instructions)
            {
                if (instruction.Operand is not MethodReference target)
                    continue;

                MethodReference elementTarget = target is GenericInstanceMethod generic
                    ? generic.ElementMethod
                    : target;
                MethodDefinition? dependency = null;
                if (!methodsByFullName.TryGetValue(elementTarget.FullName, out dependency))
                {
                    string lookupKey = BuildMethodLookupKey(
                        elementTarget.DeclaringType.FullName,
                        elementTarget.Name,
                        elementTarget.Parameters.Count);
                    if (methodsBySimpleSignature.TryGetValue(lookupKey, out MethodDefinition[]? candidates) &&
                        candidates.Length == 1)
                        dependency = candidates[0];
                }

                if (dependency == null)
                {
                    externalCalls.Add(target.FullName);
                    continue;
                }

                if (visited.Contains(dependency.FullName))
                    continue;
                if (depth >= PlayerUpdateDependencyDepthLimit)
                {
                    complete = false;
                    continue;
                }

                pending.Enqueue((dependency, depth + 1));
            }
        }

        string[] methodNames = visited.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        FieldAccessReport[] fieldAccesses = FindPlayerUpdateDependencyFieldAccesses(module, methodNames);
        return new PlayerUpdateDependencyAudit(
            methodNames,
            fieldAccesses,
            externalCalls.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            complete,
            maxDepthReached);
    }

    private static string BuildMethodLookupKey(string declaringType, string name, int parameterCount)
        => declaringType + "|" + name + "|" + parameterCount.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static FieldAccessReport[] FindPlayerUpdateDependencyFieldAccesses(
        ModuleDefinition module,
        IReadOnlyCollection<string> dependencyMethods)
    {
        var methodNames = new HashSet<string>(dependencyMethods, StringComparer.Ordinal);
        var accesses = new List<FieldAccessReport>();

        foreach (TypeDefinition callerType in EnumerateTypes(module.Types))
        {
            foreach (MethodDefinition callerMethod in callerType.Methods)
            {
                if (!callerMethod.HasBody || !methodNames.Contains(callerMethod.FullName))
                    continue;

                foreach (Instruction instruction in callerMethod.Body!.Instructions)
                {
                    if (instruction.Operand is not FieldReference field)
                        continue;

                    string access = instruction.OpCode.Code switch
                    {
                        Code.Stfld or Code.Stsfld => "write",
                        Code.Ldfld or Code.Ldsfld or Code.Ldflda or Code.Ldsflda => "read",
                        _ => "reference"
                    };

                    accesses.Add(new FieldAccessReport(
                        callerType.FullName,
                        callerMethod.FullName,
                        instruction.Offset,
                        access,
                        field.FullName));
                }
            }
        }

        return accesses
            .OrderBy(access => access.Field, StringComparer.Ordinal)
            .ThenBy(access => access.CallerType, StringComparer.Ordinal)
            .ThenBy(access => access.CallerMethod, StringComparer.Ordinal)
            .ThenBy(access => access.Offset)
            .ToArray();
    }

    private static FieldAccessReport[] FindRelevantFieldAccesses(ModuleDefinition module)
    {
        var accesses = new List<FieldAccessReport>();

        foreach (TypeDefinition callerType in EnumerateTypes(module.Types))
        {
            foreach (MethodDefinition callerMethod in callerType.Methods)
            {
                if (!callerMethod.HasBody)
                    continue;

                foreach (Instruction instruction in callerMethod.Body.Instructions)
                {
                    if (instruction.Operand is not FieldReference field)
                        continue;

                    bool playerControl =
                        field.DeclaringType.FullName == "Terraria.Player" &&
                        field.Name.StartsWith("control", StringComparison.OrdinalIgnoreCase);
                    bool triggerState =
                        field.DeclaringType.FullName.StartsWith("Terraria.GameInput.Triggers", StringComparison.Ordinal) ||
                        (field.DeclaringType.FullName == "Terraria.GameInput.PlayerInput" &&
                         field.Name.Contains("Triggers", StringComparison.OrdinalIgnoreCase));
                    if (!playerControl && !triggerState)
                        continue;

                    string access = instruction.OpCode.Code switch
                    {
                        Code.Stfld or Code.Stsfld => "write",
                        Code.Ldfld or Code.Ldsfld or Code.Ldflda or Code.Ldsflda => "read",
                        _ => "reference"
                    };

                    accesses.Add(new FieldAccessReport(
                        callerType.FullName,
                        callerMethod.FullName,
                        instruction.Offset,
                        access,
                        field.FullName));
                }
            }
        }

        return accesses
            .OrderBy(access => access.Field, StringComparer.Ordinal)
            .ThenBy(access => access.CallerType, StringComparer.Ordinal)
            .ThenBy(access => access.CallerMethod, StringComparer.Ordinal)
            .ThenBy(access => access.Offset)
            .ToArray();
    }

    private static MethodBodyReport[] CaptureImportantMethodBodies(ModuleDefinition module)
    {
        var methodBodies = new List<MethodBodyReport>();

        var targets = new HashSet<string>(StringComparer.Ordinal)
        {
            "Terraria.Main::DoUpdate",
            "Terraria.Main::Initialize",
            "Terraria.Main::Initialize_AlmostEverything",
            "Terraria.Main::Initialize_Entities",
            "Terraria.Main::Initialize_Items",
            "Terraria.Main::Initialize_TileAndNPCData1",
            "Terraria.Main::Initialize_TileAndNPCData2",
            "Terraria.Main::PostContentLoadInitialize",
            "Terraria.Main::SetTileValue",
            "Terraria.Main::DoUpdate_HandleInput",
            "Terraria.Main::mfwh_DoUpdate_HandleInput",
            "Terraria.Main::.cctor",
            "Terraria.Main::.ctor",
            "Terraria.Player::.ctor",
            "Terraria.NPC::.ctor",
            "Terraria.Projectile::.ctor",
            "Terraria.Item::.ctor",
            "Terraria.GameInput.PlayerInput::.cctor",
            "Terraria.GameInput.TriggersPack::Reset",
            "Terraria.GameInput.TriggersPack::.cctor",
            "Terraria.GameInput.TriggersPack::Update",
            "Terraria.GameInput.TriggersSet::Reset",
            "Terraria.GameInput.TriggersSet::CloneFrom",
            "Terraria.GameInput.PlayerInput::MouseInput",
            "Terraria.GameInput.PlayerInput::KeyboardInput",
            "Terraria.GameInput.PlayerInput::GamePadInput",
            "Terraria.GameInput.PlayerInput::PostInput",
            "Terraria.GameInput.PlayerInput::get_CursorIsBusy",
            "Terraria.GameInput.PlayerInput::get_CurrentInputMode",
            "Terraria.GameInput.PlayerInput::get_InBuildingMode",
            "Terraria.GameInput.TriggersSet::CopyInto",
            "Terraria.GameInput.TriggersSet::CopyIntoDuringChat",
            "Terraria.Main::DoUpdateInWorld",
            "Terraria.Main::DoUpdateInWorld_Inner",
            "Terraria.Main::UpdateWorld_Players",
            "Terraria.Main::mfwh_DoUpdateInWorld",
            "Terraria.Main::mfwh_DoUpdateInWorld_Inner",
            "Terraria.Main::mfwh_UpdateWorld_Players",
            "Terraria.Player::Update",
            "Terraria.Player::HorizontalMovement",
            "Terraria.Player::JumpMovement",
            "Terraria.Player::SlopeDownMovement",
            "Terraria.Player::StepUp",
            "Terraria.Player::ResetFloorFlags",
            "Terraria.Player::Spawn",
            "Terraria.Tile::.ctor",
            "Terraria.Tile::ClearEverything",
            "Terraria.Tile::ClearTile",
            "Terraria.Tile::active",
            "Terraria.Tile::inActive",
            "Terraria.Tile::halfBrick",
            "Terraria.Tile::slope",
            "Terraria.Tile::liquid",
            "Terraria.Tile::liquidType",
            "Terraria.WorldGen::PlaceTile",
            "Terraria.WorldGen::KillTile",
            "Terraria.WorldGen::InWorld",
            "Terraria.Collision::TileCollision",
            "Terraria.Collision::SolidCollision",
            "Terraria.Collision::IsWorldPointSolid",
            "Terraria.Player::DryCollision",
            "Terraria.Player::TileCollision",
            "Terraria.Player::SlopingCollision",
            "Terraria.MessageBuffer::GetData",
            "Terraria.NetMessage::SendData",
            "Terraria.NetMessage::TrySendData"
        };

        foreach (TypeDefinition type in EnumerateTypes(module.Types))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                string key = type.FullName + "::" + method.Name;
                bool isPlayerInputUpdate =
                    type.FullName == "Terraria.GameInput.PlayerInput" &&
                    method.Name.Contains("Update", StringComparison.OrdinalIgnoreCase);
                bool isPlayerInputPipeline =
                    type.FullName == "Terraria.GameInput.PlayerInput" &&
                    (method.Name.Contains("Input", StringComparison.OrdinalIgnoreCase) ||
                     method.Name.Contains("Trigger", StringComparison.OrdinalIgnoreCase) ||
                     method.Name.Contains("Post", StringComparison.OrdinalIgnoreCase));
                bool isTriggerLifecycle =
                    type.FullName.StartsWith("Terraria.GameInput.Triggers", StringComparison.Ordinal) &&
                    (method.Name.Contains("Reset", StringComparison.OrdinalIgnoreCase) ||
                     method.Name.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                     method.Name.Contains("Clone", StringComparison.OrdinalIgnoreCase));
                bool isControlBridge =
                    method.HasBody &&
                    method.Body!.Instructions.Any(instruction =>
                        (instruction.Operand is FieldReference field &&
                         ((field.DeclaringType.FullName == "Terraria.Player" &&
                           field.Name.StartsWith("control", StringComparison.OrdinalIgnoreCase)) ||
                          field.DeclaringType.FullName.StartsWith("Terraria.GameInput.Triggers", StringComparison.Ordinal))) ||
                        (instruction.Operand is MethodReference call &&
                         call.DeclaringType.FullName.StartsWith("Terraria.GameInput.Triggers", StringComparison.Ordinal)));
                bool isMainUpdatePipeline =
                    type.FullName == "Terraria.Main" &&
                    (method.Name.StartsWith("DoUpdate", StringComparison.OrdinalIgnoreCase) ||
                     method.Name.StartsWith("mfwh_DoUpdate", StringComparison.OrdinalIgnoreCase));
                bool isMainTickHookInvoker =
                    type.FullName == "Terraria.Main" &&
                    method.HasBody &&
                    method.Body!.Instructions.Any(instruction =>
                        instruction.Operand is FieldReference field &&
                        (field.Name.Contains("OnTickForInternalCodeOnly", StringComparison.Ordinal) ||
                         field.Name.Contains("OnTickForThirdPartySoftwareOnly", StringComparison.Ordinal)));
                bool isMobilityBootstrapMethod =
                    (type.FullName == "Terraria.Main" &&
                     method.Name is "Initialize" or "Initialize_AlmostEverything" or
                         "Initialize_Entities" or "Initialize_Items" or
                         "Initialize_TileAndNPCData1" or "Initialize_TileAndNPCData2" or
                         "PostContentLoadInitialize" or "SetTileValue") ||
                    (type.FullName == "Terraria.Player" &&
                     method.Name is "HorizontalMovement" or "JumpMovement" or
                         "SlopeDownMovement" or "StepUp" or "ResetFloorFlags" or "Spawn") ||
                    (type.FullName == "Terraria.Tile" &&
                     method.Name is ".ctor" or "ClearEverything" or "ClearTile" or
                         "active" or "inActive" or "halfBrick" or "slope" or
                         "liquid" or "liquidType") ||
                    (type.FullName == "Terraria.WorldGen" &&
                     method.Name is "PlaceTile" or "KillTile" or "InWorld") ||
                    (type.FullName == "Terraria.Collision" &&
                     method.Name is "TileCollision" or "SolidCollision" or "IsWorldPointSolid");
                bool isGameTypeInitializer =
                    method.Name == ".cctor" &&
                    (type.FullName == "Terraria.Main" ||
                     type.FullName == "Terraria.Player" ||
                     type.FullName == "Terraria.NPC" ||
                     type.FullName == "Terraria.Projectile" ||
                     type.FullName == "Terraria.Item" ||
                     type.FullName == "Terraria.GameInput.PlayerInput" ||
                     type.FullName == "Terraria.GameInput.TriggersPack");

                if ((!targets.Contains(key) && !isPlayerInputUpdate &&
                     !isPlayerInputPipeline && !isTriggerLifecycle && !isControlBridge &&
                     !isMainUpdatePipeline && !isMainTickHookInvoker &&
                     !isMobilityBootstrapMethod && !isGameTypeInitializer) ||
                    !method.HasBody)
                    continue;

                string[] instructions = method.Body!.Instructions
                    .Select(instruction => instruction.ToString())
                    .ToArray();

                methodBodies.Add(new MethodBodyReport(
                    type.FullName,
                    method.FullName,
                    method.Body!.CodeSize,
                    instructions));
            }
        }

        return methodBodies
            .OrderBy(body => body.DeclaringType, StringComparer.Ordinal)
            .ThenBy(body => body.Method, StringComparer.Ordinal)
            .ToArray();
    }

    private static IEnumerable<TypeDefinition> EnumerateTypes(IEnumerable<TypeDefinition> types)
    {
        foreach (TypeDefinition type in types)
        {
            yield return type;

            foreach (TypeDefinition nestedType in EnumerateTypes(type.NestedTypes))
                yield return nestedType;
        }
    }

    private static bool IsRelevantCallTarget(MethodReference target)
    {
        if (target.DeclaringType.FullName == "Terraria.Player" &&
            target.Name is "Update" or "HorizontalMovement" or "JumpMovement" or
                "SlopeDownMovement" or "StepUp" or "TileCollision")
            return true;

        if (target.DeclaringType.FullName == "Terraria.Collision" &&
            target.Name is "TileCollision" or "SolidCollision" or "IsWorldPointSolid")
            return true;

        if (target.DeclaringType.FullName == "Terraria.WorldGen" &&
            target.Name is "PlaceTile" or "KillTile" or "InWorld")
            return true;

        if (target.DeclaringType.FullName == "Terraria.Tile")
            return true;

        if (target.DeclaringType.FullName == "Terraria.MessageBuffer" &&
            target.Name == "GetData")
            return true;

        if (target.DeclaringType.FullName.StartsWith("Terraria.GameInput.Triggers", StringComparison.Ordinal) ||
            target.DeclaringType.FullName == "Terraria.GameInput.PlayerInput")
            return true;

        if (target.DeclaringType.FullName == "Terraria.GameInput.PlayerInput" &&
            target.Name.Contains("Update", StringComparison.OrdinalIgnoreCase))
            return true;

        if (target.DeclaringType.FullName == "Terraria.NetMessage" &&
            target.Name is "SendData" or "TrySendData")
            return true;

        if (target.DeclaringType.FullName != "Terraria.Main")
            return false;

        return target.Name is "Update" or "DoUpdate" or "DoUpdateInWorld" or
            "DoUpdateInWorld_Inner" or "mfwh_DoUpdateInWorld_Inner" or
            "UpdateWorld_Players" or "mfwh_UpdateWorld_Players" or
            "ShouldUpdateEntities" or "UpdatePlayers" or "UpdateNPCs" or
            "UpdateProjectiles" or "Initialize" or "Initialize_AlmostEverything" or
            "Initialize_Entities" or "Initialize_Items" or
            "Initialize_TileAndNPCData1" or "Initialize_TileAndNPCData2" or
            "PostContentLoadInitialize" or "SetTileValue";
    }

    private static string[] BuildSearchDirectories(
        string assemblyPath,
        IEnumerable<string> extraSearchDirectories)
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddDirectory(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return;

            string fullPath = Path.GetFullPath(directory);
            if (Directory.Exists(fullPath))
                directories.Add(fullPath);
        }

        string assemblyDirectory = Path.GetDirectoryName(assemblyPath)
            ?? Directory.GetCurrentDirectory();
        AddDirectory(assemblyDirectory);

        // Terraria's client/server distributions keep most managed dependencies
        // beside the main assembly. TShock layouts may put them one level above,
        // or in sibling folders such as ServerPlugins and Libraries.
        string? parentDirectory = Directory.GetParent(assemblyDirectory)?.FullName;
        AddDirectory(parentDirectory);

        if (Directory.Exists(assemblyDirectory))
        {
            foreach (string child in Directory.EnumerateDirectories(assemblyDirectory))
                AddDirectory(child);
        }

        // Do not enumerate every sibling of the parent directory. For a Steam
        // install this would pull every installed game into the resolver search
        // path; the assembly directory, its parent and its own child folders are
        // sufficient for the layouts supported by this probe.

        foreach (string directory in extraSearchDirectories)
            AddDirectory(directory);

        return directories.OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static MethodReport DescribeMethod(MethodDefinition method)
    {
        string[] calls = [];
        string[] fields = [];

        if (method.HasBody && IsLifecycleMethod(method.Name))
        {
            bool isPlayerOrMainTick =
                (method.DeclaringType.FullName == "Terraria.Player" ||
                 method.DeclaringType.FullName == "Terraria.Main") &&
                method.Name.Contains("Update", StringComparison.OrdinalIgnoreCase);

            // Player.Update and Main.DoUpdate have large bodies. Preserve enough
            // direct calls to inspect the real tick chain instead of silently
            // truncating movement/collision calls after the first 120 entries.
            int referenceLimit = isPlayerOrMainTick ? 1600 :
                method.Name.Equals("GetData", StringComparison.OrdinalIgnoreCase) ||
                method.Name.Equals("SendData", StringComparison.OrdinalIgnoreCase) ? 600 : 120;
            calls = method.Body.Instructions
                .Select(instruction => instruction.Operand)
                .OfType<MethodReference>()
                .Select(reference => reference.FullName)
                .Distinct(StringComparer.Ordinal)
                .Take(referenceLimit)
                .ToArray();

            fields = method.Body.Instructions
                .Select(instruction => instruction.Operand)
                .OfType<FieldReference>()
                .Select(reference => reference.FullName)
                .Distinct(StringComparer.Ordinal)
                .Take(referenceLimit)
                .ToArray();
        }

        return new MethodReport(
            method.Name,
            method.ReturnType.FullName,
            method.IsStatic,
            method.IsVirtual,
            method.HasBody,
            method.Attributes.ToString(),
            method.Parameters.Select(parameter =>
                $"{parameter.ParameterType.FullName} {parameter.Name}").ToArray(),
            calls,
            fields);
    }

    private static bool IsLifecycleMethod(string methodName)
        => ContainsAny(methodName, LifecycleMethodFragments);

    private static bool ContainsAny(string value, IEnumerable<string> fragments)
    {
        foreach (string fragment in fragments)
        {
            if (value.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static int MethodSortKey(string methodName)
    {
        string name = methodName.ToLowerInvariant();

        // Keep the actual tick entry points ahead of the many ItemCheck_* helpers.
        // The previous ordering put ItemCheck first and the 180-method cap could
        // hide Player.Update / Main.Update from the report.
        if (name == "update")
            return 0;
        if (name == "updatemovement")
            return 1;
        if (name == "playercontrols")
            return 2;
        if (name == "updateplayer")
            return 3;
        if (name == "updatenpc" || name == "updatenpcs" || name == "update_npcs")
            return 4;
        if (name.StartsWith("update", StringComparison.Ordinal))
            return 5;
        if (name.Contains("movement", StringComparison.Ordinal) ||
            name.Contains("physics", StringComparison.Ordinal))
            return 6;
        if (name.Contains("collision", StringComparison.Ordinal))
            return 7;
        if (name.Contains("jump", StringComparison.Ordinal))
            return 8;
        if (name.Contains("itemcheck", StringComparison.Ordinal))
            return 30;
        if (name.Contains("ai", StringComparison.Ordinal))
            return 40;
        return 50;
    }

    private static void PrintSummary(AssemblyReport report, string reportPath)
    {
        Console.WriteLine();
        Console.WriteLine($"{report.AssemblyName} {report.AssemblyVersion}");
        Console.WriteLine($"  File: {report.InputPath}");
        Console.WriteLine($"  Runtime: {report.Runtime}; architecture: {report.Architecture}");
        Console.WriteLine($"  Relevant reverse call sites: {report.RelevantCallSites.Length}");
        int movementReads = report.PlayerUpdateDependencyFieldAccesses.Count(access => access.Access == "read");
        int movementWrites = report.PlayerUpdateDependencyFieldAccesses.Count(access => access.Access == "write");
        Console.WriteLine($"  Player.Update call graph: {report.PlayerUpdateDependencyMethods.Length} methods, " +
                          $"{report.PlayerUpdateDependencyFieldAccesses.Length} field accesses " +
                          $"(reads={movementReads}, writes={movementWrites}), " +
                          $"externalTargets={report.PlayerUpdateExternalCalls.Length}, " +
                          $"complete={report.PlayerUpdateDependencyGraphComplete}, " +
                          $"depth={report.PlayerUpdateDependencyGraphMaxDepth}");

        foreach (TypeReport type in report.Types)
        {
            if (type.Found)
                Console.WriteLine($"  FOUND  {type.FullName}: {type.CandidateMethods.Length} method candidates, {type.InterestingFields.Length} fields");
            else
                Console.WriteLine($"  absent {type.FullName}");
        }

        Console.WriteLine($"  Report: {reportPath}");
    }

    private static string SanitizeFileName(string value)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            value = value.Replace(invalid, '_');

        return value.Replace(' ', '_');
    }

    private static int RunSelfTest()
    {
        if (!ContainsAny("Player.UpdateMovement", InterestingMethodFragments))
            throw new InvalidOperationException("Movement method filter rejected a movement method.");
        if (!ContainsAny("Collision.TileCollision", InterestingMethodFragments))
            throw new InvalidOperationException("Collision method filter rejected a collision method.");
        if (!ContainsAny("velocity", InterestingFieldFragments))
            throw new InvalidOperationException("Physics field filter rejected velocity.");
        if (!ContainsAny("itemAnimation", InterestingFieldFragments))
            throw new InvalidOperationException("Combat field filter rejected itemAnimation.");
        if (!IsLifecycleMethod("UpdatePlayer"))
            throw new InvalidOperationException("Lifecycle method filter rejected UpdatePlayer.");
        if (PlayerUpdateDependencyMethodLimit < 4096 ||
            PlayerUpdateDependencyDepthLimit < 8 ||
            BuildMethodLookupKey("Terraria.Player", "Update", 1) != "Terraria.Player|Update|1")
            throw new InvalidOperationException("Player.Update dependency audit limits or method lookup are invalid.");

        if (TargetTypes.All(type => type.FullName != "Terraria.Player") ||
            TargetTypes.All(type => type.FullName != "Terraria.Tile") ||
            TargetTypes.All(type => type.FullName != "Terraria.ITile") ||
            TargetTypes.All(type => type.FullName != "Terraria.Collision") ||
            TargetTypes.All(type => type.FullName != "Terraria.WorldGen") ||
            TargetTypes.All(type => type.FullName != "Terraria.NPC") ||
            TargetTypes.All(type => type.FullName != "Terraria.GameInput.TriggersSet"))
            throw new InvalidOperationException("Player/NPC type catalog is incomplete.");

        var fixture = new AssemblyReport(
            "selftest",
            "TerrariaFixture",
            "0.0.0",
            "fixture.dll",
            Guid.Empty.ToString("D"),
            "I386",
            "Net_4_0",
            DateTimeOffset.UnixEpoch,
            [
                new TypeReport(
                    "Terraria.Player",
                    "fixture",
                    true,
                    "System.Object",
                    [new FieldReport("velocity", "Microsoft.Xna.Framework.Vector2", false, "Public", null)],
                    [new MethodReport("Update", "System.Void", false, true, true, "Public", [], ["System.Void Terraria.Player::Update()"], [])],
                    [])
            ],
            [],
            [],
            [new FieldAccessReport("Terraria.Player", "Terraria.Player::Update", 12, "read", "System.Boolean Terraria.Player::controlLeft")],
            [],
            ["System.Void Terraria.Player::Update(System.Int32)"],
            [new FieldAccessReport("Terraria.Player", "System.Void Terraria.Player::Update(System.Int32)", 20, "read", "Microsoft.Xna.Framework.Vector2 Terraria.Player::velocity")],
            [],
            true,
            0);

        string json = JsonSerializer.Serialize(fixture, JsonOptions);
        AssemblyReport? restored = JsonSerializer.Deserialize<AssemblyReport>(json, JsonOptions);
        if (restored?.Types.Length != 1 ||
            restored.Types[0].FullName != "Terraria.Player" ||
            restored.Types[0].CandidateMethods.Length != 1 ||
            restored.RelevantFieldAccesses.Length != 1 ||
            restored.RelevantFieldAccesses[0].Field != "System.Boolean Terraria.Player::controlLeft" ||
            restored.PlayerUpdateDependencyMethods.Length != 1 ||
            restored.PlayerUpdateDependencyFieldAccesses.Length != 1 ||
            restored.PlayerUpdateDependencyFieldAccesses[0].Field != "Microsoft.Xna.Framework.Vector2 Terraria.Player::velocity" ||
            restored.PlayerUpdateExternalCalls.Length != 0 ||
            !restored.PlayerUpdateDependencyGraphComplete ||
            restored.PlayerUpdateDependencyGraphMaxDepth != 0)
            throw new InvalidOperationException("Engine API report JSON round-trip failed.");

        Console.WriteLine("Headless Terraria API probe self-test passed.");
        Console.WriteLine("This validates the metadata probe only; it does not simulate game physics.");
        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("TerrariaBot headless engine API probe");
        Console.WriteLine("  --client <path>  Inspect the installed Terraria.exe assembly.");
        Console.WriteLine("  --server <path>  Inspect TerrariaServer.dll / TerrariaServer.exe.");
        Console.WriteLine("  --out <folder>   Output directory (default: local/tests/engine-api).");
        Console.WriteLine("  --search-dir <folder> Add an extra managed assembly search directory (repeatable).");
        Console.WriteLine("  --self-test      Run probe self-tests without game assemblies.");
    }

    private sealed class Options
    {
        internal bool SelfTest { get; set; }
        internal string OutputDirectory { get; set; } = Path.Combine("local", "tests", "engine-api");
        internal List<string> Assemblies { get; } = [];
        internal List<string> SearchDirectories { get; } = [];
    }

    private sealed record TypeSpec(string FullName, string Purpose);

    private sealed record AssemblyReport(
        string InputPath,
        string AssemblyName,
        string AssemblyVersion,
        string ModuleName,
        string ModuleVersionId,
        string Architecture,
        string Runtime,
        DateTimeOffset InspectedAtUtc,
        TypeReport[] Types,
        AssemblyReferenceReport[] References,
        CallSiteReport[] RelevantCallSites,
        FieldAccessReport[] RelevantFieldAccesses,
        MethodBodyReport[] ImportantMethodBodies,
        string[] PlayerUpdateDependencyMethods,
        FieldAccessReport[] PlayerUpdateDependencyFieldAccesses,
        string[] PlayerUpdateExternalCalls,
        bool PlayerUpdateDependencyGraphComplete,
        int PlayerUpdateDependencyGraphMaxDepth);

    private sealed record TypeReport(
        string FullName,
        string Purpose,
        bool Found,
        string? BaseType,
        FieldReport[] InterestingFields,
        MethodReport[] CandidateMethods,
        string[] Interfaces);

    private sealed record FieldReport(
        string Name,
        string FieldType,
        bool IsStatic,
        string Attributes,
        string? ConstantValue);

    private sealed record MethodReport(
        string Name,
        string ReturnType,
        bool IsStatic,
        bool IsVirtual,
        bool HasBody,
        string Attributes,
        string[] Parameters,
        string[] Calls,
        string[] FieldReferences);

    private sealed record AssemblyReferenceReport(string Name, string Version);

    private sealed record CallSiteReport(
        string CallerType,
        string CallerMethod,
        string TargetMethod);

    private sealed record FieldAccessReport(
        string CallerType,
        string CallerMethod,
        int Offset,
        string Access,
        string Field);

    private sealed record MethodBodyReport(
        string DeclaringType,
        string Method,
        int CodeSize,
        string[] Instructions);
}
