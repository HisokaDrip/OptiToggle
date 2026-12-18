using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OptiToggle
{
    public class SystemProbe
    {
        private Dictionary<string, bool> _cachedTaskEnabled;
        private string _cachedPowerQuery;
        private string _cachedActiveSchemeGuid;
        private Dictionary<string, int> _cachedFsutilModes;

        // Unit tests answer commands here instead of running them.
        public static Func<string, string, string> CommandOverride;

        public void InvalidateCaches()
        {
            _cachedTaskEnabled = null;
            _cachedPowerQuery = null;
            _cachedActiveSchemeGuid = null;
            _cachedFsutilModes = null;
        }

        public SystemSnapshot CaptureSnapshot()
        {
            SystemSnapshot snap = new SystemSnapshot();
            snap.IsAdmin = NativeWin32.IsAdministrator();
            snap.TimerResMs = NativeWin32.QueryTimerResolutionMs();
            snap.StandbyRamGB = NativeWin32.QueryStandbyRamGB();

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Caption, BuildNumber, TotalVisibleMemorySize, FreePhysicalMemory, TotalVirtualMemorySize, FreeVirtualMemory FROM Win32_OperatingSystem"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        snap.OsCaption = Convert.ToString(obj["Caption"] ?? "Windows");
                        snap.OsBuild = Convert.ToString(obj["BuildNumber"] ?? "");
                        double totalMemKb = Convert.ToDouble(obj["TotalVisibleMemorySize"] ?? 0);
                        double freeMemKb = Convert.ToDouble(obj["FreePhysicalMemory"] ?? 0);
                        double totalVirtKb = Convert.ToDouble(obj["TotalVirtualMemorySize"] ?? 0);
                        double freeVirtKb = Convert.ToDouble(obj["FreeVirtualMemory"] ?? 0);

                        snap.TotalRamGB = Math.Round(totalMemKb / (1024.0 * 1024.0), 1);
                        snap.FreeRamGB = Math.Round(freeMemKb / (1024.0 * 1024.0), 1);
                        snap.UsedRamGB = Math.Round(snap.TotalRamGB - snap.FreeRamGB, 1);

                        snap.CommitLimitGB = Math.Round(totalVirtKb / (1024.0 * 1024.0), 1);
                        snap.CommitFreeGB = Math.Round(freeVirtKb / (1024.0 * 1024.0), 1);
                        snap.CommitUsedGB = Math.Round(snap.CommitLimitGB - snap.CommitFreeGB, 1);
                        break;
                    }
                }
            }
            catch { }

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        snap.CpuName = Convert.ToString(obj["Name"] ?? "").Trim();
                        snap.Cores = Convert.ToInt32(obj["NumberOfCores"] ?? 0);
                        snap.Threads = Convert.ToInt32(obj["NumberOfLogicalProcessors"] ?? 0);
                        break;
                    }
                }
            }
            catch { }

            try
            {
                List<string> gpus = new List<string>();
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        string g = Convert.ToString(obj["Name"] ?? "").Trim();
                        if (!string.IsNullOrEmpty(g)) gpus.Add(g);
                    }
                }
                snap.GpuSummary = string.Join(" + ", gpus.ToArray());
            }
            catch { }

            try
            {
                List<string> pfs = new List<string>();
                int totalAllocMb = 0;
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, AllocatedBaseSize, CurrentUsage FROM Win32_PageFileUsage"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        string pfName = Convert.ToString(obj["Name"] ?? "");
                        int allocMb = Convert.ToInt32(obj["AllocatedBaseSize"] ?? 0);
                        int usedMb = Convert.ToInt32(obj["CurrentUsage"] ?? 0);
                        totalAllocMb += allocMb;
                        pfs.Add(string.Format("{0} ({1:0.0} GB, {2} MB used)", pfName, allocMb / 1024.0, usedMb));
                    }
                }
                snap.PagefileSummary = pfs.Count > 0 ? string.Join(", ", pfs.ToArray()) : "No active pagefile detected";
                double minSafeCommitGb = Math.Max(24.0, snap.TotalRamGB * 1.25);
                snap.CommitHealthy = (snap.CommitLimitGB >= minSafeCommitGb) && (totalAllocMb > 0);
            }
            catch
            {
                snap.PagefileSummary = "Unknown";
            }

            try
            {
                DriveInfo c = new DriveInfo("C");
                if (c.IsReady) snap.DiskCFreeGB = Math.Round(c.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                DriveInfo d = new DriveInfo("D");
                if (d.IsReady) snap.DiskDFreeGB = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
            }
            catch { }

            try
            {
                string schemeLine = RunCommandCapture("powercfg", "/getactivescheme");
                Match m = Regex.Match(schemeLine, @"([0-9a-fA-F-]{36})\s*\(([^)]+)\)");
                snap.ActivePowerPlan = m.Success ? m.Groups[2].Value.Trim() : "Unknown";
            }
            catch { snap.ActivePowerPlan = "Unknown"; }

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard", "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        int[] running = obj["SecurityServicesRunning"] as int[];
                        if (running != null)
                        {
                            for (int i = 0; i < running.Length; i++)
                            {
                                if (running[i] == 2) snap.HvciRunning = true;
                            }
                        }
                        break;
                    }
                }
            }
            catch { }

            return snap;
        }

        public OptimizationProbeResult ProbeItem(OptimizationItem item, BaselineStore store)
        {
            OptimizationProbeResult res = new OptimizationProbeResult();
            res.Id = item.Id;

            OptimizationBaseline saved = null;
            if (store != null && store.Baselines != null && store.Baselines.ContainsKey(item.Id))
            {
                saved = store.Baselines[item.Id];
                res.HasSavedBaseline = true;
            }

            int totalChecks = 0;
            int matchedOptimized = 0;
            int overriddenByMode = 0;
            List<string> liveParts = new List<string>();

            try
            {
                // 1. Registry checks
                for (int i = 0; i < item.RegistryActions.Count; i++)
                {
                    RegistryActionSpec spec = item.RegistryActions[i];
                    totalChecks++;
                    bool existed;
                    string actualVal = ReadRegistryValueAsString(spec.Hive, spec.SubKey, spec.ValueName, spec.ValueKind, out existed);
                    bool isOpt = existed && string.Equals(actualVal, spec.OptimizedValue, StringComparison.OrdinalIgnoreCase);
                    if (isOpt) matchedOptimized++;

                    string dispActual = existed ? actualVal : "(unset)";
                    string baselineDesc = "(not yet modified)";
                    if (saved != null)
                    {
                        RegistryBaseline rb = FindRegistryBaseline(saved, spec.UniqueKey());
                        if (rb != null) baselineDesc = rb.Existed ? rb.OriginalValue : "(was unset)";
                    }
                    res.DetailLines.Add(string.Format("[Reg] {0}\\{1}\\{2} | Live: {3} | Optimized: {4} | Baseline: {5}",
                        spec.Hive, spec.SubKey, spec.ValueName, dispActual, spec.OptimizedValue, baselineDesc));
                    liveParts.Add(ShortValName(spec.ValueName) + "=" + dispActual);
                }

                // 2. Service checks
                for (int i = 0; i < item.ServiceActions.Count; i++)
                {
                    ServiceActionSpec spec = item.ServiceActions[i];
                    totalChecks++;
                    string startMode = GetServiceStartMode(spec.ServiceName);
                    string runState = GetServiceRunState(spec.ServiceName);
                    bool isOpt = string.Equals(startMode, spec.TargetStartMode, StringComparison.OrdinalIgnoreCase);
                    if (spec.StopServiceWhenDisabling && string.Equals(spec.TargetStartMode, "Disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        isOpt = isOpt && !string.Equals(runState, "Running", StringComparison.OrdinalIgnoreCase);
                    }
                    if (isOpt) matchedOptimized++;

                    string baselineDesc = "(not yet modified)";
                    if (saved != null)
                    {
                        ServiceBaseline sb = FindServiceBaseline(saved, spec.ServiceName);
                        if (sb != null) baselineDesc = sb.OriginalStartMode + (sb.WasRunning ? " (Running)" : " (Stopped)");
                    }
                    res.DetailLines.Add(string.Format("[Service] {0} | Live: {1} ({2}) | Optimized: {3} | Baseline: {4}",
                        spec.ServiceName, startMode, runState, spec.TargetStartMode, baselineDesc));
                    liveParts.Add(spec.ServiceName + "=" + startMode + "/" + runState);
                }

                // 3. Power settings checks (using /qh so hidden settings like EPP & Core Parking are visible!)
                // Only count GUIDs exposed on this CPU/firmware so non-hybrid, AMD, or desktop CPUs evaluate accurately.
                // A power mode such as Best performance replaces the plan's value for settings it defines: those don't count as optimized.
                Guid powerMode = item.PowerActions.Count > 0 ? PowerMode.InForce(GetActivePowerSchemeGuid()) : PowerMode.Balanced;
                for (int i = 0; i < item.PowerActions.Count; i++)
                {
                    PowerSettingSpec spec = item.PowerActions[i];
                    int ac, dc;
                    if (ReadCurrentPowerSetting(spec.SubgroupGuid, spec.SettingGuid, out ac, out dc))
                    {
                        totalChecks++;
                        bool isOpt = (ac == spec.TargetAcValue) && (spec.SetAcOnly || dc == spec.TargetDcValue);
                        bool overridden = PowerMode.Overrides(powerMode, spec);
                        if (overridden) res.OverridingPowerMode = PowerMode.Name(powerMode);
                        if (isOpt && overridden) overriddenByMode++;
                        else if (isOpt) matchedOptimized++;
                        string baselineDesc = "(not yet modified)";
                        if (saved != null)
                        {
                            PowerBaseline pb = FindPowerBaseline(saved, spec.UniqueKey());
                            if (pb != null) baselineDesc = string.Format("AC={0}, DC={1}", pb.OriginalAcValue, pb.OriginalDcValue);
                        }
                        string modeDesc = overridden ? string.Format("{0} (power mode overrides to {1})", ac, PowerMode.ReadModeValue(powerMode, spec)) : ac.ToString(CultureInfo.InvariantCulture);
                        res.DetailLines.Add(string.Format("[PowerCfg] {0} | Live: AC={1}, DC={2} | Optimized: AC={3} | Baseline: {4}",
                            spec.SettingGuid, modeDesc, dc, spec.TargetAcValue, baselineDesc));
                        if (i < 2) liveParts.Add("AC=" + modeDesc);
                    }
                    else
                    {
                        res.DetailLines.Add(string.Format("[PowerCfg] {0} | Live: (not exposed on this hardware - skipped)", spec.SettingGuid));
                    }
                }
                if (item.PowerActions.Count > 0 && totalChecks == 0) liveParts.Add("N/A on this CPU");
                if (res.OverridingPowerMode != null)
                    res.DetailLines.Insert(0, string.Format("[PowerMode] Windows' \"{0}\" mode overrides this tweak while plugged in. Apply also switches the mode to Balanced; Toggle Back puts it back.", res.OverridingPowerMode));

                // 4. Scheduled task checks (skip tasks absent on this Windows edition)
                for (int i = 0; i < item.TaskActions.Count; i++)
                {
                    ScheduledTaskSpec spec = item.TaskActions[i];
                    bool? enabled = IsScheduledTaskEnabled(spec.FullTaskPath);
                    if (enabled.HasValue)
                    {
                        totalChecks++;
                        bool isOpt = (spec.DisableTarget ? !enabled.Value : enabled.Value);
                        if (isOpt) matchedOptimized++;
                        string baselineDesc = "(not yet modified)";
                        if (saved != null)
                        {
                            TaskBaseline tb = FindTaskBaseline(saved, spec.FullTaskPath);
                            if (tb != null) baselineDesc = tb.WasEnabled ? "Enabled" : "Disabled";
                        }
                        res.DetailLines.Add(string.Format("[Task] {0} | Live: {1} | Optimized: {2} | Baseline: {3}",
                            spec.FullTaskPath, enabled.Value ? "Enabled" : "Disabled", spec.DisableTarget ? "Disabled" : "Enabled", baselineDesc));
                        if (liveParts.Count == 0) liveParts.Add("Tasks=" + (enabled.Value ? "Enabled" : "Disabled"));
                    }
                    else
                    {
                        res.DetailLines.Add(string.Format("[Task] {0} | Live: NotFound on this Windows build (skipped)", spec.FullTaskPath));
                    }
                }

                // 5. Fsutil checks
                for (int i = 0; i < item.FsutilActions.Count; i++)
                {
                    FsutilBehaviorSpec spec = item.FsutilActions[i];
                    totalChecks++;
                    int mode = ReadFsutilBehavior(spec.BehaviorKey);
                    bool isOpt = (mode == spec.TargetMode);
                    if (isOpt) matchedOptimized++;
                    string baselineDesc = "(not yet modified)";
                    if (saved != null)
                    {
                        FsutilBaseline fb = FindFsutilBaseline(saved, spec.BehaviorKey);
                        if (fb != null) baselineDesc = fb.OriginalMode.ToString(CultureInfo.InvariantCulture);
                    }
                    res.DetailLines.Add(string.Format("[Fsutil] {0} | Live: {1} | Optimized: {2} | Baseline: {3}",
                        spec.BehaviorKey, mode, spec.TargetMode, baselineDesc));
                    liveParts.Add(spec.BehaviorKey + "=" + mode);
                }

                // 6. Ultimate Performance Power Plan check
                if (item.UltimatePowerAction != null)
                {
                    totalChecks++;
                    string activeGuid = GetActivePowerSchemeGuid();
                    bool isOpt = IsUltimateSchemeActive(activeGuid);
                    if (isOpt) matchedOptimized++;
                    string baselineDesc = (saved != null && saved.PowerPlanItem != null)
                        ? saved.PowerPlanItem.OriginalActiveSchemeGuid
                        : "(not yet modified)";
                    res.DetailLines.Add(string.Format("[PowerPlan] Active GUID: {0} | UltimateActive: {1} | Baseline: {2}",
                        activeGuid ?? "Unknown", isOpt, baselineDesc));
                    liveParts.Add("Plan=" + (isOpt ? "Ultimate" : "Balanced/Other"));
                }

                // 7. Dynamic NIC TCPNoDelay check
                if (item.NicTcpAction != null)
                {
                    List<string> nicGuids = GetPhysicalActiveNicGuids();
                    if (nicGuids.Count == 0)
                    {
                        res.DetailLines.Add("[NIC] No active physical adapters found.");
                        liveParts.Add("NICs=none");
                    }
                    for (int i = 0; i < nicGuids.Count; i++)
                    {
                        string sub = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + nicGuids[i];
                        bool exAck, exNd;
                        string ack = ReadRegistryValueAsString("HKLM", sub, "TcpAckFrequency", "DWord", out exAck);
                        string nd = ReadRegistryValueAsString("HKLM", sub, "TCPNoDelay", "DWord", out exNd);
                        totalChecks += 2;
                        if (exAck && ack == "1") matchedOptimized++;
                        if (exNd && nd == "1") matchedOptimized++;
                        res.DetailLines.Add(string.Format("[NIC] {0} | TcpAckFrequency={1}, TCPNoDelay={2}",
                            nicGuids[i], exAck ? ack : "(unset)", exNd ? nd : "(unset)"));
                        if (i == 0) liveParts.Add("TCPNoDelay=" + (exNd ? nd : "(unset)"));
                    }
                }

                if (totalChecks == 0) res.Status = OptimizationStatus.NotApplicable;
                else if (matchedOptimized == totalChecks) res.Status = OptimizationStatus.Optimized;
                else if (matchedOptimized > 0 || overriddenByMode > 0) res.Status = OptimizationStatus.Partial;
                else res.Status = OptimizationStatus.Default;

                res.LiveSummary = string.Join(", ", liveParts.ToArray());
                res.BaselineSummary = res.HasSavedBaseline
                    ? "Exact pre-change baseline saved (" + saved.CapturedAtUtc + ")"
                    : "No changes applied by OptiToggle yet";
            }
            catch (Exception ex)
            {
                res.Status = OptimizationStatus.Error;
                res.ErrorMessage = ex.Message;
            }

            return res;
        }

        public static List<string> GetPhysicalActiveNicGuids()
        {
            List<string> result = new List<string>();
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string desc = (nic.Description + " " + nic.Name).ToLowerInvariant();
                    if (desc.Contains("virtualbox") || desc.Contains("hyper-v") || desc.Contains("vethernet") || desc.Contains("vmware"))
                        continue;
                    if (!string.IsNullOrEmpty(nic.Id))
                    {
                        result.Add(nic.Id);
                    }
                }
            }
            catch { }
            return result;
        }

        public static string ReadRegistryValueAsString(string hive, string subKey, string valueName, string valueKind, out bool existed)
        {
            existed = false;
            RegistryKey rootKey = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase)
                ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                : RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);

            using (rootKey)
            using (RegistryKey key = rootKey.OpenSubKey(subKey, false))
            {
                if (key == null) return null;
                object raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null) return null;
                existed = true;

                if (string.Equals(valueKind, "Binary", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] bytes = raw as byte[];
                    return bytes != null ? Convert.ToBase64String(bytes) : "";
                }
                return Convert.ToString(raw, CultureInfo.InvariantCulture);
            }
        }

        public static string GetServiceStartMode(string serviceName)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName, false))
                {
                    if (key == null) return "NotFound";
                    object startObj = key.GetValue("Start");
                    if (startObj == null) return "Unknown";
                    int start = Convert.ToInt32(startObj, CultureInfo.InvariantCulture);
                    object delayedObj = key.GetValue("DelayedAutostart");
                    int delayed = delayedObj != null ? Convert.ToInt32(delayedObj, CultureInfo.InvariantCulture) : 0;

                    if (start == 2) return delayed == 1 ? "DelayedAuto" : "Automatic";
                    if (start == 3) return "Manual";
                    if (start == 4) return "Disabled";
                    return "Code-" + start;
                }
            }
            catch { return "Unknown"; }
        }

        public static string GetServiceRunState(string serviceName)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    return sc.Status.ToString();
                }
            }
            catch { return "Unknown"; }
        }

        public bool ReadCurrentPowerSetting(string subgroupGuid, string settingGuid, out int acVal, out int dcVal)
        {
            acVal = -1;
            dcVal = -1;
            if (_cachedPowerQuery == null)
            {
                // /qh reveals hidden CPU settings (Core Parking, EPP, Boost Policy, Heterogeneous Policy)
                _cachedPowerQuery = RunCommandCapture("powercfg", "/qh SCHEME_CURRENT");
            }
            if (string.IsNullOrEmpty(_cachedPowerQuery)) return false;

            int idx = _cachedPowerQuery.IndexOf(settingGuid, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            string slice = _cachedPowerQuery.Substring(idx, Math.Min(900, _cachedPowerQuery.Length - idx));

            Match mAc = Regex.Match(slice, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
            Match mDc = Regex.Match(slice, @"Current DC Power Setting Index:\s*0x([0-9a-fA-F]+)");
            if (mAc.Success) acVal = Convert.ToInt32(mAc.Groups[1].Value, 16);
            if (mDc.Success) dcVal = Convert.ToInt32(mDc.Groups[1].Value, 16);
            return mAc.Success;
        }

        public string GetActivePowerSchemeGuid()
        {
            if (_cachedActiveSchemeGuid == null)
            {
                string outp = RunCommandCapture("powercfg", "/getactivescheme");
                Match m = Regex.Match(outp, @"([0-9a-fA-F-]{36})");
                _cachedActiveSchemeGuid = m.Success ? m.Groups[1].Value : "";
            }
            return _cachedActiveSchemeGuid;
        }

        public bool IsUltimateSchemeActive(string activeGuid)
        {
            if (string.IsNullOrEmpty(activeGuid)) return false;
            string listOut = RunCommandCapture("powercfg", "/list");
            string[] lines = listOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].IndexOf(activeGuid, StringComparison.OrdinalIgnoreCase) >= 0 &&
                    lines[i].IndexOf("Ultimate Performance", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        public bool? IsScheduledTaskEnabled(string fullTaskPath)
        {
            if (_cachedTaskEnabled == null)
            {
                _cachedTaskEnabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                string csv = RunCommandCapture("schtasks", "/query /fo CSV /nh");
                string[] lines = csv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (!line.StartsWith("\"")) continue;
                    string[] cols = SplitCsvLine(line);
                    if (cols.Length >= 3)
                    {
                        string path = cols[0];
                        string status = cols[2];
                        _cachedTaskEnabled[path] = !string.Equals(status, "Disabled", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            return _cachedTaskEnabled.ContainsKey(fullTaskPath) ? (bool?)_cachedTaskEnabled[fullTaskPath] : null;
        }

        /// <summary>False when schtasks gave no list at all, so "not found" can't be trusted.</summary>
        public bool CanReadScheduledTasks()
        {
            IsScheduledTaskEnabled("");
            return _cachedTaskEnabled.Count > 0;
        }

        public int ReadFsutilBehavior(string behaviorKey)
        {
            if (_cachedFsutilModes == null)
            {
                _cachedFsutilModes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }
            if (!_cachedFsutilModes.ContainsKey(behaviorKey))
            {
                string outp = RunCommandCapture("fsutil", "behavior query " + behaviorKey);
                Match m = Regex.Match(outp, @"(?:DisableLastAccess\s*=\s*|The registry state is:\s*)(\d+)");
                _cachedFsutilModes[behaviorKey] = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
            }
            return _cachedFsutilModes[behaviorKey];
        }

        public List<StartupAppItem> EnumerateStartupApps()
        {
            List<StartupAppItem> list = new List<StartupAppItem>();
            CollectStartupFromHive(list, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", false);
            CollectStartupFromHive(list, "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true);
            CollectStartupFromHive(list, "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32", true);
            return list;
        }

        private static void CollectStartupFromHive(List<StartupAppItem> list, string hive, string runSubKey, string approvedSubKey, bool requiresAdmin)
        {
            try
            {
                RegistryKey root = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase)
                    ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    : RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);

                using (root)
                using (RegistryKey runKey = root.OpenSubKey(runSubKey, false))
                {
                    if (runKey == null) return;
                    RegistryKey appKey = root.OpenSubKey(approvedSubKey, false);
                    try
                    {
                        string[] names = runKey.GetValueNames();
                        for (int i = 0; i < names.Length; i++)
                        {
                            string name = names[i];
                            if (string.IsNullOrEmpty(name)) continue;
                            string cmd = Convert.ToString(runKey.GetValue(name) ?? "");
                            bool enabled = true;
                            if (appKey != null)
                            {
                                byte[] raw = appKey.GetValue(name) as byte[];
                                enabled = IsStartupApprovedEnabled(raw);
                            }
                            list.Add(new StartupAppItem
                            {
                                Name = name,
                                Hive = hive,
                                RunSubKey = runSubKey,
                                ApprovedSubKey = approvedSubKey,
                                Command = cmd,
                                IsEnabled = enabled,
                                RequiresAdmin = requiresAdmin
                            });
                        }
                    }
                    finally
                    {
                        if (appKey != null) appKey.Dispose();
                    }
                }
            }
            catch { }
        }

        public static bool IsStartupApprovedEnabled(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return true;
            return (raw[0] % 2) == 0;
        }

        public static byte[] BuildStartupApprovedBytes(bool enabled)
        {
            byte[] data = new byte[12];
            data[0] = (byte)(enabled ? 0x02 : 0x03);
            if (!enabled)
            {
                long ft = DateTime.UtcNow.ToFileTimeUtc();
                Array.Copy(BitConverter.GetBytes(ft), 0, data, 4, 8);
            }
            return data;
        }

        public List<ProcessMemItem> GetTopMemoryProcesses(int maxGroups, HashSet<int> frozenPids)
        {
            Dictionary<string, List<Process>> grouped = new Dictionary<string, List<Process>>(StringComparer.OrdinalIgnoreCase);
            Process[] all = Process.GetProcesses();
            for (int i = 0; i < all.Length; i++)
            {
                try
                {
                    if (!grouped.ContainsKey(all[i].ProcessName))
                        grouped[all[i].ProcessName] = new List<Process>();
                    grouped[all[i].ProcessName].Add(all[i]);
                }
                catch { }
            }

            List<ProcessMemItem> items = new List<ProcessMemItem>();
            HashSet<string> protectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "System", "Idle", "Registry", "Memory Compression", "smss", "csrss", "wininit",
                "services", "lsass", "svchost", "dwm", "explorer", "MsMpEng", "NisSrv",
                "SecurityHealthService", "fontdrvhost", "sihost", "ctfmon", "OptiToggle",
                "Antigravity", "language_server", "TextInputHost", "ShellExperienceHost", "StartMenuExperienceHost"
            };

            foreach (KeyValuePair<string, List<Process>> kv in grouped)
            {
                long sumBytes = 0;
                List<int> pids = new List<int>();
                bool anyFrozen = false;
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    try
                    {
                        sumBytes += kv.Value[i].WorkingSet64;
                        int pid = kv.Value[i].Id;
                        pids.Add(pid);
                        if (frozenPids != null && frozenPids.Contains(pid)) anyFrozen = true;
                    }
                    catch { }
                    finally
                    {
                        try { kv.Value[i].Dispose(); } catch { }
                    }
                }
                items.Add(new ProcessMemItem
                {
                    Name = kv.Key,
                    ProcessCount = pids.Count,
                    WorkingSetMB = Math.Round(sumBytes / (1024.0 * 1024.0), 1),
                    Pids = pids.ToArray(),
                    IsProtectedSystem = protectedSet.Contains(kv.Key),
                    IsFrozen = anyFrozen
                });
            }

            items.Sort(delegate(ProcessMemItem a, ProcessMemItem b)
            {
                return b.WorkingSetMB.CompareTo(a.WorkingSetMB);
            });

            if (items.Count > maxGroups) items.RemoveRange(maxGroups, items.Count - maxGroups);
            return items;
        }

        public List<JunkTargetItem> ScanJunkTargets()
        {
            List<JunkTargetItem> targets = new List<JunkTargetItem>();
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            AddJunkTarget(targets, "user_temp", "User Temp Folder (%TEMP%)", Path.GetTempPath(), false,
                "Safe temporary installer & build scratch files.");
            AddJunkTarget(targets, "win_temp", "Windows Temp (C:\\Windows\\Temp)", Path.Combine(winDir, "Temp"), true,
                "System temporary files (requires Admin for full cleanup).");
            AddJunkTarget(targets, "wu_download", "Windows Update Download Cache", Path.Combine(winDir, @"SoftwareDistribution\Download"), true,
                "Old downloaded Windows Update installer payloads (auto-recreated if needed).");
            AddJunkTarget(targets, "nv_dxcache", "NVIDIA DirectX Shader Cache (DXCache)", Path.Combine(localApp, @"NVIDIA\DXCache"), false,
                "Cached DX12/DXR shaders (clearing triggers a one-time game/app shader recompile).");
            AddJunkTarget(targets, "crash_dumps", "Windows Local CrashDumps", Path.Combine(localApp, "CrashDumps"), false,
                "Application crash `.dmp` files that can consume gigabytes.");
            return targets;
        }

        private static void AddJunkTarget(List<JunkTargetItem> list, string id, string name, string path, bool requiresAdmin, string desc)
        {
            long bytes = 0;
            int count = 0;
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
            {
                ScanDirStats(path, ref bytes, ref count);
            }
            list.Add(new JunkTargetItem
            {
                Id = id,
                Name = name,
                Path = path,
                SizeMB = Math.Round(bytes / (1024.0 * 1024.0), 1),
                FileCount = count,
                RequiresAdmin = requiresAdmin,
                Description = desc
            });
        }

        private static void ScanDirStats(string dir, ref long bytes, ref int count)
        {
            try
            {
                string[] files = Directory.GetFiles(dir);
                for (int i = 0; i < files.Length; i++)
                {
                    try { bytes += new FileInfo(files[i]).Length; count++; } catch { }
                }
                string[] subDirs = Directory.GetDirectories(dir);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    ScanDirStats(subDirs[i], ref bytes, ref count);
                }
            }
            catch { }
        }

        public static string RunCommandCapture(string fileName, string args)
        {
            if (CommandOverride != null) return CommandOverride(fileName, args);
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = fileName;
                psi.Arguments = args;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(8000);
                    return string.IsNullOrEmpty(stdout) ? stderr : stdout;
                }
            }
            catch { return ""; }
        }

        private static string ShortValName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            if (name.Length > 32 && name.Contains("\\")) return Path.GetFileName(name);
            return name;
        }

        private static string[] SplitCsvLine(string line)
        {
            List<string> cols = new List<string>();
            bool inQuotes = false;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') inQuotes = !inQuotes;
                else if (c == ',' && !inQuotes) { cols.Add(sb.ToString()); sb.Length = 0; }
                else sb.Append(c);
            }
            cols.Add(sb.ToString());
            return cols.ToArray();
        }

        private static RegistryBaseline FindRegistryBaseline(OptimizationBaseline b, string uniqueKey)
        {
            for (int i = 0; i < b.RegistryItems.Count; i++)
                if (string.Equals(b.RegistryItems[i].Key, uniqueKey, StringComparison.OrdinalIgnoreCase)) return b.RegistryItems[i];
            return null;
        }

        private static ServiceBaseline FindServiceBaseline(OptimizationBaseline b, string serviceName)
        {
            for (int i = 0; i < b.ServiceItems.Count; i++)
                if (string.Equals(b.ServiceItems[i].ServiceName, serviceName, StringComparison.OrdinalIgnoreCase)) return b.ServiceItems[i];
            return null;
        }

        private static PowerBaseline FindPowerBaseline(OptimizationBaseline b, string uniqueKey)
        {
            for (int i = 0; i < b.PowerItems.Count; i++)
                if (string.Equals(b.PowerItems[i].Key, uniqueKey, StringComparison.OrdinalIgnoreCase)) return b.PowerItems[i];
            return null;
        }

        private static TaskBaseline FindTaskBaseline(OptimizationBaseline b, string path)
        {
            for (int i = 0; i < b.TaskItems.Count; i++)
                if (string.Equals(b.TaskItems[i].FullTaskPath, path, StringComparison.OrdinalIgnoreCase)) return b.TaskItems[i];
            return null;
        }

        private static FsutilBaseline FindFsutilBaseline(OptimizationBaseline b, string behaviorKey)
        {
            for (int i = 0; i < b.FsutilItems.Count; i++)
                if (string.Equals(b.FsutilItems[i].BehaviorKey, behaviorKey, StringComparison.OrdinalIgnoreCase)) return b.FsutilItems[i];
            return null;
        }
    }
}
