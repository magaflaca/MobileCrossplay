using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Terraria;
using TerrariaApi.Server;
using TShockAPI;

namespace MobileCrossplay
{
    /// <summary>
    /// MobileCrossplay — TShock v6 plugin para .NET 9.
    ///
    /// Permite que clientes de Terraria 1.4.4.x y 1.4.5.x se conecten a un servidor
    /// 1.4.5.5 (TShock v6) sin ser expulsados por incompatibilidad de versión.
    ///
    /// Cómo funciona:
    ///   1. Al conectar, el cliente envía un paquete tipo 1 (ConnectRequest) con la
    ///      cadena "Terraria{N}", donde N es el número interno del protocolo.
    ///   2. Este plugin intercepta ese paquete ANTES de que el servidor lo procese,
    ///      usando el hook NetGetData de TerrariaServerAPI (prioridad 1000).
    ///   3. Si el string coincide con alguna entrada del diccionario AllowedClientVersions,
    ///      se reescribe en el buffer para que quede como el string del servidor
    ///      (ServerVersionString = "Terraria318"), y el servidor acepta al jugador.
    ///   4. El slot del jugador modificado se registra en _patchedClients para logging.
    ///
    /// Números de protocolo verificados:
    ///   1.4.4.9  → Terraria279
    ///   1.4.5.1  → Terraria314
    ///   1.4.5.2  → Terraria315
    ///   1.4.5.3  → Terraria316
    ///   1.4.5.4  → Terraria317   ← versión móvil actual (marzo 2026)
    ///   1.4.5.5  → Terraria318   ← versión del servidor (TShock v6)
    ///
    /// Para descubrir el número exacto de un cliente desconocido, activa el modo
    /// verbose con /crossplay verbose y observa la consola al intentar conectar.
    /// </summary>
    [ApiVersion(2, 1)]
    public class MobileCrossplayPlugin : TerrariaPlugin
    {
        public override string Name        => "MobileCrossplay";
        public override string Author      => "isawicca";
        public override string Description => "Permite conexión de clientes móviles 1.4.5.x a servidor 1.4.5.5";
        public override Version Version    => Assembly.GetExecutingAssembly().GetName().Version!;

        // ---------------------------------------------------------------
        // Versión de protocolo del SERVIDOR (TShock v6 para Terraria 1.4.5.5)
        // Si en el futuro hay una 1.4.5.6 en el servidor, actualiza este valor.
        // ---------------------------------------------------------------
        private const string ServerVersionString = "Terraria318";

        // ---------------------------------------------------------------
        // Mapa de versiones de CLIENTE permitidas → nombre amigable para log
        // Agrega o quita versiones según necesites.
        // La clave es exactamente el string que el cliente envía.
        // ---------------------------------------------------------------
        private static readonly Dictionary<string, string> AllowedClientVersions = new()
        {
            { "Terraria279", "1.4.4.9 (móvil/PC)" },
            { "Terraria314", "1.4.5.1 (móvil/PC)" },
            { "Terraria315", "1.4.5.2 (móvil/PC)" },
            { "Terraria316", "1.4.5.3 (móvil/PC)" },
            { "Terraria317", "1.4.5.4 (móvil)" },   // versión móvil actual a marzo 2026
            // "Terraria285" es el servidor — no hace falta spoofear
        };

        // Registro de clientes cuya versión fue parcheada en esta sesión
        private readonly HashSet<int> _patchedClients = new();

        // Si true, imprime en consola el string de versión de TODOS los clientes
        // (útil para descubrir el número real de un cliente desconocido)
        private bool _verboseLog = false;

        public MobileCrossplayPlugin(Main game) : base(game) { }

        public override void Initialize()
        {
            ServerApi.Hooks.NetGetData.Register(this, OnGetData, 1000); // prioridad alta
            ServerApi.Hooks.ServerLeave.Register(this, OnLeave);

            // Comando de administración en el chat
            Commands.ChatCommands.Add(new Command(
                "mobilecrossplay.admin",
                CmdCrossplay,
                "crossplay",
                "mcp"
            ));

            // Leer configuración simple desde tshock/mobilecrossplay.txt si existe
            LoadConfig();

            TShock.Log.ConsoleInfo($"[MobileCrossplay] Plugin iniciado. Servidor: {ServerVersionString}");
            TShock.Log.ConsoleInfo($"[MobileCrossplay] Versiones cliente permitidas: {string.Join(", ", AllowedClientVersions.Keys)}");
            if (_verboseLog)
                TShock.Log.ConsoleInfo("[MobileCrossplay] Modo verbose ACTIVADO");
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

        // ---------------------------------------------------------------
        // HOOK PRINCIPAL: intercepta paquetes entrantes de red
        // ---------------------------------------------------------------
        private void OnGetData(GetDataEventArgs args)
        {
            // Solo nos importa el paquete tipo 1 = ConnectRequest
            if (args.MsgID != PacketTypes.ConnectRequest)
                return;

            // args.Index = índice del jugador en Netplay.Clients
            int who = args.Msg.whoAmI;

            try
            {
                // Leer el buffer del paquete
                // El payload de ConnectRequest es simplemente un string .NET (length-prefixed)
                // Estructura del buffer: [2 bytes longitud total][1 byte tipo][payload...]
                // args.Index apunta al inicio del payload dentro de readBuffer
                // args.Length es la longitud del payload

                byte[] buffer = args.Msg.readBuffer;
                int start   = args.Index;
                int length  = args.Length;

                if (length < 2) return; // demasiado corto para contener nada

                // Leer el string usando BinaryReader (mismo formato que Terraria usa)
                string clientVersionStr;
                using (var ms = new MemoryStream(buffer, start, length))
                using (var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true))
                {
                    try { clientVersionStr = reader.ReadString(); }
                    catch { return; } // si falla la lectura, ignorar
                }

                // Log verbose: mostrar el string recibido de todos los clientes
                if (_verboseLog)
                {
                    TShock.Log.ConsoleInfo(
                        $"[MobileCrossplay] [Verbose] Slot {who} conectando con versión: \"{clientVersionStr}\"");
                }

                // Si el cliente ya tiene la versión del servidor, no hacer nada
                if (clientVersionStr == ServerVersionString)
                    return;

                // ¿Es una versión permitida que debemos parchear?
                if (!AllowedClientVersions.TryGetValue(clientVersionStr, out string? friendlyName))
                {
                    // No es conocida — dejar que Terraria la rechace normalmente
                    // (o la acepte si hay otra lógica)
                    return;
                }

                // ---- PARCHE: reemplazar el string en el buffer ----
                // Necesitamos escribir "Terraria285" (ServerVersionString) en el mismo
                // espacio que ocupaba el string original del cliente.
                //
                // Formato de string .NET BinaryWriter:
                //   - 1 o más bytes de longitud (7-bit encoded)
                //   - N bytes UTF-8
                //
                // Si el string de reemplazo tiene distinto tamaño que el original,
                // necesitamos reconstruir el buffer completo del paquete.

                byte[] newPayload = EncodeString(ServerVersionString);
                byte[] oldPayload = EncodeString(clientVersionStr);

                // Verificar que los bytes originales están donde esperamos
                bool match = true;
                if (start + oldPayload.Length > buffer.Length)
                    match = false;
                else
                    for (int i = 0; i < oldPayload.Length && match; i++)
                        if (buffer[start + i] != oldPayload[i])
                            match = false;

                if (!match)
                {
                    // El buffer no coincide exactamente; intentar de todas formas
                    // con una escritura directa (puede fallar si difieren en tamaño)
                    TShock.Log.ConsoleWarn(
                        $"[MobileCrossplay] Advertencia: buffer del slot {who} no coincide exactamente. " +
                        "Intentando parche directo de todas formas.");
                }

                // Si los strings tienen el mismo tamaño de bytes codificados → parche in-place simple
                if (newPayload.Length == oldPayload.Length)
                {
                    Array.Copy(newPayload, 0, buffer, start, newPayload.Length);
                }
                else
                {
                    // Tamaños diferentes: reconstruir el buffer completo del paquete.
                    // El buffer de Terraria tiene esta estructura:
                    //   [0..1]   = ushort longitud total del mensaje (type + payload)
                    //   [2]      = byte tipo del mensaje
                    //   [3..]    = payload
                    // args.Msg.readBuffer incluye el encabezado completo.
                    // start = 3 (índice donde empieza el payload, después del header)

                    int headerSize = start; // generalmente 3, puede variar

                    // Construir nuevo payload
                    byte[] newBuffer = new byte[headerSize + newPayload.Length];
                    // Copiar header (length placeholder + type byte)
                    Array.Copy(buffer, 0, newBuffer, 0, headerSize);
                    // Copiar nuevo payload
                    Array.Copy(newPayload, 0, newBuffer, headerSize, newPayload.Length);

                    // Actualizar el campo de longitud (ushort en los primeros 2 bytes)
                    // Longitud = tipo (1 byte) + payload
                    ushort newTotalLen = (ushort)(1 + newPayload.Length); // +1 for type byte
                    newBuffer[0] = (byte)(newTotalLen & 0xFF);
                    newBuffer[1] = (byte)((newTotalLen >> 8) & 0xFF);

                    // Copiar el nuevo buffer al buffer del mensaje original
                    // Solo es seguro si el nuevo buffer cabe en el espacio disponible
                    if (newBuffer.Length <= buffer.Length)
                    {
                        Array.Copy(newBuffer, 0, buffer, 0, newBuffer.Length);
                        // Actualizar el campo Length en los args para que Terraria
                        // sepa cuántos bytes leer del payload
                        // (accedemos via reflexión porque es readonly en algunas versiones)
                        TrySetLength(args, newPayload.Length);
                    }
                    else
                    {
                        TShock.Log.ConsoleError(
                            $"[MobileCrossplay] ERROR: no hay espacio en el buffer para el parche del slot {who}. " +
                            "El cliente será rechazado por versión incompatible.");
                        return;
                    }
                }

                // Registrar al cliente como parcheado
                _patchedClients.Add(who);

                TShock.Log.ConsoleInfo(
                    $"[MobileCrossplay] ✓ Slot {who} — versión de cliente parcheada: " +
                    $"\"{clientVersionStr}\" ({friendlyName}) → \"{ServerVersionString}\"");
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError($"[MobileCrossplay] Excepción en OnGetData (slot {who}): {ex}");
            }
        }

        // ---------------------------------------------------------------
        // Limpieza cuando el jugador se desconecta
        // ---------------------------------------------------------------
        private void OnLeave(LeaveEventArgs args)
        {
            if (_patchedClients.Remove(args.Who))
            {
                TShock.Log.ConsoleInfo(
                    $"[MobileCrossplay] Slot {args.Who} (cliente móvil parcheado) desconectado.");
            }
        }

        // ---------------------------------------------------------------
        // Comando de administración: /crossplay o /mcp
        // ---------------------------------------------------------------
        private void CmdCrossplay(CommandArgs args)
        {
            if (args.Parameters.Count == 0)
            {
                args.Player.SendInfoMessage("[MobileCrossplay] Uso: /crossplay <info|verbose|versions>");
                return;
            }

            switch (args.Parameters[0].ToLower())
            {
                case "info":
                    args.Player.SendInfoMessage($"[MobileCrossplay] Servidor: {ServerVersionString}");
                    args.Player.SendInfoMessage($"[MobileCrossplay] Clientes móviles activos: {_patchedClients.Count}");
                    args.Player.SendInfoMessage($"[MobileCrossplay] Verbose: {(_verboseLog ? "ON" : "OFF")}");
                    break;

                case "verbose":
                    _verboseLog = !_verboseLog;
                    args.Player.SendSuccessMessage(
                        $"[MobileCrossplay] Verbose {(_verboseLog ? "ACTIVADO" : "DESACTIVADO")}.");
                    TShock.Log.ConsoleInfo(
                        $"[MobileCrossplay] Verbose {(_verboseLog ? "activado" : "desactivado")} " +
                        $"por {args.Player.Name}.");
                    break;

                case "versions":
                    args.Player.SendInfoMessage("[MobileCrossplay] Versiones cliente permitidas:");
                    foreach (var kvp in AllowedClientVersions)
                        args.Player.SendInfoMessage($"  {kvp.Key} → {kvp.Value}");
                    break;

                default:
                    args.Player.SendErrorMessage("[MobileCrossplay] Subcomando desconocido. Uso: /crossplay <info|verbose|versions>");
                    break;
            }
        }

        // ---------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------

        /// <summary>
        /// Codifica un string con el mismo formato que BinaryWriter.Write(string),
        /// que usa una longitud 7-bit-encoded seguida de bytes UTF-8.
        /// </summary>
        private static byte[] EncodeString(string s)
        {
            byte[] strBytes = Encoding.UTF8.GetBytes(s);
            byte[] lenBytes = Encode7BitInt(strBytes.Length);
            byte[] result   = new byte[lenBytes.Length + strBytes.Length];
            Array.Copy(lenBytes, 0, result, 0, lenBytes.Length);
            Array.Copy(strBytes, 0, result, lenBytes.Length, strBytes.Length);
            return result;
        }

        /// <summary>
        /// Codifica un int usando el formato 7-bit variable-length que usa BinaryWriter.
        /// </summary>
        private static byte[] Encode7BitInt(int value)
        {
            var bytes = new System.Collections.Generic.List<byte>(3);
            uint v = (uint)value;
            while (v >= 0x80)
            {
                bytes.Add((byte)(v | 0x80));
                v >>= 7;
            }
            bytes.Add((byte)v);
            return bytes.ToArray();
        }

        /// <summary>
        /// Intenta actualizar el campo Length de GetDataEventArgs via reflexión,
        /// necesario cuando el nuevo payload tiene diferente tamaño al original.
        /// </summary>
        private static void TrySetLength(GetDataEventArgs args, int newLength)
        {
            try
            {
                var prop = typeof(GetDataEventArgs).GetProperty("Length",
                    BindingFlags.Public | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(args, newLength);
                    return;
                }
                var field = typeof(GetDataEventArgs).GetField("Length",
                    BindingFlags.Public | BindingFlags.Instance);
                field?.SetValue(args, newLength);
            }
            catch
            {
                // Si falla la reflexión, no es crítico — el parche in-buffer puede funcionar igual
            }
        }

        /// <summary>
        /// Lee un archivo de configuración simple (una opción por línea: clave=valor)
        /// desde tshock/mobilecrossplay.txt
        /// </summary>
        private void LoadConfig()
        {
            string configPath = Path.Combine(TShock.SavePath, "mobilecrossplay.txt");
            if (!File.Exists(configPath))
            {
                // Crear un archivo de ejemplo
                File.WriteAllText(configPath,
                    "# Configuración de MobileCrossplay\n" +
                    "# verbose=true  → imprime el string de versión de todos los clientes en consola\n" +
                    "verbose=false\n");
                return;
            }

            foreach (string rawLine in File.ReadAllLines(configPath))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("#") || !line.Contains('=')) continue;
                int eq = line.IndexOf('=');
                string key = line[..eq].Trim().ToLower();
                string val = line[(eq + 1)..].Trim().ToLower();
                if (key == "verbose")
                    _verboseLog = val is "true" or "1" or "yes";
            }
        }
    }
}
