# Changelog

## [0.1.2](https://github.com/sceiler/fancontrol-nzxt/releases/tag/v0.1.2) · 2026-12-30

### USB recovery and fan safety

- Retry a single timed-out duty write below 100% after the next read. The retry checks the latest target and safety limits. Reset and full-speed requests bypass this retry.
- Pause polling on Windows suspend. After resume, wait two seconds before reopening the hub and require fresh status before applying fan targets.
- Allow six seconds for the first valid report. Once connected, keep the three-second stale telemetry limit and five-second host heartbeat limit. On failure, the plugin still attempts 100% duty on managed ports.
- Retry failed connections after 1, 2, 4 and then 5 seconds. Log power transitions, failed operations, rejected reports and recovery under `[NzxtHub]`.

These changes address possible causes of [intermittent RPM loss and fan speed spikes (#6)](https://github.com/sceiler/fancontrol-nzxt/issues/6). The reported once-per-minute pattern remains unconfirmed.

### Compatibility

- Update the build references from Fan Control V284 to V291. Add daily build and test checks against both V291 and the latest stable Fan Control release.
- Document Windows 11 Smart App Control blocking the unsigned plugin and how to distinguish this from a download block.

## [0.1.1](https://github.com/sceiler/fancontrol-nzxt/releases/tag/v0.1.1) · 2026-10-26

- Fix discovery and reads on hubs advertising 512-byte HID reports. Validate the received fan status before sending duty commands.
- Log the plugin version, detected report sizes and first valid fan status.

## [0.1.0](https://github.com/sceiler/fancontrol-nzxt/releases/tag/v0.1.0) · 2026-10-26

- Initial hardware-test build for the five fan ports of the NZXT Control Hub (`1E71:2022`).
