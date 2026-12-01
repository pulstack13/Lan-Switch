# LAN Switch

![Version](https://img.shields.io/badge/version-1.0.0-blue)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-lightgrey)
![License](https://img.shields.io/badge/license-MIT-green)

A small Windows desktop utility that switches a **wired Ethernet adapter** between two
common configurations with one click:

| Mode | Configuration | Typical use |
| --- | --- | --- |
| **Internet (DHCP)** | Address, gateway and DNS obtained automatically from the router | Cable goes to a Wi-Fi/router LAN port |
| **LAN-to-LAN** | Static IPv4 address (default `192.168.10.2/24`), no gateway, no DNS | Cable goes directly to another PC or device on an isolated network |

No more `netsh` commands, Control Panel trips or manual IPv4 dialog edits. Open the app,
pick the mode, done.

![LAN Switch screenshot](docs/screenshot.png)

## Features

- **One-click switching** between DHCP and a static LAN-to-LAN address.
- **Automatic adapter detection** — lists physical Ethernet adapters only (USB and PCI
  cards are included; Wi-Fi, Bluetooth, VPN, Hyper-V and other virtual adapters are filtered out).
- **Auto mode** — probes the selected adapter: if a DHCP server answers it stays in Internet
  mode, otherwise it falls back to the configured static LAN address.
- **Live status** — link state, speed, current IP, gateway and DNS, refreshed every two
  seconds.
- **Configurable static address** — change the IP and prefix length from the Settings dialog;
  stored in `settings.ini` next to the executable.
- **Single UAC prompt** — the executable requests administrator rights in its manifest, so
  switching modes inside the app never triggers another prompt.
- Pinnable to the taskbar.
- **Log file** at `%LOCALAPPDATA%\LanSwitchApp.log` for troubleshooting.

## Requirements

- Windows 10 or Windows 11.
- .NET Framework 4.x (preinstalled on all supported Windows versions).
- Administrator rights (required to change adapter settings).
- A physical Ethernet adapter.

## Build

The project uses the C# compiler that ships with the .NET Framework — no Visual Studio,
MSBuild or NuGet packages are needed.

```powershell
git clone https://github.com/<your-account>/lan-switch.git
cd lan-switch
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The output is `dist\LanSwitchApp.exe`. The build embeds `src\app.ico` and
`src\app.manifest` (which contains the `requireAdministrator` setting).

## Releases

Current version: **1.0.0** — see [CHANGELOG.md](CHANGELOG.md) for details.

Tagged builds are packaged automatically by GitHub Actions. Download the latest
`LanSwitch-v*-win-x64.zip` from the [Releases](../../releases/latest) page, verify it with
`SHA256SUMS.txt`, extract it and run `LanSwitchApp.exe`.

## Usage

1. Run `dist\LanSwitchApp.exe` and accept the UAC prompt.
2. Select the Ethernet adapter from the drop-down (the first connected adapter is selected
   automatically).
3. Choose a mode:
   - **Internet Mode / DHCP (Automatic)** — for a cable connected to a router.
   - **LAN Mode / 192.168.10.2** — for a direct PC-to-PC or device connection.
   - **Auto** — let the app detect which of the two is available.
4. The status area shows the result. In DHCP mode, if no lease arrives the footer warns you
   to check the cable and router.

### Pin to the taskbar

With the app running, right-click its taskbar icon and choose **Pin to taskbar**.

### Install (portable)

There is no installer. Copy `LanSwitchApp.exe` to a permanent folder (for example
`C:\Tools\LanSwitch`), then create a Desktop shortcut or pin the running app to the taskbar.
The app stores its optional `settings.ini` next to the executable, so use a writable folder.

### Command line

The same executable can switch modes without opening the window — useful for shortcuts,
scripts or the Run dialog. Because it is a GUI executable, a shell does not wait for it by
default; use `Start-Process -Wait` when you need the exit code:

```powershell
$p = Start-Process .\LanSwitchApp.exe -ArgumentList '--set','dhcp' -Wait -PassThru
$p.ExitCode

Start-Process .\LanSwitchApp.exe -ArgumentList '--set','lan','--adapter','Ethernet 2' -Wait
```

Available modes are `dhcp`, `lan` and `auto`. The command exits with `0` on success and a
non-zero code on failure. Every run is recorded in the log.

`--set auto` probes the adapter: if a DHCP lease is available it keeps Internet mode,
otherwise it falls back to the static LAN configuration (about 30 seconds worst case).

## How it works

The GUI is a WinForms application. Switching is delegated to an embedded PowerShell script
that uses the `NetTCPIP` module:

- **LAN mode:** disables DHCP, removes existing IPv4 addresses, adds the configured static
  address and clears DNS servers and the default gateway.
- **DHCP mode:** removes manual IPv4 addresses, enables DHCP, resets DNS and triggers a
  bounded `ipconfig /renew` (15 second limit, so the UI can never hang).

Some Windows installations keep DHCP flagged as enabled in the persistent TCP/IP store even
after `Set-NetIPInterface` reports success, which makes `New-NetIPAddress` fail with
`Inconsistent parameters PolicyStore PersistentStore and Dhcp Enabled`. When the helper
detects that state it writes `EnableDHCP`, `IPAddress` and `SubnetMask` for the adapter GUID,
restarts the adapter, removes stale APIPA addresses and verifies the final configuration.
This is why a switch can occasionally take a few seconds longer.

`settings.ini` is optional. If it is missing or invalid, the defaults
(`192.168.10.2`, prefix `24`) are used.

```ini

LanIp=192.168.10.2
LanPrefix=24
```

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Mode shows **Cable Disconnected** | The adapter has no link. Reseat the cable or try another port. |
| DHCP mode ends with `169.254.x.x` | No DHCP server on that segment. Connect the cable to the router, or use LAN mode. |
| **No Adapter** | No physical Ethernet adapter was found. Install drivers or connect a USB adapter, then press Refresh. |
| Switch command failed | Open `%LOCALAPPDATA%\LanSwitchApp.log`; the helper logs the exact PowerShell error. |
| Internet stops after switching | LAN mode intentionally has no gateway. Switch back to Internet mode to restore it. |

Note that LAN mode removes the default gateway on that adapter on purpose, so the machine
keeps using Wi-Fi (or another adapter) for Internet access while the Ethernet link serves the
isolated LAN.

## Repository layout

```
lan-switch/
├── .github/workflows/build.yml   # CI: builds EXE, publishes tagged releases
├── .gitattributes                # line-ending rules
├── build.ps1                     # local build script
├── CHANGELOG.md                  # release history
├── dist/                         # build output (ignored by git)
├── docs/                         # screenshots
├── src/
│   ├── LanSwitchApp.cs           # application source (single file)
│   ├── app.ico                   # multi-size application icon
│   └── app.manifest              # requireAdministrator + DPI awareness
├── LICENSE
└── README.md
```

## License

[MIT](LICENSE)
