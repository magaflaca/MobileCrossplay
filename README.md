# MobileCrossplay

TShock plugin that lets mobile Terraria clients (1.4.5.x) connect to a **1.4.5.5 server** running TShock v6 / .NET 9, bypassing the version mismatch kick.

## How it works

When a client connects, Terraria sends a `ConnectRequest` packet (type `1`) containing a version string like `"Terraria317"`. The server compares that string against its own (`"Terraria318"`) and kicks the player if they don't match.

This plugin hooks `NetGetData` at high priority and intercepts that packet **before** the server processes it. If the client's version string is in the allow-list, it gets rewritten in-buffer to the server's string — the server then accepts the connection normally without any further changes.

### Protocol version table (relevant range)

| Terraria version | Protocol string | Notes |
|-----------------|-----------------|-------|
| 1.4.5.1         | `Terraria314`   | |
| 1.4.5.2         | `Terraria315`   | |
| 1.4.5.3         | `Terraria316`   | |
| 1.4.5.4         | `Terraria317`   | ← current mobile (March 2026) |
| 1.4.5.5         | `Terraria318`   | ← server target (TShock v6) |

> These numbers were verified by reading the version string the real client sends. If your mobile client reports a different number, enable verbose mode and check the console output.

---

## Requirements

- **TShock v6** for Terraria 1.4.5.5
- **.NET 9** runtime (bundled with TShock v6)

---

## Installation

1. Download `MobileCrossplay.dll` from the [Releases](../../releases) page.
2. Drop it into your server's `ServerPlugins/` folder.
3. Restart the server. You should see:
   ```
   [MobileCrossplay] Plugin iniciado. Servidor: Terraria318
   [MobileCrossplay] Versiones cliente permitidas: Terraria314, Terraria315, Terraria316, Terraria317
   ```

---

## Commands

Requires the `mobilecrossplay.admin` permission (superadmins have it by default).

| Command | Description |
|---------|-------------|
| `/crossplay info` | Shows server version, number of currently connected mobile clients, and verbose status |
| `/crossplay versions` | Lists all allowed client version strings |
| `/crossplay verbose` | Toggles verbose logging (prints every client's version string on connect, useful for debugging unknown versions) |

Alias: `/mcp`

---

## Configuration

A config file is created automatically at `tshock/mobilecrossplay.txt` on first run:

```ini
# MobileCrossplay config
# verbose=true  → prints every client's version string to console on connect
verbose=false
```

---

## Building from source

### Requirements

- Visual Studio 2022 (v17+) with .NET 9 support
- TShock v6 DLLs as references

### Steps

1. Clone the repo and open `MobileCrossplay.sln`.
2. Create a `lib/` folder inside `MobileCrossplay/` and copy the following DLLs from your TShock v6 installation (same folder as `TerrariaServer.exe`):
   ```
   MobileCrossplay/
   └── MobileCrossplay/
       ├── lib/
       │   ├── TShock.dll
       │   ├── TerrariaServerAPI.dll
       │   └── OTAPI.dll
       ├── MobileCrossplay.cs
       └── MobileCrossplay.csproj
   ```
3. Build in **Release** mode (`Ctrl+Shift+B`).
4. Output: `MobileCrossplay/bin/Release/MobileCrossplay.dll`

---

## Troubleshooting

**Mobile client still gets kicked**

1. Run `/crossplay verbose` on the server console.
2. Attempt to connect from mobile.
3. Look for a line like:
   ```
   [MobileCrossplay] [Verbose] Slot 0 conectando con versión: "TerrariaXXX"
   ```
4. If that number isn't in the allow-list, add it to the `AllowedClientVersions` dictionary in `MobileCrossplay.cs` and recompile:
   ```csharp
   { "TerrariaXXX", "1.4.5.X (mobile)" },
   ```

**Build error: TShock.dll not found**

Make sure the `lib/` folder exists inside `MobileCrossplay/` and contains all three DLLs. The `.csproj` references them with relative paths (`lib\TShock.dll`).

---

## Caveats

- This plugin only rewrites the version handshake string — it does **not** translate packets. It works because minor 1.4.5.x point releases share the same packet structure. If Re-Logic introduces a breaking packet format change between versions (unlikely for hotfixes), players might experience subtle issues after connecting.
- Tested with TShock v6 / Terraria 1.4.5.5. If TShock updates its target version, update `ServerVersionString` in the source accordingly.

---

## License

MIT — see [LICENSE](LICENSE).

---

## Credits

- [isawicca](mailto:magaflaca@proton.me)


