# FanControl.NzxtHub

A [Fan Control](https://github.com/Rem0o/FanControl.Releases) plugin for the **NZXT Control Hub**. Provides speed control and paired RPM readings for all five fan ports. Fan Control manages your curves, temperature sources and profiles.

[Changelog](https://github.com/sceiler/fancontrol-nzxt/blob/main/CHANGELOG.md) · [Latest release](https://github.com/sceiler/fancontrol-nzxt/releases/latest)

## Compatibility

- **Controller:** NZXT Control Hub, USB ID `1E71:2022`. Other NZXT controllers and Kraken coolers are not supported.
- **Host:** Windows, x64 Fan Control. Built against the V291 plugin API, targeting .NET Standard 2.0.
- **Scope:** Fan speed control only; no RGB control. Fans sharing a port also share its speed setting.

Fan control has been confirmed on the maintainer's hub. See the [hardware verification record](docs/protocol.md#hardware-verification-record) for details and remaining checks. NZXT CAM, Camless, liquidctl and Python are not required to run the plugin.

### Identify your controller

Open **Windows PowerShell** and list connected NZXT devices with [Get-PnpDevice](https://learn.microsoft.com/en-us/powershell/module/pnpdevice/get-pnpdevice):

```powershell
Get-PnpDevice -PresentOnly |
    Where-Object { $_.InstanceId -like '*VID_1E71&PID_*' } |
    Format-List FriendlyName, InstanceId
```

Look for **`VID_1E71&PID_2022`** in `InstanceId`: `1E71` is the vendor ID and `2022` is the product ID. A different product ID identifies a different model. Multiple USB/HID entries for one hub are normal. Detection is automatic; you do not need to enter an ID in the plugin.

## Install

1. Download the **FanControl.NzxtHub** ZIP from the [latest release assets](https://github.com/sceiler/fancontrol-nzxt/releases/latest) and extract it, or download the DLL directly. The **Source code** archives do not contain the compiled plugin.
2. Exit **NZXT CAM** from its tray icon and disable its automatic startup. Close any other software controlling the same hub, including Camless, liquidctl or RGB utilities.
3. Right-click `FanControl.NzxtHub.dll` from step 1 and select **Properties → General**. Under **Security**, check **Unblock** if shown and click **Apply**. Alternatively, open PowerShell in the folder containing the DLL and run:

   ```powershell
   Unblock-File -LiteralPath '.\FanControl.NzxtHub.dll'
   ```

   [Unblock-File](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/unblock-file) removes the same download marker. If Windows still blocks the plugin, see the [known issue with Smart App Control](#known-issue-windows-11-smart-app-control).

4. In Fan Control, choose **Settings → Install plugin** and select the DLL. For manual installation, close Fan Control and stop its service if used, copy the DLL into its `Plugins` folder, then restart.
5. Find **NZXT Hub Fan 1–5**, with paired RPM sensors. On an idle PC, test each populated port at **70%**, then **100%**, checking RPM and physical fan response before assigning curves. Monitor temperatures while testing.

## Known issue: Windows 11 Smart App Control

Fan Control may start without showing **NZXT Hub Fan 1–5**. Windows 11 Smart App Control can block the unsigned `FanControl.NzxtHub.dll` even after you unblock the download in step 3.

> **Why is the DLL unsigned?** The SignPath Foundation declined my application for free signing because the project is still too small. Paid signing is beyond my budget for this hobby project. [SignPath’s Starter plan](https://docs.signpath.io/change-subscription) costs $500 a year, and its certificate requires a legally registered organization. I maintain the plugin as an individual.

1. Check the Windows Security notification for **Smart App Control**. In Event Viewer, go to **Applications and Services Logs → Microsoft → Windows → CodeIntegrity → Operational**. Look for [event 3077](https://learn.microsoft.com/en-us/windows/security/application-security/application-control/app-control-for-business/operations/event-id-explanations) naming `FanControl.exe` and `FanControl.NzxtHub.dll` at startup. This event confirms an application control block. Other policies can also cause it.
2. [Smart App Control does not let you exclude or manually approve a single DLL](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/smart-app-control-frequently-asked-questions). If you want to keep Smart App Control enabled, you can use NZXT CAM to control the hub instead. Before opening CAM, exit Fan Control and stop the FanControl service if it is running.
3. If you choose to disable Smart App Control, go to **Windows Security → App & browser control → Smart App Control settings → Off**. **This reduces protection for the entire PC.**

If Smart App Control is already off, check [Troubleshooting](#troubleshooting) and the event's policy details before changing any other settings.

## Update or remove

1. Exit Fan Control from its tray icon. If using service mode, open `services.msc` and stop the **FanControl** service.
2. Locate `FanControl.NzxtHub.dll` under the installation's `Plugins` folder, including subfolders. Replace and [unblock](#install) it to update, or delete it to uninstall. Keep only one installed copy and retain your configuration files.
3. Restart the service if used, then Fan Control.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Plugin does not appear | Check [Windows download blocking](#install) and [Smart App Control](#known-issue-windows-11-smart-app-control). Verify the DLL is in `Plugins`, use x64 Fan Control and restart Fan Control and its service. |
| RPM briefly disappears and fans speed up | Check the logs for a duty write failure, stale status, a restart or a power transition. Record the time and duration of two or three incidents and include the surrounding `[NzxtHub]` lines. |
| Hub is not detected | Confirm `VID_1E71&PID_2022`, check USB/power connections and close competing control software. After attaching a hub, use **Refresh sensors detection**. |
| RPM is unavailable or controls do not respond | Empty ports have no reading. For connected fans, check the logs below before calibrating or assigning curves. |
| Controls change after moving the hub | Without a serial number, sensor IDs use the USB path. Moving the hub to another USB port can change them. |

Logs are next to `FanControl.exe`: **`log.txt`**, plus **`service_log.txt`** in service mode. Search for `[NzxtHub]`. `Received first valid fan status` confirms telemetry is arriving; device discovery alone does not confirm speed control. When reporting a problem, include the hub model, firmware if known, Fan Control/plugin versions and the full error block with its stack trace.

## Cooling behavior

The plugin waits for valid fan status before sending speed commands. It attempts **100% speed on managed ports** when a control is disabled/reset, during clean shutdown, or when its running worker detects stale telemetry or a stalled host. Unmanaged ports are left alone.

Starting with 0.1.2, the plugin allows up to six seconds for the first valid reading. During operation the three-second stale reading and five-second host heartbeat limits still apply. A single timeout on a normal duty write below 100% gets one retry after the next read. On suspend, the worker attempts full speed on managed ports and closes the USB connection. After resume it waits two seconds before reopening the hub and waits for fresh readings before applying targets.

**A process crash or broken USB connection can leave the hub at its last speed.** Full-speed fallback is best effort; the plugin does not restore an autonomous fan curve. See [protocol and fallback details](docs/protocol.md).

## Build and test

Requires **.NET SDK 10.0.403** (or a later patch in that feature band), Python 3 and an x64 .NET runtime for tests. On Apple Silicon, use the x64 SDK under Rosetta.

```sh
python3 scripts/prepare_references.py
dotnet build -c Release
dotnet test -c Release
python3 scripts/package.py
```

The .NET SDK compiles the C# plugin to `src/FanControl.NzxtHub/bin/Release/netstandard2.0/FanControl.NzxtHub.dll`. The packaging script creates `dist/FanControl.NzxtHub-0.1.2.zip` and its SHA-256 checksum.

Build references come from a hash-checked Fan Control V291 archive. Fan Control supplies `FanControl.Plugins.dll` and `HidSharp.dll` at runtime. Neither is redistributed.

[Fan Control compatibility](https://github.com/sceiler/fancontrol-nzxt/actions/workflows/compatibility.yml) builds and tests against the pinned and latest stable .NET 10 host references daily, on pull requests, on pushes to the default branch and on manual runs. To check a new host locally, run `python3 scripts/prepare_references.py --latest` before building. Run the same script without the flag to restore the pins before packaging. The tests simulate hub traffic and do not establish hardware compatibility.

## Credits and license

Created by [Yi Min Yang](https://www.yiminyang.dev/) ([@sceiler](https://github.com/sceiler)), with OpenAI Codex assistance. Inspired by [Camless](https://github.com/kleju13/camless) by @kleju13 and its contributors, with protocol references from Camless and [liquidctl](https://github.com/liquidctl/liquidctl). See [protocol sources and attribution](docs/protocol.md).

[MIT License](LICENSE). Provided as is, without warranty. Third-party material retains its own terms. This is an independent community project, unaffiliated with NZXT, Fan Control or Camless. NZXT, CAM and Kraken are trademarks of NZXT, Inc.
