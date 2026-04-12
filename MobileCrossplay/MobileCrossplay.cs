using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Terraria;
using TerrariaApi.Server;
using TShockAPI;

namespace MobileCrossplay
{
    [ApiVersion(2, 1)]
    public class MobileCrossplayPlugin : TerrariaPlugin
    {
        public override string Name => "MobileCrossplay";
        public override string Author => "isawicca";
        public override string Description => "Allows mobile Terraria 1.4.5.x clients to connect to a 1.4.5.6 server";
        public override Version Version => Assembly.GetExecutingAssembly().GetName().Version!;

        private const string ConfigFileName = "MobileCrossplay.json";

        private MobileCrossplayConfig _config = MobileCrossplayConfig.CreateDefault();
        private readonly HashSet<int> _patchedClients = new();
        private bool _verboseLog = false;

        public MobileCrossplayPlugin(Main game) : base(game) { }

        public override void Initialize()
        {
            ServerApi.Hooks.NetGetData.Register(this, OnGetData, 1000);
            ServerApi.Hooks.ServerLeave.Register(this, OnLeave);

            Commands.ChatCommands.Add(new Command(
                "mobilecrossplay.admin",
                CmdCrossplay,
                "crossplay",
                "mcp"
            ));

            LoadConfig();

            TShock.Log.ConsoleInfo($"[MobileCrossplay] Plugin started. Server: {_config.ServerVersionString}");
            TShock.Log.ConsoleInfo($"[MobileCrossplay] Allowed client versions: {string.Join(", ", _config.AllowedClientVersions.Keys)}");
            if (_verboseLog)
                TShock.Log.ConsoleInfo("[MobileCrossplay] Verbose mode ENABLED");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ServerApi.Hooks.NetGetData.Deregister(this, OnGetData);
                ServerApi.Hooks.ServerLeave.Deregister(this, OnLeave);
            }
            base.Dispose(disposing);
        }

        private void OnGetData(GetDataEventArgs args)
        {
            if (args.MsgID != PacketTypes.ConnectRequest)
                return;

            int who = args.Msg.whoAmI;

            try
            {
                byte[] buffer = args.Msg.readBuffer;
                int start = args.Index;
                int length = args.Length;

                if (length < 2)
                    return;

                string clientVersionStr;
                using (var ms = new MemoryStream(buffer, start, length))
                using (var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true))
                {
                    try
                    {
                        clientVersionStr = reader.ReadString();
                    }
                    catch
                    {
                        return;
                    }
                }

                if (_verboseLog)
                {
                    TShock.Log.ConsoleInfo($"[MobileCrossplay] [Verbose] Slot {who} connected with version: \"{clientVersionStr}\"");
                }

                if (clientVersionStr == _config.ServerVersionString)
                    return;

                if (!_config.AllowedClientVersions.TryGetValue(clientVersionStr, out string? friendlyName))
                    return;

                byte[] newPayload = EncodeString(_config.ServerVersionString);
                byte[] oldPayload = EncodeString(clientVersionStr);

                bool match = true;
                if (start + oldPayload.Length > buffer.Length)
                    match = false;
                else
                    for (int i = 0; i < oldPayload.Length && match; i++)
                        if (buffer[start + i] != oldPayload[i])
                            match = false;

                if (!match)
                {
                    TShock.Log.ConsoleWarn(
                        $"[MobileCrossplay] Warning: slot {who} buffer did not match exactly. Attempting direct patch anyway.");
                }

                if (newPayload.Length == oldPayload.Length)
                {
                    Array.Copy(newPayload, 0, buffer, start, newPayload.Length);
                }
                else
                {
                    int headerSize = start;
                    byte[] newBuffer = new byte[headerSize + newPayload.Length];
                    Array.Copy(buffer, 0, newBuffer, 0, headerSize);
                    Array.Copy(newPayload, 0, newBuffer, headerSize, newPayload.Length);

                    ushort newTotalLen = (ushort)(1 + newPayload.Length);
                    newBuffer[0] = (byte)(newTotalLen & 0xFF);
                    newBuffer[1] = (byte)((newTotalLen >> 8) & 0xFF);

                    if (newBuffer.Length <= buffer.Length)
                    {
                        Array.Copy(newBuffer, 0, buffer, 0, newBuffer.Length);
                        TrySetLength(args, newPayload.Length);
                    }
                    else
                    {
                        TShock.Log.ConsoleError(
                            $"[MobileCrossplay] ERROR: not enough buffer space to patch slot {who}. Client will be rejected for version mismatch.");
                        return;
                    }
                }

                _patchedClients.Add(who);

                TShock.Log.ConsoleInfo(
                    $"[MobileCrossplay] ✓ Slot {who} - client version patched: \"{clientVersionStr}\" ({friendlyName}) -> \"{_config.ServerVersionString}\"");
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError($"[MobileCrossplay] Exception in OnGetData (slot {who}): {ex}");
            }
        }

        private void OnLeave(LeaveEventArgs args)
        {
            if (_patchedClients.Remove(args.Who))
            {
                TShock.Log.ConsoleInfo($"[MobileCrossplay] Slot {args.Who} (patched mobile client) disconnected.");
            }
        }

        private void CmdCrossplay(CommandArgs args)
        {
            if (args.Parameters.Count == 0)
            {
                args.Player.SendInfoMessage("[MobileCrossplay] Usage: /crossplay <info|verbose|versions>");
                return;
            }

            switch (args.Parameters[0].ToLower())
            {
                case "info":
                    args.Player.SendInfoMessage($"[MobileCrossplay] Server: {_config.ServerVersionString}");
                    args.Player.SendInfoMessage($"[MobileCrossplay] Active mobile clients: {_patchedClients.Count}");
                    args.Player.SendInfoMessage($"[MobileCrossplay] Verbose: {(_verboseLog ? "ON" : "OFF")}");
                    break;

                case "verbose":
                    _verboseLog = !_verboseLog;
                    args.Player.SendSuccessMessage($"[MobileCrossplay] Verbose {(_verboseLog ? "ENABLED" : "DISABLED")}.");
                    TShock.Log.ConsoleInfo($"[MobileCrossplay] Verbose {(_verboseLog ? "enabled" : "disabled")} by {args.Player.Name}.");
                    break;

                case "versions":
                    args.Player.SendInfoMessage("[MobileCrossplay] Allowed client versions:");
                    foreach (var kvp in _config.AllowedClientVersions)
                        args.Player.SendInfoMessage($"  {kvp.Key} -> {kvp.Value}");
                    break;

                default:
                    args.Player.SendErrorMessage("[MobileCrossplay] Unknown subcommand. Usage: /crossplay <info|verbose|versions>");
                    break;
            }
        }

        private static byte[] EncodeString(string s)
        {
            byte[] strBytes = Encoding.UTF8.GetBytes(s);
            byte[] lenBytes = Encode7BitInt(strBytes.Length);
            byte[] result = new byte[lenBytes.Length + strBytes.Length];
            Array.Copy(lenBytes, 0, result, 0, lenBytes.Length);
            Array.Copy(strBytes, 0, result, lenBytes.Length, strBytes.Length);
            return result;
        }

        private static byte[] Encode7BitInt(int value)
        {
            var bytes = new List<byte>(3);
            uint v = (uint)value;
            while (v >= 0x80)
            {
                bytes.Add((byte)(v | 0x80));
                v >>= 7;
            }
            bytes.Add((byte)v);
            return bytes.ToArray();
        }

        private static void TrySetLength(GetDataEventArgs args, int newLength)
        {
            try
            {
                var prop = typeof(GetDataEventArgs).GetProperty("Length", BindingFlags.Public | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(args, newLength);
                    return;
                }

                var field = typeof(GetDataEventArgs).GetField("Length", BindingFlags.Public | BindingFlags.Instance);
                field?.SetValue(args, newLength);
            }
            catch
            {
            }
        }

        private void LoadConfig()
        {
            string configPath = GetConfigPath();

            if (!File.Exists(configPath))
            {
                _config = MobileCrossplayConfig.CreateDefault();
                SaveConfig(configPath, _config);
                _verboseLog = _config.Verbose;
                return;
            }

            try
            {
                string json = File.ReadAllText(configPath);
                MobileCrossplayConfig? loaded = JsonSerializer.Deserialize<MobileCrossplayConfig>(json);
                _config = MobileCrossplayConfig.Normalize(loaded);
                _verboseLog = _config.Verbose;
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError($"[MobileCrossplay] Error reading {ConfigFileName}: {ex.Message}. Default configuration will be used.");
                _config = MobileCrossplayConfig.CreateDefault();
                _verboseLog = _config.Verbose;
            }
        }

        private static string GetConfigPath()
        {
            string desiredPath = Path.Combine(TShock.SavePath, ConfigFileName);

            if (!Directory.Exists(TShock.SavePath))
                return desiredPath;

            string? existingPath = null;
            foreach (string filePath in Directory.GetFiles(TShock.SavePath, "*.json"))
            {
                if (string.Equals(Path.GetFileName(filePath), ConfigFileName, StringComparison.OrdinalIgnoreCase))
                {
                    existingPath = filePath;
                    break;
                }
            }

            if (existingPath != null && !string.Equals(Path.GetFileName(existingPath), ConfigFileName, StringComparison.Ordinal))
            {
                string tempPath = Path.Combine(TShock.SavePath, $"{ConfigFileName}.casefix.tmp");
                if (File.Exists(tempPath))
                    File.Delete(tempPath);

                File.Move(existingPath, tempPath);
                File.Move(tempPath, desiredPath);
            }

            return desiredPath;
        }

        private static void SaveConfig(string configPath, MobileCrossplayConfig config)
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(config, options);
            File.WriteAllText(configPath, json);
        }
    }

    public class MobileCrossplayConfig
    {
        public string ServerVersionString { get; set; } = "Terraria319";

        public Dictionary<string, string> AllowedClientVersions { get; set; } = new()
        {
            { "Terraria311", "1.4.5.0 (mobile/PC)" },
            { "Terraria312", "1.4.5.1 (mobile/PC)" },
            { "Terraria313", "1.4.5.x (PC)" },
            { "Terraria314", "1.4.5.y (mobile)" },
            { "Terraria315", "1.4.5.2 (mobile/PC)" },
            { "Terraria316", "1.4.5.3 (mobile/PC)" },
            { "Terraria317", "1.4.5.4 (mobile/PC)" },
            { "Terraria318", "1.4.5.5 (mobile/PC)" }
        };

        public bool Verbose { get; set; } = false;

        public static MobileCrossplayConfig CreateDefault() => new();

        public static MobileCrossplayConfig Normalize(MobileCrossplayConfig? config)
        {
            var normalized = config ?? CreateDefault();

            if (string.IsNullOrWhiteSpace(normalized.ServerVersionString))
                normalized.ServerVersionString = "Terraria319";

            if (normalized.AllowedClientVersions == null || normalized.AllowedClientVersions.Count == 0)
                normalized.AllowedClientVersions = CreateDefault().AllowedClientVersions;

            return normalized;
        }
    }
}
