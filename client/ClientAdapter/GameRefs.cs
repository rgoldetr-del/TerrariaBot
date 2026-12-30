using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace TerrariaBot.ClientAdapter
{
    internal sealed class GameSnapshot
    {
        public bool GameMenu;
        public bool GamePaused;
        public int NetMode;
        public bool InWorld;
        public bool BlockInput;
        public bool BlockMouse;
        public bool DrawingPlayerChat;
        public bool EditSign;
        public bool EditChest;
        public bool MapFullscreen;
        public bool PlayerInventory;
        public bool LocalPlayerPresent;
        public bool PlayerActive;
        public bool PlayerDead;
        public bool PlayerGhost;
        public bool PlayerCced;
        public int Spectating;
        public bool IsControlledByFilm;
        public bool IsOperatingAnotherEntity;
        public bool MouseInterface;
        public int InputMode;
        public bool CursorIsBusy;
        public float Gravity;
        public float RunAcceleration;
        public float RunSlowdown;
        public float MaxRunSpeed;
        public float AccRunSpeed;
        public float JumpSpeed;
        public int JumpHeight;
        public int JumpCounter;
        public bool ReleaseJump;
        public bool OnWrongGround;
        public bool Sliding;
        public bool TriggerLeft;
        public bool TriggerRight;
        public bool TriggerJump;
        public string PlayerName;
        public float X;
        public float Y;
        public int Width;
        public int Height;
        public float Vx;
        public float Vy;
        public int Life;
        public int MaxLife;
        public int Mana;
        public int MaxMana;
        public int SelectedSlot;
        public int SelectedItemType;
        public bool ControlLeft;
        public bool ControlRight;
        public bool ControlJump;
        public bool ControlUseItem;
        public bool ControlUseTile;
        public List<PlayerItemDto> Inventory = new List<PlayerItemDto>();
        public List<PlayerItemDto> Armor = new List<PlayerItemDto>();
        public List<PlayerItemDto> Dyes = new List<PlayerItemDto>();
        public List<PlayerItemDto> MiscEquipment = new List<PlayerItemDto>();
        public List<PlayerItemDto> MiscDyes = new List<PlayerItemDto>();
        public float GravDir = 1f;
        public int Direction = 1;
        public bool Wet;
        public bool HoneyWet;
        public bool LavaWet;
        public int Breath;
        public int MaxBreath;
        public List<PlayerBuffDto> Buffs = new List<PlayerBuffDto>();
    }

    /// <summary>
    /// Late-bound access to the genuine Terraria 1.4.6.2 assembly. No compile-time reference
    /// to Terraria.exe is required; all game interaction stays on the game main thread.
    /// </summary>
    internal sealed class GameRefs
    {
        private readonly Assembly _gameAssembly;
        private readonly Type _mainType;
        private readonly Type _playerType;
        private readonly Type _playerInputType;
        private readonly Type _netplayType;

        // Main events / bootstrap
        public readonly EventInfo OnTickInternalEvent;
        public readonly EventInfo OnTickThirdPartyEvent;
        public readonly EventInfo OnEngineLoadEvent;
        private readonly FieldInfo _mainInstance;
        private readonly FieldInfo _mainGameMenu;
        private readonly FieldInfo _mainGamePaused;
        private readonly FieldInfo _mainNetMode;
        private readonly FieldInfo _mainMyPlayer;
        private readonly FieldInfo _mainPlayerArray;
        private readonly FieldInfo _mainBlockInput;
        private readonly FieldInfo _mainBlockMouse;
        private readonly FieldInfo _mainDrawingPlayerChat;
        private readonly FieldInfo _mainEditSign;
        private readonly FieldInfo _mainEditChest;
        private readonly FieldInfo _mainMapFullscreen;
        private readonly FieldInfo _mainPlayerInventory;
        private readonly FieldInfo _mainMenuMode;
        private readonly FieldInfo _mainPlayerList;
        private readonly FieldInfo _mainMouseX;
        private readonly FieldInfo _mainMouseY;
        private readonly FieldInfo _mainMouseLeft;
        private readonly FieldInfo _mainMouseRight;
        private readonly FieldInfo _mainScreenPosition;
        private readonly FieldInfo _mainScreenHeight;
        private readonly MethodInfo _mainLoadPlayers;
        private readonly MethodInfo _mainSelectPlayer;

        // Netplay: invoke the same native entry points used by Terraria's QuickLoad flow.
        private readonly FieldInfo _netplayListenPort;
        private readonly MethodInfo _netplaySetRemoteIpMethod;
        private readonly MethodInfo _netplayStartTcpClientMethod;

        // Player
        private readonly FieldInfo _playerActive;
        private readonly FieldInfo _playerName;
        private readonly FieldInfo _playerPosition;
        private readonly FieldInfo _playerVelocity;
        private readonly FieldInfo _playerWidth;
        private readonly FieldInfo _playerHeight;
        private readonly FieldInfo _playerLife;
        private readonly FieldInfo _playerMaxLife;
        private readonly FieldInfo _playerMana;
        private readonly FieldInfo _playerMaxMana;
        private readonly FieldInfo _playerDead;
        private readonly FieldInfo _playerGhost;
        private readonly FieldInfo _playerSpectating;
        private readonly FieldInfo _playerControlledByFilm;
        private readonly FieldInfo _playerOperatingAnother;
        private readonly FieldInfo _playerMouseInterface;
        private readonly FieldInfo _playerGravDir;
        private readonly FieldInfo _playerGravity;
        private readonly FieldInfo _playerRunAcceleration;
        private readonly FieldInfo _playerRunSlowdown;
        private readonly FieldInfo _playerMaxRunSpeed;
        private readonly FieldInfo _playerAccRunSpeed;
        private readonly FieldInfo _playerJumpCounter;
        private readonly FieldInfo _playerReleaseJump;
        private readonly FieldInfo _playerOnWrongGround;
        private readonly FieldInfo _playerSliding;
        private readonly FieldInfo _playerJumpHeight;
        private readonly FieldInfo _playerJumpSpeed;
        private readonly FieldInfo _playerDirection;
        private readonly FieldInfo _playerWet;
        private readonly FieldInfo _playerHoneyWet;
        private readonly FieldInfo _playerLavaWet;
        private readonly FieldInfo _playerBreath;
        private readonly FieldInfo _playerMaxBreath;
        private readonly FieldInfo _playerBuffTypeArray;
        private readonly FieldInfo _playerBuffTimeArray;
        private readonly FieldInfo _playerInventoryArray;
        private readonly FieldInfo _playerArmorArray;
        private readonly FieldInfo _playerDyeArray;
        private readonly FieldInfo _playerMiscEquipsArray;
        private readonly FieldInfo _playerMiscDyesArray;
        private readonly FieldInfo _playerControlLeft;
        private readonly FieldInfo _playerControlRight;
        private readonly FieldInfo _playerControlJump;
        private readonly FieldInfo _playerControlUseItem;
        private readonly FieldInfo _playerControlUseTile;
        private readonly PropertyInfo _playerCced;
        private readonly PropertyInfo _playerSelectedItem;
        private readonly Type _itemType;
        private readonly FieldInfo _itemTypeField;
        private readonly FieldInfo _itemStackField;
        private readonly FieldInfo _itemPrefixField;
        private readonly FieldInfo _itemFavoritedField;
        private readonly FieldInfo _vecX;
        private readonly FieldInfo _vecY;

        // PlayerInput
        private readonly FieldInfo _playerInputTriggers;
        private readonly FieldInfo _playerInputMouseX;
        private readonly FieldInfo _playerInputMouseY;
        private readonly FieldInfo _playerInputMode;
        private readonly MethodInfo _playerInputCursorIsBusy;
        private readonly FieldInfo _triggersPackCurrent;
        private readonly FieldInfo _triggersSetKeyStatus;

        // PlayerFileData
        private readonly Type _playerFileDataType;
        private readonly MethodInfo _playerFileDataCreateAndSave;
        private readonly MethodInfo _playerLoadPlayer;
        private object _preparedCharacterFileData;
        private readonly PropertyInfo _playerFileDataNameProperty;
        private readonly FieldInfo _playerFileDataNameField;
        private readonly PropertyInfo _playerFileDataPathProperty;
        private readonly PropertyInfo _playerFileDataIsCloudSaveProperty;
        private readonly PropertyInfo _playerFileDataPlayerProperty;
        private readonly ConstructorInfo _uiCharacterCreationConstructor;
        private readonly MethodInfo _uiFinishCreatingCharacter;
        private readonly MethodInfo _uiSetupPlayerStatsAndInventory;

        // Client-side chat command API used for TShock account login.
        private readonly ConstructorInfo _chatMessageConstructor;
        private readonly MethodInfo _chatSendFromClient;

        public GameRefs(Assembly gameAssembly)
        {
            _gameAssembly = gameAssembly;
            _mainType = RequireType(gameAssembly, "Terraria.Main");
            _playerType = RequireType(gameAssembly, "Terraria.Player");
            _playerInputType = RequireType(gameAssembly, "Terraria.GameInput.PlayerInput");
            _netplayType = RequireType(gameAssembly, "Terraria.Netplay");
            _playerFileDataType = RequireType(gameAssembly, "Terraria.IO.PlayerFileData");

            OnTickInternalEvent = RequireEvent(_mainType, "OnTickForInternalCodeOnly");
            OnTickThirdPartyEvent = RequireEvent(_mainType, "OnTickForThirdPartySoftwareOnly");
            OnEngineLoadEvent = RequireEvent(_mainType, "OnEngineLoad");

            _mainInstance = RequireField(_mainType, "instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainGameMenu = RequireField(_mainType, "gameMenu", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainGamePaused = RequireField(_mainType, "gamePaused", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainNetMode = RequireField(_mainType, "netMode", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainMyPlayer = RequireField(_mainType, "myPlayer", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainPlayerArray = RequireField(_mainType, "player", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainBlockInput = RequireField(_mainType, "blockInput", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainBlockMouse = RequireField(_mainType, "blockMouse", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainDrawingPlayerChat = RequireField(_mainType, "drawingPlayerChat", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainEditSign = RequireField(_mainType, "editSign", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainEditChest = RequireField(_mainType, "editChest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainMapFullscreen = RequireField(_mainType, "mapFullscreen", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainPlayerInventory = RequireField(_mainType, "playerInventory", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainMenuMode = RequireField(_mainType, "menuMode", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainPlayerList = RequireField(_mainType, "PlayerList", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainMouseX = RequireField(_mainType, "mouseX", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainMouseY = RequireField(_mainType, "mouseY", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainMouseLeft = RequireField(_mainType, "mouseLeft", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainMouseRight = RequireField(_mainType, "mouseRight", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainScreenPosition = RequireField(_mainType, "screenPosition", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainScreenHeight = RequireField(_mainType, "screenHeight", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainLoadPlayers = RequireMethod(_mainType, "LoadPlayers", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _mainSelectPlayer = RequireMethod(_mainType, "SelectPlayer", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

            _netplayListenPort = RequireField(_netplayType, "ListenPort", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _netplaySetRemoteIpMethod = RequireMethod(_netplayType, "SetRemoteIP", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _netplayStartTcpClientMethod = RequireMethod(_netplayType, "StartTcpClient", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

            _playerActive = RequireField(_playerType, "active", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerName = RequireField(_playerType, "name", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerPosition = RequireField(_playerType, "position", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerVelocity = RequireField(_playerType, "velocity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerWidth = RequireField(_playerType, "width", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerHeight = RequireField(_playerType, "height", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerLife = RequireField(_playerType, "statLife", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMaxLife = RequireField(_playerType, "statLifeMax2", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMana = RequireField(_playerType, "statMana", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMaxMana = RequireField(_playerType, "statManaMax2", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerDead = RequireField(_playerType, "dead", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerGhost = RequireField(_playerType, "ghost", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerSpectating = RequireField(_playerType, "spectating", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerControlledByFilm = RequireField(_playerType, "isControlledByFilm", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerOperatingAnother = RequireField(_playerType, "isOperatingAnotherEntity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMouseInterface = RequireField(_playerType, "mouseInterface", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerGravDir = RequireField(_playerType, "gravDir", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerGravity = RequireField(_playerType, "gravity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerRunAcceleration = RequireField(_playerType, "runAcceleration", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerRunSlowdown = RequireField(_playerType, "runSlowdown", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMaxRunSpeed = RequireField(_playerType, "maxRunSpeed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerAccRunSpeed = RequireField(_playerType, "accRunSpeed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerJumpCounter = RequireField(_playerType, "jump", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerReleaseJump = RequireField(_playerType, "releaseJump", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerOnWrongGround = RequireField(_playerType, "onWrongGround", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerSliding = RequireField(_playerType, "sliding", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerJumpHeight = RequireField(_playerType, "jumpHeight", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _playerJumpSpeed = RequireField(_playerType, "jumpSpeed", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _playerDirection = OptionalField(_playerType, "direction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerWet = OptionalField(_playerType, "wet", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerHoneyWet = OptionalField(_playerType, "honeyWet", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerLavaWet = OptionalField(_playerType, "lavaWet", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerBreath = OptionalField(_playerType, "breath", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMaxBreath = OptionalField(_playerType, "breathMax", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerBuffTypeArray = OptionalField(_playerType, "buffType", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerBuffTimeArray = OptionalField(_playerType, "buffTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerInventoryArray = RequireField(_playerType, "inventory", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerArmorArray = OptionalField(_playerType, "armor", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerDyeArray = OptionalField(_playerType, "dye", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMiscEquipsArray = OptionalField(_playerType, "miscEquips", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerMiscDyesArray = OptionalField(_playerType, "miscDyes", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerControlLeft = RequireField(_playerType, "controlLeft", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerControlRight = RequireField(_playerType, "controlRight", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerControlJump = RequireField(_playerType, "controlJump", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerControlUseItem = RequireField(_playerType, "controlUseItem", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerControlUseTile = RequireField(_playerType, "controlUseTile", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerCced = RequireProperty(_playerType, "CCed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerSelectedItem = RequireProperty(_playerType, "selectedItem", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _itemType = RequireType(gameAssembly, "Terraria.Item");
            _itemTypeField = RequireField(_itemType, "type", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _itemStackField = OptionalField(_itemType, "stack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _itemPrefixField = OptionalField(_itemType, "prefix", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _itemFavoritedField = OptionalField(_itemType, "favorited", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            Type vectorType = _playerPosition.FieldType;
            _vecX = RequireField(vectorType, "X", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _vecY = RequireField(vectorType, "Y", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            _playerInputTriggers = RequireField(_playerInputType, "Triggers", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _playerInputMouseX = RequireField(_playerInputType, "MouseX", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _playerInputMouseY = RequireField(_playerInputType, "MouseY", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _playerInputMode = RequireField(_playerInputType, "_inputMode", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _playerInputCursorIsBusy = RequireMethod(_playerInputType, "get_CursorIsBusy", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Type triggersPackType = _playerInputTriggers.FieldType;
            _triggersPackCurrent = RequireField(triggersPackType, "Current", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Type triggersSetType = _triggersPackCurrent.FieldType;
            _triggersSetKeyStatus = RequireField(triggersSetType, "KeyStatus", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            _playerFileDataCreateAndSave = RequireMethod(_playerFileDataType, "CreateAndSave", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _playerLoadPlayer = _playerType.GetMethod(
                "LoadPlayer",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(string), typeof(bool) },
                null);
            if (_playerLoadPlayer == null)
                throw new MissingMethodException("Terraria.Player", "LoadPlayer(string, bool)");
            _playerFileDataNameProperty = _playerFileDataType.GetProperty("Name", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerFileDataNameField = _playerFileDataType.GetField("Name", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerFileDataPathProperty = _playerFileDataType.GetProperty("Path", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerFileDataIsCloudSaveProperty = _playerFileDataType.GetProperty("IsCloudSave", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _playerFileDataPlayerProperty = _playerFileDataType.GetProperty("Player", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_playerFileDataNameProperty == null && _playerFileDataNameField == null)
            {
                throw new MissingMemberException("Terraria.IO.PlayerFileData", "Name");
            }

            // Use the actual vanilla creation screen: its FinishCreatingCharacter
            // method initializes difficulty, starter inventory, and saves the player.
            // Keep these lookups optional so an API change is reported during preparation
            // without preventing the adapter IPC from coming online.
            Type characterCreationType = gameAssembly.GetType("Terraria.GameContent.UI.States.UICharacterCreation", false);
            _uiCharacterCreationConstructor = characterCreationType == null
                ? null
                : characterCreationType.GetConstructor(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { _playerType },
                    null);
            _uiFinishCreatingCharacter = characterCreationType == null
                ? null
                : characterCreationType.GetMethod(
                    "FinishCreatingCharacter",
                    BindingFlags.Instance | BindingFlags.NonPublic);
            _uiSetupPlayerStatsAndInventory = characterCreationType == null
                ? null
                : characterCreationType.GetMethod(
                    "SetupPlayerStatsAndInventoryBasedOnDifficulty",
                    BindingFlags.Instance | BindingFlags.NonPublic);

            // Optional, late-bound API: a failure here must not prevent the genuine
            // Terraria client from starting. Runtime compatibility is verified by the
            // local 1.4.6.2 smoke test, not assumed from a compile-time reference.
            Type chatMessageType = gameAssembly.GetType("Terraria.Chat.ChatMessage", false);
            Type chatHelperType = gameAssembly.GetType("Terraria.Chat.ChatHelper", false);
            if (chatMessageType != null)
            {
                _chatMessageConstructor = chatMessageType.GetConstructor(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(string) },
                    null);
            }
            if (chatHelperType != null && chatMessageType != null)
            {
                _chatSendFromClient = chatHelperType.GetMethod(
                    "SendChatMessageFromClient",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { chatMessageType },
                    null);
            }
        }

        public string GameVersion
        {
            get { return _gameAssembly.GetName().Version == null ? "unknown" : _gameAssembly.GetName().Version.ToString(); }
        }

        public EventInfo OnTickInternal { get { return OnTickInternalEvent; } }
        public EventInfo OnTickThirdParty { get { return OnTickThirdPartyEvent; } }
        public EventInfo OnEngineLoad { get { return OnEngineLoadEvent; } }

        public object MainInstance
        {
            get { return _mainInstance.GetValue(null); }
        }

        public bool GameMenu
        {
            get { return (bool)_mainGameMenu.GetValue(null); }
        }

        public bool GamePaused
        {
            get { return (bool)_mainGamePaused.GetValue(null); }
        }

        public int MenuMode
        {
            get { return (int)_mainMenuMode.GetValue(null); }
        }

        public GameSnapshot ReadSnapshot(bool includePlayerItems = true)
        {
            var snap = new GameSnapshot();
            snap.GameMenu = (bool)_mainGameMenu.GetValue(null);
            snap.GamePaused = (bool)_mainGamePaused.GetValue(null);
            snap.NetMode = (int)_mainNetMode.GetValue(null);
            snap.InWorld = snap.NetMode == 1 && !snap.GameMenu;
            snap.BlockInput = (bool)_mainBlockInput.GetValue(null);
            snap.BlockMouse = (bool)_mainBlockMouse.GetValue(null);
            snap.DrawingPlayerChat = (bool)_mainDrawingPlayerChat.GetValue(null);
            snap.EditSign = (bool)_mainEditSign.GetValue(null);
            snap.EditChest = (bool)_mainEditChest.GetValue(null);
            snap.MapFullscreen = (bool)_mainMapFullscreen.GetValue(null);
            snap.PlayerInventory = (bool)_mainPlayerInventory.GetValue(null);
            snap.InputMode = Convert.ToInt32(_playerInputMode.GetValue(null));
            snap.CursorIsBusy = (bool)_playerInputCursorIsBusy.Invoke(null, null);
            IDictionary triggerStatus = GetKeyStatus();
            snap.TriggerLeft = ReadTriggerValue(triggerStatus, "Left");
            snap.TriggerRight = ReadTriggerValue(triggerStatus, "Right");
            snap.TriggerJump = ReadTriggerValue(triggerStatus, "Jump");

            int myPlayer = (int)_mainMyPlayer.GetValue(null);
            Array players = _mainPlayerArray.GetValue(null) as Array;
            object player = null;
            if (players != null && myPlayer >= 0 && myPlayer < players.Length)
            {
                player = players.GetValue(myPlayer);
            }
            if (player == null)
            {
                return snap;
            }

            snap.LocalPlayerPresent = true;
            snap.PlayerActive = (bool)_playerActive.GetValue(player);
            snap.PlayerDead = (bool)_playerDead.GetValue(player);
            snap.PlayerGhost = (bool)_playerGhost.GetValue(player);
            snap.PlayerCced = (bool)_playerCced.GetValue(player, null);
            snap.Spectating = (int)_playerSpectating.GetValue(player);
            snap.IsControlledByFilm = (bool)_playerControlledByFilm.GetValue(player);
            snap.IsOperatingAnotherEntity = (bool)_playerOperatingAnother.GetValue(player);
            snap.MouseInterface = (bool)_playerMouseInterface.GetValue(player);
            snap.PlayerName = (string)_playerName.GetValue(player) ?? string.Empty;

            object pos = _playerPosition.GetValue(player);
            snap.X = (float)_vecX.GetValue(pos);
            snap.Y = (float)_vecY.GetValue(pos);
            snap.Width = (int)_playerWidth.GetValue(player);
            snap.Height = (int)_playerHeight.GetValue(player);
            object vel = _playerVelocity.GetValue(player);
            snap.Vx = (float)_vecX.GetValue(vel);
            snap.Vy = (float)_vecY.GetValue(vel);

            snap.Life = (int)_playerLife.GetValue(player);
            snap.MaxLife = (int)_playerMaxLife.GetValue(player);
            snap.Mana = (int)_playerMana.GetValue(player);
            snap.MaxMana = (int)_playerMaxMana.GetValue(player);
            snap.SelectedSlot = (int)_playerSelectedItem.GetValue(player, null);
            snap.GravDir = ReadFloatField(_playerGravDir, player, 1f);
            snap.Gravity = (float)_playerGravity.GetValue(player);
            snap.RunAcceleration = (float)_playerRunAcceleration.GetValue(player);
            snap.RunSlowdown = (float)_playerRunSlowdown.GetValue(player);
            snap.MaxRunSpeed = (float)_playerMaxRunSpeed.GetValue(player);
            snap.AccRunSpeed = (float)_playerAccRunSpeed.GetValue(player);
            snap.JumpSpeed = (float)_playerJumpSpeed.GetValue(null);
            snap.JumpHeight = (int)_playerJumpHeight.GetValue(null);
            snap.JumpCounter = (int)_playerJumpCounter.GetValue(player);
            snap.ReleaseJump = (bool)_playerReleaseJump.GetValue(player);
            snap.OnWrongGround = (bool)_playerOnWrongGround.GetValue(player);
            snap.Sliding = (bool)_playerSliding.GetValue(player);
            snap.Direction = ReadIntField(_playerDirection, player, 1);
            snap.Wet = ReadBoolField(_playerWet, player, false);
            snap.HoneyWet = ReadBoolField(_playerHoneyWet, player, false);
            snap.LavaWet = ReadBoolField(_playerLavaWet, player, false);
            snap.Breath = ReadIntField(_playerBreath, player, 0);
            snap.MaxBreath = ReadIntField(_playerMaxBreath, player, 0);
            if (includePlayerItems)
            {
                snap.Buffs = ReadBuffs(player);
            }

            object inventoryObj = _playerInventoryArray.GetValue(player);
            Array inventory = inventoryObj as Array;
            if (inventory != null && snap.SelectedSlot >= 0 && snap.SelectedSlot < inventory.Length)
            {
                object item = inventory.GetValue(snap.SelectedSlot);
                if (item != null)
                {
                    snap.SelectedItemType = (int)_itemTypeField.GetValue(item);
                }
            }

            if (includePlayerItems)
            {
                snap.Inventory = ReadItemArray(_playerInventoryArray.GetValue(player));
                snap.Armor = ReadOptionalItemArray(_playerArmorArray, player);
                snap.Dyes = ReadOptionalItemArray(_playerDyeArray, player);
                snap.MiscEquipment = ReadOptionalItemArray(_playerMiscEquipsArray, player);
                snap.MiscDyes = ReadOptionalItemArray(_playerMiscDyesArray, player);
            }

            snap.ControlLeft = (bool)_playerControlLeft.GetValue(player);
            snap.ControlRight = (bool)_playerControlRight.GetValue(player);
            snap.ControlJump = (bool)_playerControlJump.GetValue(player);
            snap.ControlUseItem = (bool)_playerControlUseItem.GetValue(player);
            snap.ControlUseTile = (bool)_playerControlUseTile.GetValue(player);
            return snap;
        }

        private List<PlayerBuffDto> ReadBuffs(object player)
        {
            var result = new List<PlayerBuffDto>();
            Array types = _playerBuffTypeArray == null ? null : _playerBuffTypeArray.GetValue(player) as Array;
            Array times = _playerBuffTimeArray == null ? null : _playerBuffTimeArray.GetValue(player) as Array;
            if (types == null || times == null)
            {
                return result;
            }

            int count = Math.Min(types.Length, times.Length);
            for (int i = 0; i < count; i++)
            {
                int type = ReadArrayInt(types, i, 0);
                int time = ReadArrayInt(times, i, 0);
                if (type <= 0 || time <= 0)
                {
                    continue;
                }

                result.Add(new PlayerBuffDto { Type = type, Time = time });
            }
            return result;
        }

        private static int ReadArrayInt(Array array, int index, int fallback)
        {
            try { return Convert.ToInt32(array.GetValue(index)); } catch { return fallback; }
        }

        private static int ReadIntField(FieldInfo field, object instance, int fallback)
        {
            if (field == null) return fallback;
            try { return Convert.ToInt32(field.GetValue(instance)); } catch { return fallback; }
        }

        private static bool ReadBoolField(FieldInfo field, object instance, bool fallback)
        {
            if (field == null) return fallback;
            try { return Convert.ToBoolean(field.GetValue(instance)); } catch { return fallback; }
        }

        private static float ReadFloatField(FieldInfo field, object instance, float fallback)
        {
            if (field == null) return fallback;
            try { return Convert.ToSingle(field.GetValue(instance)); } catch { return fallback; }
        }

        private List<PlayerItemDto> ReadOptionalItemArray(FieldInfo field, object player)
        {
            return field == null ? new List<PlayerItemDto>() : ReadItemArray(field.GetValue(player));
        }

        private List<PlayerItemDto> ReadItemArray(object value)
        {
            var result = new List<PlayerItemDto>();
            Array items = value as Array;
            if (items == null)
            {
                return result;
            }

            for (int i = 0; i < items.Length; i++)
            {
                object item = items.GetValue(i);
                if (item == null)
                {
                    continue;
                }

                int type = ReadItemInt(_itemTypeField, item, 0);
                int stack = ReadItemInt(_itemStackField, item, 0);
                if (type <= 0 || stack <= 0)
                {
                    continue;
                }

                result.Add(new PlayerItemDto
                {
                    Slot = i,
                    Type = type,
                    Stack = stack,
                    Prefix = ReadItemInt(_itemPrefixField, item, 0),
                    Favorited = ReadItemBool(_itemFavoritedField, item, false)
                });
            }
            return result;
        }

        private static int ReadItemInt(FieldInfo field, object item, int fallback)
        {
            if (field == null) return fallback;
            try { return Convert.ToInt32(field.GetValue(item)); } catch { return fallback; }
        }

        private static bool ReadItemBool(FieldInfo field, object item, bool fallback)
        {
            if (field == null) return fallback;
            try { return Convert.ToBoolean(field.GetValue(item)); } catch { return fallback; }
        }

        private static FieldInfo OptionalField(Type type, string name, BindingFlags flags)
        {
            return type.GetField(name, flags);
        }

        public bool CharacterExists(string characterName)
        {
            _mainLoadPlayers.Invoke(null, null);
            return FindCharacter(characterName) != null;
        }

        public bool CreateCharacter(string characterName)
        {
            string details;
            return PrepareCharacter(characterName, false, null, out details);
        }

        /// <summary>
        /// Creates a character through Terraria's own UICharacterCreation flow.
        /// When resetExisting is true, the prior local file is copied to a backup
        /// before the vanilla save overwrites it. Steam/cloud characters are never
        /// modified automatically.
        /// </summary>
        public bool PrepareCharacter(string characterName, bool resetExisting, string backupRoot, out string details)
        {
            details = "character preparation failed";
            if (string.IsNullOrWhiteSpace(characterName))
            {
                details = "empty_character_name";
                return false;
            }

            _mainLoadPlayers.Invoke(null, null);
            object existing = FindCharacter(characterName);
            if (existing != null && !resetExisting)
            {
                object existingPlayer = _playerFileDataPlayerProperty == null
                    ? null
                    : _playerFileDataPlayerProperty.GetValue(existing, null);
                _preparedCharacterFileData = existing;
                details = "reused_existing_character cloudSave=" + DescribeCloudSave(existing) +
                          " file=" + DescribeCharacterPath(existing) +
                          " inventory=[" + DescribeInventory(existingPlayer) + "]";
                return true;
            }

            string backupDirectory = null;
            if (existing != null && resetExisting)
            {
                if (_playerFileDataIsCloudSaveProperty == null || _playerFileDataPathProperty == null)
                {
                    details = "cannot_safely_inspect_existing_character_file";
                    return false;
                }

                bool cloudSave = Convert.ToBoolean(_playerFileDataIsCloudSaveProperty.GetValue(existing, null));
                if (cloudSave)
                {
                    details = "cloud_save_detected; refusing_to_overwrite_character";
                    return false;
                }

                string currentPath = _playerFileDataPathProperty.GetValue(existing, null) as string;
                if (string.IsNullOrWhiteSpace(currentPath) || !File.Exists(currentPath))
                {
                    details = "existing_local_character_file_missing; refusing_to_overwrite";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(backupRoot))
                {
                    details = "character_backup_directory_not_configured";
                    return false;
                }

                string safeName = characterName
                    .Replace(Path.DirectorySeparatorChar, '_')
                    .Replace(Path.AltDirectorySeparatorChar, '_');
                backupDirectory = Path.Combine(
                    backupRoot,
                    safeName + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", System.Globalization.CultureInfo.InvariantCulture));
                Directory.CreateDirectory(backupDirectory);

                string[] filesToBackup = new[]
                {
                    currentPath,
                    currentPath + ".bak",
                    Path.ChangeExtension(currentPath, ".plr.bak")
                };
                for (int i = 0; i < filesToBackup.Length; i++)
                {
                    string source = filesToBackup[i];
                    if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                        continue;
                    string destination = Path.Combine(backupDirectory, Path.GetFileName(source));
                    if (!File.Exists(destination))
                        File.Copy(source, destination, false);
                }
            }

            if (_uiCharacterCreationConstructor == null || _uiFinishCreatingCharacter == null)
            {
                details = "vanilla_UICharacterCreation_API_unavailable; no_character_file_was_written";
                return false;
            }

            object player = Activator.CreateInstance(_playerType);
            _playerName.SetValue(player, characterName);
            object creationScreen = _uiCharacterCreationConstructor.Invoke(new[] { player });
            _uiFinishCreatingCharacter.Invoke(creationScreen, null);

            // FinishCreatingCharacter is the genuine Terraria UI path. It initializes
            // difficulty/starter items and calls PlayerFileData.CreateAndSave internally.
            // Re-run that same native save API and capture the exact file it writes: the
            // PlayerList can contain both local and cloud copies with the same character
            // name, so selecting the first name match can inspect a stale, empty save.
            bool nativeInventoryRepairApplied = false;
            if (!HasStartingInventory(player) && _uiSetupPlayerStatsAndInventory != null)
            {
                _uiSetupPlayerStatsAndInventory.Invoke(creationScreen, null);
                nativeInventoryRepairApplied = true;
            }

            string liveInventory = DescribeInventory(player);
            if (!HasStartingInventory(player))
            {
                details = "vanilla_creation_starting_inventory_missing liveInventory=[" +
                          liveInventory + "] nativeInventoryRepairApplied=" +
                          nativeInventoryRepairApplied + " backup=" + (backupDirectory ?? "none");
                return false;
            }

            object createdFileData = _playerFileDataCreateAndSave.Invoke(null, new[] { player });
            if (createdFileData == null)
            {
                details = "vanilla_create_and_save_returned_null liveInventory=[" +
                          liveInventory + "] backup=" + (backupDirectory ?? "none");
                return false;
            }

            string createdPath = _playerFileDataPathProperty == null
                ? null
                : _playerFileDataPathProperty.GetValue(createdFileData, null) as string;
            bool createdCloudSave = DescribeCloudSave(createdFileData);
            if (string.IsNullOrWhiteSpace(createdPath))
            {
                details = "vanilla_create_and_save_returned_no_path cloudSave=" + createdCloudSave +
                          " liveInventory=[" + liveInventory + "]";
                return false;
            }

            object reloadedFileData = _playerLoadPlayer.Invoke(
                null,
                new object[] { createdPath, createdCloudSave });
            object savedPlayer = reloadedFileData == null || _playerFileDataPlayerProperty == null
                ? null
                : _playerFileDataPlayerProperty.GetValue(reloadedFileData, null);
            string savedInventory = DescribeInventory(savedPlayer);
            if (!HasStartingInventory(savedPlayer))
            {
                details = "vanilla_creation_disk_reload_inventory_missing liveInventory=[" +
                          liveInventory + "] savedInventory=[" + savedInventory +
                          "] file=" + createdPath + " cloudSave=" + createdCloudSave +
                          " nativeInventoryRepairApplied=" + nativeInventoryRepairApplied +
                          " candidates=[" + DescribeCharacterCandidates(characterName) + "]" +
                          " backup=" + (backupDirectory ?? "none");
                return false;
            }

            // Retain the exact reloaded file for AutoJoin. Do not rediscover it by name:
            // another local/cloud save with the same name may be older or empty.
            _preparedCharacterFileData = reloadedFileData;
            _mainLoadPlayers.Invoke(null, null);

            details = "created_with_vanilla_UI liveInventory=[" + liveInventory +
                      "] savedInventory=[" + savedInventory +
                      "] file=" + createdPath + " cloudSave=" + createdCloudSave +
                      " nativeInventoryRepairApplied=" + nativeInventoryRepairApplied +
                      " backup=" + (backupDirectory ?? "none");
            return true;
        }

        private string DescribeInventory(object player)
        {
            if (player == null)
                return "player_unavailable";

            Array inventory = _playerInventoryArray.GetValue(player) as Array;
            if (inventory == null)
                return "inventory_unavailable";

            int count = Math.Min(6, inventory.Length);
            string[] slots = new string[count];
            for (int i = 0; i < count; i++)
            {
                object item = inventory.GetValue(i);
                int type = item == null ? 0 : ReadItemInt(_itemTypeField, item, 0);
                int stack = item == null ? 0 : ReadItemInt(_itemStackField, item, type > 0 ? 1 : 0);
                slots[i] = i + ":" + type + "x" + stack;
            }
            return string.Join(",", slots);
        }

        private bool HasStartingInventory(object player)
        {
            if (player == null)
                return false;

            Array inventory = _playerInventoryArray.GetValue(player) as Array;
            if (inventory == null || inventory.Length < 3)
                return false;

            for (int i = 0; i < 3; i++)
            {
                object item = inventory.GetValue(i);
                if (item == null)
                    return false;
                int type = ReadItemInt(_itemTypeField, item, 0);
                int stack = ReadItemInt(_itemStackField, item, type > 0 ? 1 : 0);
                if (type <= 0 || stack <= 0)
                    return false;
            }
            return true;
        }

        public string AutoJoin(string host, int port, string characterName)
        {
            _mainLoadPlayers.Invoke(null, null);
            object data = _preparedCharacterFileData;
            string preparedName = data == null ? null : ReadCharacterName(data);
            if (!string.Equals(preparedName, characterName, StringComparison.Ordinal))
                data = FindCharacter(characterName);
            if (data == null)
            {
                return "character_not_found:" + characterName;
            }
            object main = _mainInstance.GetValue(null);
            if (main == null)
            {
                return "main_instance_null";
            }

            // Match Terraria's native QuickLoad sequence: select the saved character,
            // switch to the connecting menu, resolve the target address, and start the
            // actual TCP client thread. Main.AutoJoin only stores the address/autoJoin
            // flags; it does not itself establish the connection.
            _netplayListenPort.SetValue(null, port);
            _mainSelectPlayer.Invoke(null, new[] { data });
            _mainMenuMode.SetValue(null, 10);

            object resolved = _netplaySetRemoteIpMethod.Invoke(null, new object[] { host });
            if (!(resolved is bool accepted) || !accepted)
                return "server_address_resolution_failed:" + host;

            _netplayStartTcpClientMethod.Invoke(null, null);
            return null;
        }


        /// <summary>
        /// Sends a chat command through Terraria's own client chat/network path.
        /// Returns a redacted reason string instead of exception text so credentials
        /// can never leak through adapter logs.
        /// </summary>
        public string SendChatCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command) || command.Length > 512)
                return "invalid_chat_command";
            if (_chatMessageConstructor == null || _chatSendFromClient == null)
                return "chat_api_unavailable";

            try
            {
                object message = _chatMessageConstructor.Invoke(new object[] { command });
                _chatSendFromClient.Invoke(null, new[] { message });
                return null;
            }
            catch (TargetInvocationException ex)
            {
                Exception cause = ex.InnerException ?? ex;
                return "chat_send_failed:" + cause.GetType().Name;
            }
            catch (Exception ex)
            {
                return "chat_send_failed:" + ex.GetType().Name;
            }
        }

        private object FindCharacter(string characterName)
        {
            IList list = _mainPlayerList.GetValue(null) as IList;
            if (list == null)
                return null;

            object best = null;
            bool bestHasStartingInventory = false;
            DateTime bestWriteTime = DateTime.MinValue;
            for (int i = 0; i < list.Count; i++)
            {
                object data = list[i];
                if (data == null ||
                    !string.Equals(ReadCharacterName(data), characterName, StringComparison.Ordinal))
                    continue;

                object player = _playerFileDataPlayerProperty == null
                    ? null
                    : _playerFileDataPlayerProperty.GetValue(data, null);
                bool hasStartingInventory = HasStartingInventory(player);
                DateTime writeTime = GetCharacterWriteTime(data);
                if (best == null ||
                    (hasStartingInventory && !bestHasStartingInventory) ||
                    (hasStartingInventory == bestHasStartingInventory && writeTime > bestWriteTime))
                {
                    best = data;
                    bestHasStartingInventory = hasStartingInventory;
                    bestWriteTime = writeTime;
                }
            }
            return best;
        }

        private string ReadCharacterName(object data)
        {
            if (data == null)
                return null;
            if (_playerFileDataNameProperty != null)
                return _playerFileDataNameProperty.GetValue(data, null) as string;
            if (_playerFileDataNameField != null)
                return _playerFileDataNameField.GetValue(data) as string;
            return null;
        }

        private bool DescribeCloudSave(object data)
        {
            return data != null && _playerFileDataIsCloudSaveProperty != null &&
                   Convert.ToBoolean(_playerFileDataIsCloudSaveProperty.GetValue(data, null));
        }

        private string DescribeCharacterPath(object data)
        {
            return data == null || _playerFileDataPathProperty == null
                ? "unknown"
                : (_playerFileDataPathProperty.GetValue(data, null) as string ?? "unknown");
        }

        private string DescribeCharacterCandidates(string characterName)
        {
            IList list = _mainPlayerList.GetValue(null) as IList;
            if (list == null)
                return "player_list_unavailable";

            var candidates = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                object data = list[i];
                if (data == null ||
                    !string.Equals(ReadCharacterName(data), characterName, StringComparison.Ordinal))
                    continue;
                object player = _playerFileDataPlayerProperty == null
                    ? null
                    : _playerFileDataPlayerProperty.GetValue(data, null);
                candidates.Add("cloud=" + DescribeCloudSave(data) +
                               ",file=" + DescribeCharacterPath(data) +
                               ",inventory=[" + DescribeInventory(player) + "]");
            }
            return candidates.Count == 0 ? "none" : string.Join(";", candidates.ToArray());
        }

        private DateTime GetCharacterWriteTime(object data)
        {
            string path = DescribeCharacterPath(data);
            try
            {
                return !string.IsNullOrWhiteSpace(path) && File.Exists(path)
                    ? File.GetLastWriteTimeUtc(path)
                    : DateTime.MinValue;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static readonly string[] ManagedKeys =
        {
            "Left", "Right", "Up", "Down", "Jump", "MouseLeft", "MouseRight",
            "Hotbar1", "Hotbar2", "Hotbar3", "Hotbar4", "Hotbar5",
            "Hotbar6", "Hotbar7", "Hotbar8", "Hotbar9", "Hotbar10"
        };

        public void ClearManagedTriggers()
        {
            IDictionary keyStatus = GetKeyStatus();
            for (int i = 0; i < ManagedKeys.Length; i++)
            {
                keyStatus[ManagedKeys[i]] = false;
            }
        }

        public void SetTrigger(string key, bool value)
        {
            IDictionary keyStatus = GetKeyStatus();
            keyStatus[key] = value;
        }

        public void SetMouseButtons(bool left, bool right)
        {
            _mainMouseLeft.SetValue(null, left);
            _mainMouseRight.SetValue(null, right);
        }

        public void SetAimTile(int tileX, int tileY)
        {
            object screenPos = _mainScreenPosition.GetValue(null);
            float sx = (float)_vecX.GetValue(screenPos);
            float sy = (float)_vecY.GetValue(screenPos);
            int screenHeight = (int)_mainScreenHeight.GetValue(null);

            int myPlayer = (int)_mainMyPlayer.GetValue(null);
            Array players = _mainPlayerArray.GetValue(null) as Array;
            if (players == null || myPlayer < 0 || myPlayer >= players.Length) return;
            object player = players.GetValue(myPlayer);
            if (player == null) return;

            float gravDir = (float)_playerGravDir.GetValue(player);
            int mouseX = (int)Math.Round(tileX * 16.0 + 8.0 - sx);
            double targetScreenY = tileY * 16.0 + 8.0;
            int mouseY = gravDir == -1f
                ? (int)Math.Round(sy + screenHeight - targetScreenY)
                : (int)Math.Round(targetScreenY - sy);

            _mainMouseX.SetValue(null, mouseX);
            _mainMouseY.SetValue(null, mouseY);
            _playerInputMouseX.SetValue(null, mouseX);
            _playerInputMouseY.SetValue(null, mouseY);
        }

        private IDictionary GetKeyStatus()
        {
            object pack = _playerInputTriggers.GetValue(null);
            object current = _triggersPackCurrent.GetValue(pack);
            return (IDictionary)_triggersSetKeyStatus.GetValue(current);
        }

        private static bool ReadTriggerValue(IDictionary keyStatus, string key)
        {
            return keyStatus != null &&
                   keyStatus.Contains(key) &&
                   keyStatus[key] is bool value &&
                   value;
        }

        private static Type RequireType(Assembly assembly, string fullName)
        {
            Type t = assembly.GetType(fullName, false);
            if (t == null)
            {
                throw new TypeLoadException("Missing type: " + fullName);
            }
            return t;
        }

        private static FieldInfo RequireField(Type type, string name, BindingFlags flags)
        {
            FieldInfo f = type.GetField(name, flags);
            if (f == null)
            {
                throw new MissingFieldException(type.FullName, name);
            }
            return f;
        }

        private static PropertyInfo RequireProperty(Type type, string name, BindingFlags flags)
        {
            PropertyInfo p = type.GetProperty(name, flags);
            if (p == null)
            {
                throw new MissingMemberException(type.FullName, name);
            }
            return p;
        }

        private static MethodInfo RequireMethod(Type type, string name, BindingFlags flags)
        {
            MethodInfo m = type.GetMethod(name, flags);
            if (m == null)
            {
                throw new MissingMethodException(type.FullName, name);
            }
            return m;
        }

        private static EventInfo RequireEvent(Type type, string name)
        {
            EventInfo e = type.GetEvent(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (e == null)
            {
                throw new MissingMemberException(type.FullName, name);
            }
            return e;
        }
    }
}
