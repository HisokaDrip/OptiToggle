# OptiToggle

**A lightweight, reversible Windows 11 performance optimizer built with native .NET/WPF — no bloat, no blind guesswork, and 1-click rollback to your exact original settings.**

By **[HisokaDrip](https://github.com/HisokaDrip)**

---

## Screenshots

### Overview & Live Hardware Gauge
![OptiToggle Overview](assets/screenshots/overview.png)

### Master-Detail Tweaks & Live Technical Inspector
![OptiToggle Tweaks Inspector](assets/screenshots/tweaks.png)

### Live Session Boost (0.5 ms Timer, Standby Purge & Process Freezer)
![OptiToggle Live Boost](assets/screenshots/live-boost.png)

---

## Why OptiToggle? (What Makes It Different)

Most "Windows optimizer" scripts just run blind registry edits and leave you stuck if something breaks. **OptiToggle** is built to be transparent, fast, and reversible:

- **Hardware-Adaptive per PC:** Detects each system's CPU topology, GPU vendor (NVIDIA / AMD / Intel / hybrid laptops), total RAM, active physical NICs, and ready fixed drives at startup — automatically skipping unexposed power GUIDs (like hybrid E-core classes on Ryzen or single-cluster CPUs) and missing Windows build tasks instead of throwing errors or hardcoding tweaks for one GPU.
- **Exact Pre-Change Backup (`baseline.json`):** Before changing *any* setting, OptiToggle saves your exact previous Windows value (or whether the key even existed). Clicking **Toggle Back** or **Revert All** restores your original PC state, not a generic guess.
- **Tiny Single `.exe` (~490 KB):** Uses the `.NET Framework 4.x` / WPF runtime already installed on Windows — zero Electron bloat, zero background installers, zero leftover services.
- **Unlocks Hidden Power & Gaming Settings:** Goes past basic Windows sliders into `powercfg /qh` processor core parking, Intel Energy Performance Preference (`EPP = 0%`), Turbo Boost policy, PCIe ASPM, MMCSS game thread priority, Win11 `GlobalTimerResolutionRequests`, NTFS filesystem overhead, and active-NIC `TCPNoDelay`.
- **Safe Session-Only Live Boost:** Lock kernel timer resolution to `0.5 ms`, purge stale Windows Standby RAM (with an optional low-memory watchdog), or pause/trim background hogs like browsers and overlays — everything restores automatically when you close the app.
- **Honest Audits & Safe Cleanup:** Includes a read-only Disk Space Analyzer, Windows Security audit, Startup Manager (`StartupApproved` reversible), and safe temp cleanup that skips NTFS symlinks/junctions and protects your pagefile.

---

## How It Helps Daily

- **Smoother Frame Times & Lower Latency:** Keeps CPU P-cores/E-cores awake on AC power, removes the `20%` QoS bandwidth reserve, prioritizes foreground games, and prevents Windows GameDVR/Recall/Telemetry background spikes.
- **Reclaim Free SSD Space Safely:** Clears temp folders, Windows crash dumps, and old update downloaders with confirmation before deleting anything.
- **Full Control:** Inspect exact registry paths, service states, `powercfg` indexes, and `fsutil` modes live before and after toggling.
- **Quick Automation via CLI:**
  ```powershell
  OptiToggle.exe --status
  OptiToggle.exe --apply-user-safe
  OptiToggle.exe --apply-maximum
  OptiToggle.exe --revert-all
  ```

---

## Problems We Faced & Fixed While Building It

1. **Modern Standby (`S0ix`) laptops block custom power plans:**
   On many modern laptops, Windows locks out the hidden *Ultimate Performance* scheme and leaves `Balanced` throttled (`4%` core unpark, `45%` EPP). Instead of failing silently, OptiToggle queries hidden power GUIDs via `powercfg /qh` and tunes AC-only indexes right inside `Balanced` — keeping battery life untouched when unplugged.
2. **Naive scripts overwrite unrelated DirectX flags:**
   Writing `DirectXUserGlobalSettings` blindly can wipe other Windows GPU preferences. OptiToggle updates individual semicolon flags while saving the original value cleanly in JSON baselines.
3. **Cluttered "dashboard card" UI hid what mattered:**
   Early builds dumped 40+ rounded boxes, stacked pills, and inline expanders onto one crowded list. Redesigning with a flat matte-charcoal layout, tabular live metrics, an animated arc gauge, and a split Master-Detail Inspector made technical diffs easy to read without visual noise.
4. **Symlink & XAML edge cases under strict compilation:**
   Fixed naive recursive folder deletion so NTFS reparse points/junctions are skipped, and resolved WPF loose-XAML `ControlTemplate` transform targeting so `120 Hz` animations load cleanly without external packages.
5. **Windows' power mode silently cancels power plan tweaks:**
   Picking *Best performance* in Windows Settings sits on top of `Balanced` with its own values. On some laptops that parks cores again (`4%` instead of `100%`) and raises EPP (`25` instead of `0`) while `powercfg` still shows the tuned numbers. OptiToggle now checks which value really applies, shows such tweaks as **Overridden**, switches the plugged-in mode to Balanced when you apply them, and puts your mode back when you toggle them off.
6. **One protected Windows task broke a whole tweak:**
   Windows refuses changes to the `SdbinstMergeDbTask` task, even for administrators. The telemetry tasks tweak stopped halfway there, and **Toggle Back** failed on it too. OptiToggle now leaves that task alone (it only maintains Windows' app-compatibility database) and only writes tasks that really need to change, so a half-applied tweak can be toggled back as well.

---

## Download or Build From Source

### Option 1: Download Prebuilt Binary
Grab `OptiToggle.exe` from the **[Releases](https://github.com/HisokaDrip/OptiToggle/releases)** page and run it (click **Elevate** inside the app when you want Admin-level CPU, network, service, or standby memory tweaks).

### Option 2: Compile Yourself (No IDE Needed)
Windows already includes the compiler used by `build.ps1`:
```powershell
git clone https://github.com/HisokaDrip/OptiToggle.git
cd OptiToggle
powershell -ExecutionPolicy Bypass -File .\build.ps1 -RunTests
```
This builds `OptiToggle.exe` and runs all automated unit + XAML UI tests.
