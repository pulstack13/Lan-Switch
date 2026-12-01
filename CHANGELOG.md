# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-12-02

First public release.

### Added

- One-click switching between DHCP (Internet) and a static LAN-to-LAN address.
- Automatic detection of physical Ethernet adapters, with Wi-Fi, VPN and virtual
  adapters filtered out.
- **Auto** mode: probes for a DHCP lease and falls back to the static LAN configuration
  when no server answers.
- Live link state, speed, IPv4 address, gateway and DNS information.
- Settings dialog for the static IPv4 address and prefix length, stored in `settings.ini`.
- Portable single-file executable with an embedded multi-size icon and an
  administrator manifest, so switching modes does not trigger repeated UAC prompts.
- English UI, taskbar pinning, and a log file at `%LOCALAPPDATA%\LanSwitchApp.log`.
- PowerShell build script and GitHub Actions workflow that builds every push and
  publishes tagged releases.

### Fixed

- Windows can leave DHCP enabled in the persistent TCP/IP store even after
  `Set-NetIPInterface` reports success. The switch helper now detects this, writes the
  adapter's persistent configuration, restarts the adapter when required, and verifies
  the result.
- Stale APIPA (`169.254.x.x`) addresses are removed during LAN switches, preventing
  dual-IP states.
- `ipconfig /renew` is time-bounded, so a missing DHCP server cannot hang the UI.
- Static addresses are preferred over APIPA in the status display.

[1.0.0]: ../../releases/tag/v1.0.0
