using System;
using System.Collections.Generic;

namespace OptiToggle
{
    public static class OptimizationCatalog
    {
        public static List<OptimizationItem> GetAll()
        {
            return GetAll(null);
        }

        public static List<OptimizationItem> GetAll(SystemSnapshot snap)
        {
            string gpuLabel = ResolvePrimaryGpuLabel(snap);
            string cpuLabel = (snap != null && !string.IsNullOrEmpty(snap.CpuName)) ? snap.CpuName.Trim() : "your CPU";
            string ramText = (snap != null && snap.TotalRamGB > 0)
                ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0} GB", Math.Round(snap.TotalRamGB))
                : "installed";
            bool hasNvidia = snap != null && !string.IsNullOrEmpty(snap.GpuSummary) &&
                snap.GpuSummary.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasDualGpu = snap != null && !string.IsNullOrEmpty(snap.GpuSummary) &&
                snap.GpuSummary.IndexOf("+", StringComparison.Ordinal) >= 0;
            string hagsBenefit = hasNvidia
                ? "Lets " + gpuLabel + " hardware scheduler manage its own VRAM queue; required for DLSS 3/4 Frame Generation."
                : "Lets " + gpuLabel + " hardware scheduler manage its own VRAM queue for lower latency & modern frame pacing.";

            List<OptimizationItem> items = new List<OptimizationItem>();

            // === GAMING & GPU ===
            items.Add(BuildItem(
                "enable_game_mode",
                "Enable Windows Game Mode",
                TweakCategory.GamingGpu,
                "Turns on Windows Game Mode so background updates/tasks yield CPU & GPU time to fullscreen/borderless games.",
                "Reduces background scheduling jitter during gaming and 3D sessions.",
                ApplyImpact.Instant, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\GameBar", "AllowAutoGameMode", "DWord", "1", true, "0"),
                    Reg("HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", "DWord", "1", true, "0")
                }));

            items.Add(BuildItem(
                "disable_gamedvr",
                "Disable GameDVR & Background Capture",
                TweakCategory.GamingGpu,
                "Stops Xbox Game Bar / GameDVR from silently capturing background video buffers during D3D12/DXR games.",
                "Saves " + gpuLabel + " VRAM & hardware encoder overhead and improves 1% low frame pacing.",
                ApplyImpact.Instant, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"System\GameConfigStore", "GameDVR_Enabled", "DWord", "0", true, "1"),
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", "DWord", "0", true, "1"),
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", "DWord", "0", true, "0")
                }));

            items.Add(BuildItem(
                "win11_windowed_games_vrr",
                "Enable Optimizations for Windowed Games & VRR",
                TweakCategory.GamingGpu,
                "Enables DX10/11/12 Flip-model upgrade (SwapEffectUpgradeEnable=1) and VRR optimization (VRROptimizeEnable=1) globally.",
                "Cuts borderless-windowed display latency and unlocks VRR / Flip presentation.",
                ApplyImpact.Instant, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings", "String", "VRROptimizeEnable=1;SwapEffectUpgradeEnable=1;", false, null)
                }));

            string larpPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).ToLowerInvariant(),
                @"downloads\games\bin\larp.exe");
            if (System.IO.File.Exists(larpPath))
            {
                items.Add(BuildItem(
                    "larp_high_perf_gpu",
                    "Pin larp.exe to " + gpuLabel + " (High Performance GPU)",
                    TweakCategory.GamingGpu,
                    @"Sets DirectX UserGpuPreferences GpuPreference=2 for %USERPROFILE%\Downloads\Games\bin\larp.exe.",
                    hasDualGpu
                        ? "Prevents hybrid Optimus/MUX laptops from routing larp.exe onto integrated graphics instead of " + gpuLabel + "."
                        : "Locks DirectX UserGpuPreferences GpuPreference=2 so Windows always selects the High Performance GPU.",
                    ApplyImpact.Instant, RiskLevel.Safe, false, true, true,
                    new[]
                    {
                        Reg("HKCU", @"Software\Microsoft\DirectX\UserGpuPreferences", larpPath, "String", "GpuPreference=2;", false, null)
                    }));
            }

            items.Add(BuildItem(
                "mmcss_games",
                "Optimize MMCSS Game Scheduling Priority",
                TweakCategory.GamingGpu,
                "Raises Multimedia Class Scheduler game priority (Priority=6, Scheduling=High, SFIO=High) and trims reserved background CPU from 20% to 10%.",
                "Gives real-time rendering threads higher scheduling preference without starving system audio.",
                ApplyImpact.Reboot, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", "DWord", "10", true, "20"),
                    Reg("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority", "DWord", "8", true, "8"),
                    Reg("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority", "DWord", "6", true, "2"),
                    Reg("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category", "String", "High", true, "Medium"),
                    Reg("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "SFIO Priority", "String", "High", true, "Normal")
                }));

            items.Add(BuildItem(
                "hags_enabled",
                "Hardware-Accelerated GPU Scheduling (HAGS)",
                TweakCategory.GamingGpu,
                hagsBenefit,
                "Keeps GPU hardware scheduling enabled and backed up so you can verify or toggle backward if debugging driver TDRs.",
                ApplyImpact.Reboot, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", "DWord", "2", true, "1")
                }));

            items.Add(BuildItem(
                "global_timer_res",
                "Enable Global Timer Resolution Requests",
                TweakCategory.GamingGpu,
                "Restores global high-resolution timer propagation on Windows 11 24H2+/26200 so frame limiters & engines keep requested sleep precision.",
                "Improves frame-time consistency when games/engines request 0.5-1ms timer intervals.",
                ApplyImpact.Reboot, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", "DWord", "1", false, null)
                }));

            items.Add(BuildItem(
                "disable_mpo",
                "Disable Multi-Plane Overlay (MPO)",
                TweakCategory.GamingGpu,
                "Sets DWM OverlayTestMode=5 to bypass Windows MPO hardware overlays.",
                "Fixes flickering, black screens, or borderless fullscreen frame pacing glitches on some Intel + NVIDIA Optimus laptops.",
                ApplyImpact.Reboot, RiskLevel.Moderate, true, false, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", "DWord", "5", false, null)
                }));

            // === CPU & POWER (Adapts across Hybrid, Desktop, Intel & AMD CPUs) ===
            items.Add(BuildItem(
                "ac_core_unpark",
                "AC Power: Unpark CPU Cores (100%)",
                TweakCategory.CpuPower,
                "Sets AC Core Parking Min Cores to 100% across detected core classes while leaving battery (DC) parked.",
                "Eliminates core-wakeup microstutters in DX12 games and heavy builds on " + cpuLabel + " (unexposed classes are skipped automatically).",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "0cc5b647-c1df-4637-891a-dec35c318583", 100, 4));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "0cc5b647-c1df-4637-891a-dec35c318584", 100, 0));

            items.Add(BuildItem(
                "ac_epp_zero",
                "AC Power: Energy Performance Preference (EPP) = 0%",
                TweakCategory.CpuPower,
                "Sets AC Energy Performance Preference to 0 (maximum responsiveness) across supported processor classes; battery (DC) stays unchanged.",
                "Makes " + cpuLabel + " ramp clocks instantaneously without waiting on power-saver hysteresis (Intel Thread Director & AMD CPPC2).",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "36687f9e-e3a5-4dbf-b1dc-15eb381c6863", 0, 45));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "36687f9e-e3a5-4dbf-b1dc-15eb381c6864", 0, 45));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "36687f9e-e3a5-4dbf-b1dc-15eb381c6865", 0, 33));

            items.Add(BuildItem(
                "ac_boost_policy_100",
                "AC Power: Processor Boost Policy = 100%",
                TweakCategory.CpuPower,
                "Sets AC Processor Performance Boost Policy up to 100%.",
                "Unlocks full Turbo / Precision Boost headroom on " + cpuLabel + " under bursty game and compile loads.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "45bcc044-d885-43e2-8605-ee0ec6e96b59", 100, 60));

            items.Add(BuildItem(
                "ac_cpu_min_100",
                "AC Power: Minimum CPU State 100%",
                TweakCategory.CpuPower,
                "Sets AC Minimum Processor State to 100% across detected core classes while leaving DC (battery) untouched.",
                "Eliminates downclocking ramp-up latency on " + cpuLabel + " when plugged into AC power.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "893dee8e-2bef-41e0-89c6-b55d0929964c", 100, 5));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "893dee8e-2bef-41e0-89c6-b55d0929964d", 100, 5));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "893dee8e-2bef-41e0-89c6-b55d0929964e", 100, 5));

            items.Add(BuildItem(
                "hybrid_prefer_pcores",
                "AC Power: Prefer Performant Cores for Active Threads",
                TweakCategory.CpuPower,
                "Sets AC Heterogeneous Thread Scheduling & Short-Running Thread Policy from Automatic (5) to Prefer Performant Processors (2).",
                "Steers foreground games onto faster cores on hybrid CPUs (auto-marked N/A on uniform desktop/AMD CPUs without hybrid policy GUIDs).",
                ApplyImpact.Instant, RiskLevel.Moderate, true, false, true, null));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "93b8b6dc-0698-4d1c-9ee4-0644e900c85d", 2, 5));
            items[items.Count - 1].PowerActions.Add(Power("54533251-82be-4824-96c1-47b60b740d00", "bae08b81-2d5e-4688-ad6a-13243356654b", 2, 5));

            items.Add(BuildItem(
                "foreground_priority",
                "Foreground CPU Priority Boost (Win32PrioritySeparation)",
                TweakCategory.CpuPower,
                "Sets Win32PrioritySeparation to 0x26 (38): short variable quanta with high foreground boost.",
                "Makes active games, builds, and interactive UIs respond faster under background load.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", "DWord", "38", true, "2")
                }));

            items.Add(BuildItem(
                "disable_power_throttling",
                "Disable Windows Power Throttling",
                TweakCategory.CpuPower,
                "Prevents Windows from down-throttling background/minimized workers and build servers via PowerThrottlingOff=1.",
                "Stops Windows from putting compiler toolchains, agents, or launchers on throttled clocks while plugged in.",
                ApplyImpact.Reboot, RiskLevel.Moderate, true, false, true,
                new[]
                {
                    Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", "DWord", "1", false, null)
                }));

            items.Add(BuildItem(
                "ac_usb_suspend_off",
                "AC Power: Disable USB Selective Suspend",
                TweakCategory.CpuPower,
                "Prevents Windows from putting USB controllers (DualSense, mouse, DAC) to sleep when plugged in.",
                "Eliminates random controller/mouse micro-disconnects or wake latency.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].PowerActions.Add(Power("2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", 0, 1));

            items.Add(BuildItem(
                "ac_pcie_aspm_off",
                "AC Power: PCIe Link State Power Management Off",
                TweakCategory.CpuPower,
                "Disables PCIe ASPM power saving on AC so " + gpuLabel + " and NVMe SSDs avoid link wake-up latency.",
                "Keeps GPU & NVMe PCIe lanes at full responsiveness on AC power.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].PowerActions.Add(Power("501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5", 0, 2));

            OptimizationItem ultPlan = BuildItem(
                "ultimate_power_plan",
                "Unlock & Activate Ultimate Performance Plan",
                TweakCategory.CpuPower,
                "Attempts to duplicate and activate Windows' hidden Ultimate Performance scheme (or restore Balanced on toggle back).",
                "Note: Modern Standby (S0ix) firmware often locks Balanced; the AC Core Unpark / EPP=0 / Boost tweaks above already give full Ultimate performance inside Balanced.",
                ApplyImpact.Instant, RiskLevel.Moderate, true, false, false, null);
            ultPlan.UltimatePowerAction = new UltimatePowerPlanSpec();
            items.Add(ultPlan);

            // === MEMORY & STORAGE ===
            items.Add(BuildItem(
                "ntfs_last_access",
                "Disable NTFS Last-Access Timestamp Writes",
                TweakCategory.MemoryStorage,
                "Stops NTFS from writing a timestamp update every time a file or directory is merely read.",
                "Cuts unnecessary SSD/NVMe metadata I/O across builds and large game asset directories.",
                ApplyImpact.Reboot, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].FsutilActions.Add(new FsutilBehaviorSpec { BehaviorKey = "disablelastaccess", TargetMode = 1, DefaultMode = 2 });

            items.Add(BuildItem(
                "ntfs_disable_8dot3",
                "Disable NTFS 8.3 Short Filename Creation",
                TweakCategory.MemoryStorage,
                "Stops NTFS from creating legacy MS-DOS 8.3 short aliases for every new file/folder.",
                "Speeds up directory lookups and Cargo/node_modules file creation on modern volumes.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].FsutilActions.Add(new FsutilBehaviorSpec { BehaviorKey = "disable8dot3", TargetMode = 1, DefaultMode = 2 });

            items.Add(BuildItem(
                "disable_sysmain",
                "Disable SysMain (Superfetch) Service",
                TweakCategory.MemoryStorage,
                "Stops and disables SysMain background preloading.",
                "Modern SSD/NVMe systems don't need HDD-era preloading, freeing background RAM (" + ramText + " system).",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec
            {
                ServiceName = "SysMain",
                TargetStartMode = "Disabled",
                DefaultStartMode = "Automatic",
                StopServiceWhenDisabling = true
            });

            items.Add(BuildItem(
                "disable_wsearch",
                "Disable Windows Search Indexer (WSearch)",
                TweakCategory.MemoryStorage,
                "Stops background disk indexing spikes during gaming or heavy builds.",
                "Toggle back anytime if you rely on classic Windows Start file indexing.",
                ApplyImpact.Instant, RiskLevel.Moderate, true, false, true, null));
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec
            {
                ServiceName = "WSearch",
                TargetStartMode = "Disabled",
                DefaultStartMode = "DelayedAuto",
                StopServiceWhenDisabling = true
            });

            items.Add(BuildItem(
                "win32_long_paths",
                "Enable Win32 Long Paths (> 260 chars)",
                TweakCategory.MemoryStorage,
                "Ensures deep Rust/Node/SDK paths never hit MAX_PATH build failures.",
                "Windows 10/11 defaults MAX_PATH to 260 chars unless enabled; tracked here for verification.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", "DWord", "1", true, "0")
                }));

            // === NETWORK & LATENCY ===
            items.Add(BuildItem(
                "qos_no_reserve",
                "Remove 20% QoS Reservable Bandwidth Cap",
                TweakCategory.NetworkLatency,
                "Sets Group Policy Psched NonBestEffortLimit=0 so Windows QoS doesn't reserve 20% bandwidth ceiling.",
                "Ensures full network bandwidth headroom for downloads and online play.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\Psched", "NonBestEffortLimit", "DWord", "0", false, null)
                }));

            items.Add(BuildItem(
                "nic_tcp_nodelay",
                "Disable Nagle's Algorithm on Active NICs (TCPNoDelay)",
                TweakCategory.NetworkLatency,
                "Sets TcpAckFrequency=1 & TCPNoDelay=1 on active physical network adapters (Ethernet / Wi-Fi), skipping virtual adapters.",
                "Sends small TCP packets immediately instead of batching them, lowering online game & SSH ping jitter.",
                ApplyImpact.Reboot, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].NicTcpAction = new NicTcpNoDelaySpec { EnableTcpNoDelay = true };

            items.Add(BuildItem(
                "disable_delivery_opt_p2p",
                "Disable Windows Update P2P (Delivery Optimization)",
                TweakCategory.NetworkLatency,
                "Sets DODownloadMode=0 (HTTP only) so Windows doesn't upload update chunks to other PCs in the background.",
                "Prevents silent upload bandwidth and disk spikes during online play or agent downloads.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\DeliveryOptimization\Config", "DODownloadMode", "DWord", "0", false, null)
                }));

            items.Add(BuildItem(
                "disable_ndu",
                "Disable Network Data Usage Monitor Driver (Ndu)",
                TweakCategory.NetworkLatency,
                "Sets Ndu service Start=4 (Disabled) to turn off background per-app bandwidth telemetry tracking.",
                "Reduces kernel network packet inspection overhead and avoids NDU non-paged pool bloat.",
                ApplyImpact.Reboot, RiskLevel.Moderate, true, false, true,
                new[]
                {
                    Reg("HKLM", @"SYSTEM\CurrentControlSet\Services\Ndu", "Start", "DWord", "4", true, "2")
                }));

            // === UI & BLOAT ===
            items.Add(BuildItem(
                "disable_transparency",
                "Disable Windows Transparency Effects",
                TweakCategory.UiDesktop,
                "Turns off DWM Acrylic/Mica blur transparency across Taskbar, Start, and Settings.",
                "Frees DWM GPU memory & composition cycles on " + gpuLabel + ".",
                ApplyImpact.Instant, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", "DWord", "0", true, "1")
                }));

            items.Add(BuildItem(
                "visual_fx_performance",
                "Set Visual Effects to Performance (Keep ClearType)",
                TweakCategory.UiDesktop,
                "Sets VisualFXSetting=2 (Best Performance) and disables taskbar animations while keeping ClearType smooth fonts.",
                "Eliminates window minimize/maximize animation lag.",
                ApplyImpact.RestartExplorer, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", "DWord", "2", true, "3"),
                    Reg("HKCU", @"Control Panel\Desktop", "FontSmoothing", "String", "2", true, "2"),
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAnimations", "DWord", "0", true, "1")
                }));

            items.Add(BuildItem(
                "snappy_menus",
                "Instant Context & Submenus (MenuShowDelay = 0)",
                TweakCategory.UiDesktop,
                "Removes the 400ms artificial hover delay before classic Win32 menus open.",
                "Makes desktop/Explorer menus feel instant.",
                ApplyImpact.SignOut, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Control Panel\Desktop", "MenuShowDelay", "String", "0", true, "400")
                }));

            items.Add(BuildItem(
                "disable_bg_uwp",
                "Disable Background UWP / Store Apps",
                TweakCategory.UiDesktop,
                "Prevents idle Microsoft Store / UWP apps from waking up and consuming RAM in the background.",
                "Frees background memory headroom on your " + ramText + " RAM PC so active games and apps stay responsive.",
                ApplyImpact.Instant, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", "DWord", "1", false, null)
                }));

            items.Add(BuildItem(
                "disable_edge_bg",
                "Disable Edge Startup Boost & Background Mode",
                TweakCategory.UiDesktop,
                "Stops Microsoft Edge from pre-launching and staying resident in the background.",
                "Edge/WebView2 processes hold ~500+ MB RAM on your machine.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", "DWord", "0", false, null),
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", "DWord", "0", false, null)
                }));

            items.Add(BuildItem(
                "disable_bing_start_search",
                "Disable Bing Web Search in Windows Start Menu",
                TweakCategory.UiDesktop,
                "Sets BingSearchEnabled=0 so Windows Start Menu searches stay fast and local.",
                "Stops Start Menu from querying Bing servers on every keystroke.",
                ApplyImpact.RestartExplorer, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", "DWord", "0", false, null)
                }));

            items.Add(BuildItem(
                "disable_taskbar_widgets_user",
                "Hide Taskbar Copilot Button (User)",
                TweakCategory.UiDesktop,
                "Hides the Copilot button from your Windows 11 Taskbar.",
                "Reduces taskbar clutter; pair with System Policy to disable the Widgets feed.",
                ApplyImpact.RestartExplorer, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", "DWord", "0", false, null)
                }));

            items.Add(BuildItem(
                "disable_windows_ads_tips",
                "Disable Windows Tips, Lockscreen & Start Suggestions",
                TweakCategory.UiDesktop,
                "Turns off ContentDeliveryManager promotional suggestions, tips, and soft-landing prompts.",
                "Reduces background ContentDeliveryManager network/CPU chatter.",
                ApplyImpact.Instant, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", "DWord", "0", true, "0"),
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338393Enabled", "DWord", "0", true, "0"),
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353698Enabled", "DWord", "0", false, null),
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", "DWord", "0", true, "1"),
                    Reg("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", "DWord", "0", true, "1")
                }));

            items.Add(BuildItem(
                "mouse_1to1_raw",
                "Disable Mouse Acceleration (1:1 Raw Pointer)",
                TweakCategory.UiDesktop,
                "Ensures Enhance Pointer Precision is disabled (MouseSpeed=0, Thresholds=0).",
                "Already optimal (0/0/0) on your PC; tracked here for verification.",
                ApplyImpact.SignOut, RiskLevel.Safe, false, true, true,
                new[]
                {
                    Reg("HKCU", @"Control Panel\Mouse", "MouseSpeed", "String", "0", true, "1"),
                    Reg("HKCU", @"Control Panel\Mouse", "MouseThreshold1", "String", "0", true, "6"),
                    Reg("HKCU", @"Control Panel\Mouse", "MouseThreshold2", "String", "0", true, "10")
                }));

            // === PRIVACY & TELEMETRY ===
            items.Add(BuildItem(
                "disable_telemetry_svc",
                "Disable Telemetry Service (DiagTrack) & Policy",
                TweakCategory.PrivacyTelemetry,
                "Stops Connected User Experiences & Telemetry (DiagTrack) and sets AllowTelemetry=0.",
                "Cuts background diagnostic uploads and CPU wakeups across sessions.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", "DWord", "0", false, null)
                }));
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec
            {
                ServiceName = "DiagTrack",
                TargetStartMode = "Disabled",
                DefaultStartMode = "Automatic",
                StopServiceWhenDisabling = true
            });

            items.Add(BuildItem(
                "disable_windows_ai_recall",
                "Disable Windows Recall / AI Data Analysis Policy",
                TweakCategory.PrivacyTelemetry,
                "Sets HKLM WindowsAI DisableAIDataAnalysis=1 so Windows Recall / local screenshot indexing stays off.",
                "Prevents periodic background screen snapshot OCR & indexing overhead while preserving GPU/SSD.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", "DWord", "1", false, null)
                }));

            items.Add(BuildItem(
                "disable_telemetry_tasks",
                "Disable Telemetry & Compatibility Appraiser Tasks",
                TweakCategory.PrivacyTelemetry,
                "Disables Microsoft Compatibility Appraiser, MareBackup, PcaPatchDbTask, SdbinstMergeDbTask, Consolidator, and UsbCeip.",
                "Stops periodic background drive/app telemetry scans (tasks absent on this Windows build are automatically skipped).",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].TaskActions.Add(new ScheduledTaskSpec { FullTaskPath = @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser", DisableTarget = true });
            items[items.Count - 1].TaskActions.Add(new ScheduledTaskSpec { FullTaskPath = @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser Exp", DisableTarget = true });
            items[items.Count - 1].TaskActions.Add(new ScheduledTaskSpec { FullTaskPath = @"\Microsoft\Windows\Application Experience\MareBackup", DisableTarget = true });
            items[items.Count - 1].TaskActions.Add(new ScheduledTaskSpec { FullTaskPath = @"\Microsoft\Windows\Application Experience\PcaPatchDbTask", DisableTarget = true });
            items[items.Count - 1].TaskActions.Add(new ScheduledTaskSpec { FullTaskPath = @"\Microsoft\Windows\Application Experience\SdbinstMergeDbTask", DisableTarget = true });
            items[items.Count - 1].TaskActions.Add(new ScheduledTaskSpec { FullTaskPath = @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator", DisableTarget = true });
            items[items.Count - 1].TaskActions.Add(new ScheduledTaskSpec { FullTaskPath = @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip", DisableTarget = true });

            items.Add(BuildItem(
                "disable_maps_wer",
                "Disable Downloaded Maps (MapsBroker) & Error Reporting (WerSvc)",
                TweakCategory.PrivacyTelemetry,
                "Disables Downloaded Maps Manager (MapsBroker) and Windows Error Reporting service (WerSvc).",
                "Reduces unused background services without affecting games, dev builds, or networking.",
                ApplyImpact.Instant, RiskLevel.Safe, true, true, true, null));
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec { ServiceName = "MapsBroker", TargetStartMode = "Disabled", DefaultStartMode = "Automatic", StopServiceWhenDisabling = true });
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec { ServiceName = "WerSvc", TargetStartMode = "Disabled", DefaultStartMode = "Manual", StopServiceWhenDisabling = true });

            items.Add(BuildItem(
                "disable_copilot_widgets_policy",
                "Disable Copilot, Widgets & Start Web Suggestions (Policy)",
                TweakCategory.PrivacyTelemetry,
                "Sets system-wide policies TurnOffWindowsCopilot=1, AllowNewsAndInterests=0, and DisableSearchBoxSuggestions=1.",
                "Prevents Windows Updates from re-enabling News/Widgets/Copilot webviews or Start web suggestions.",
                ApplyImpact.Reboot, RiskLevel.Safe, true, true, true,
                new[]
                {
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", "DWord", "1", false, null),
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", "DWord", "0", false, null),
                    Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", "DWord", "1", false, null)
                }));

            items.Add(BuildItem(
                "disable_xbox_services",
                "Disable Xbox Live & Accessory Services (Opt-In)",
                TweakCategory.PrivacyTelemetry,
                "Disables Xbox Live Auth Manager, Game Save, Accessory Management, and Networking services.",
                "Saves background services if you don't use Xbox App / Game Pass (standard USB/HID controllers still work normally).",
                ApplyImpact.Instant, RiskLevel.Moderate, true, false, false, null));
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec { ServiceName = "XblAuthManager", TargetStartMode = "Disabled", DefaultStartMode = "Manual", StopServiceWhenDisabling = true });
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec { ServiceName = "XblGameSave", TargetStartMode = "Disabled", DefaultStartMode = "Manual", StopServiceWhenDisabling = true });
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec { ServiceName = "XboxGipSvc", TargetStartMode = "Disabled", DefaultStartMode = "Manual", StopServiceWhenDisabling = true });
            items[items.Count - 1].ServiceActions.Add(new ServiceActionSpec { ServiceName = "XboxNetApiSvc", TargetStartMode = "Disabled", DefaultStartMode = "Manual", StopServiceWhenDisabling = true });

            // === ADVANCED / CAUTION ===
            items.Add(BuildItem(
                "disable_hvci",
                "Disable Memory Integrity (HVCI) — Security Tradeoff",
                TweakCategory.AdvancedCaution,
                "Turns off Hypervisor-Protected Code Integrity (HVCI) memory isolation.",
                "WARNING: Reduces kernel code-integrity security! Often recovers 5-15% CPU/gaming headroom on modern systems (" + cpuLabel + "). Opt-in only; easily toggled back ON.",
                ApplyImpact.Reboot, RiskLevel.Caution, true, false, false,
                new[]
                {
                    Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", "DWord", "0", true, "1")
                }));

            return items;
        }

        private static string ResolvePrimaryGpuLabel(SystemSnapshot snap)
        {
            if (snap == null || string.IsNullOrEmpty(snap.GpuSummary)) return "Dedicated GPU";
            string[] parts = snap.GpuSummary.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.IndexOf("Radeon RX", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.IndexOf("Arc ", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return p;
                }
            }
            return parts[0].Trim();
        }

        private static PowerSettingSpec Power(string sub, string set, int ac, int defAc)
        {
            return new PowerSettingSpec
            {
                SubgroupGuid = sub,
                SettingGuid = set,
                TargetAcValue = ac,
                DefaultAcValue = defAc,
                SetAcOnly = true
            };
        }

        private static OptimizationItem BuildItem(
            string id,
            string title,
            TweakCategory cat,
            string summary,
            string why,
            ApplyImpact impact,
            RiskLevel risk,
            bool requiresAdmin,
            bool recSafe,
            bool recMax,
            RegistryActionSpec[] regActions)
        {
            OptimizationItem item = new OptimizationItem();
            item.Id = id;
            item.Title = title;
            item.Category = cat;
            item.Summary = summary;
            item.WhyItHelps = why;
            item.Impact = impact;
            item.Risk = risk;
            item.RequiresAdmin = requiresAdmin;
            item.IncludeInRecommended = recSafe;
            item.IncludeInMaximum = recMax;
            if (regActions != null) item.RegistryActions.AddRange(regActions);
            return item;
        }

        private static RegistryActionSpec Reg(
            string hive,
            string subKey,
            string valueName,
            string kind,
            string optVal,
            bool defaultExists,
            string defaultVal)
        {
            return new RegistryActionSpec
            {
                Hive = hive,
                SubKey = subKey,
                ValueName = valueName,
                ValueKind = kind,
                OptimizedValue = optVal,
                DefaultExists = defaultExists,
                DefaultValue = defaultVal
            };
        }
    }
}
