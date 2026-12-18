using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OptiToggle
{
    public class ActionOutcome
    {
        public bool Success { get; set; }
        public string Message { get; set; }
    }

    public class OptimizationEngine
    {
        private readonly BaselineService _baselineService;
        private readonly SystemProbe _probe;

        public OptimizationEngine(BaselineService baselineService, SystemProbe probe)
        {
            _baselineService = baselineService;
            _probe = probe;
        }

        public ActionOutcome Apply(OptimizationItem item)
        {
            if (item == null) return Fail("Null optimization item.");
            if (item.RequiresAdmin && !NativeWin32.IsAdministrator())
            {
                return Fail("Administrator privileges required. Click 'Relaunch as Admin' at the top.");
            }

            if (item.TaskActions.Count > 0) _probe.InvalidateCaches(); // decide on the tasks' state now, not at the last scan

            // A power mode such as Best performance can cancel what this tweak writes, so it has to move out of the way too.
            Guid modeInTheWay = FindPowerModeInTheWay(item);
            if (modeInTheWay != PowerMode.Balanced && PowerMode.OnBattery())
            {
                return Fail("Plug in the charger first. Windows' \"" + PowerMode.Name(modeInTheWay) + "\" mode overrides this tweak, and it can only be changed while plugged in.");
            }

            BaselineStore store = _baselineService.LoadStore();
            bool capturedNewBaseline = false;
            if (!store.Baselines.ContainsKey(item.Id))
            {
                OptimizationBaseline captured = CaptureBaseline(item);
                store.Baselines[item.Id] = captured;
                _baselineService.SaveStore(store);
                capturedNewBaseline = true;
            }

            bool touchedHkcu = false;
            bool anyChangeWritten = false;
            try
            {
                for (int i = 0; i < item.RegistryActions.Count; i++)
                {
                    RegistryActionSpec spec = item.RegistryActions[i];
                    if (string.Equals(spec.Hive, "HKCU", StringComparison.OrdinalIgnoreCase)) touchedHkcu = true;
                    WriteRegistryValue(spec.Hive, spec.SubKey, spec.ValueName, spec.ValueKind, spec.OptimizedValue);
                    anyChangeWritten = true;
                }

                for (int i = 0; i < item.ServiceActions.Count; i++)
                {
                    ServiceActionSpec spec = item.ServiceActions[i];
                    ConfigureServiceStartMode(spec.ServiceName, spec.TargetStartMode);
                    anyChangeWritten = true;
                    if (spec.StopServiceWhenDisabling && string.Equals(spec.TargetStartMode, "Disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        StopServiceSafe(spec.ServiceName);
                    }
                }

                if (item.PowerActions.Count > 0)
                {
                    bool anyPowerWritten = false;
                    for (int i = 0; i < item.PowerActions.Count; i++)
                    {
                        PowerSettingSpec spec = item.PowerActions[i];
                        int curAc, curDc;
                        if (!_probe.ReadCurrentPowerSetting(spec.SubgroupGuid, spec.SettingGuid, out curAc, out curDc))
                            continue;
                        RunChecked("powercfg", string.Format("/SETACVALUEINDEX SCHEME_CURRENT {0} {1} {2}",
                            spec.SubgroupGuid, spec.SettingGuid, spec.TargetAcValue));
                        anyPowerWritten = true;
                        anyChangeWritten = true;
                        if (!spec.SetAcOnly)
                        {
                            RunChecked("powercfg", string.Format("/SETDCVALUEINDEX SCHEME_CURRENT {0} {1} {2}",
                                spec.SubgroupGuid, spec.SettingGuid, spec.TargetDcValue));
                        }
                    }
                    if (anyPowerWritten) RunChecked("powercfg", "/SETACTIVE SCHEME_CURRENT");
                    if (modeInTheWay != PowerMode.Balanced)
                    {
                        OptimizationBaseline owner = store.Baselines[item.Id];
                        if (string.IsNullOrEmpty(owner.OriginalPowerModeGuid))
                        {
                            owner.OriginalPowerModeGuid = modeInTheWay.ToString();
                            _baselineService.SaveStore(store);
                        }
                        PowerMode.Write(PowerMode.Balanced);
                    }
                }

                for (int i = 0; i < item.TaskActions.Count; i++)
                {
                    ScheduledTaskSpec spec = item.TaskActions[i];
                    if (SetTaskEnabled(spec.FullTaskPath, !spec.DisableTarget)) anyChangeWritten = true;
                }

                for (int i = 0; i < item.FsutilActions.Count; i++)
                {
                    FsutilBehaviorSpec spec = item.FsutilActions[i];
                    RunChecked("fsutil", string.Format("behavior set {0} {1}", spec.BehaviorKey, spec.TargetMode));
                    anyChangeWritten = true;
                }

                if (item.NicTcpAction != null)
                {
                    List<string> nicGuids = SystemProbe.GetPhysicalActiveNicGuids();
                    if (nicGuids.Count == 0) throw new InvalidOperationException("No active physical network adapters detected.");
                    for (int i = 0; i < nicGuids.Count; i++)
                    {
                        string sub = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + nicGuids[i];
                        WriteRegistryValue("HKLM", sub, "TcpAckFrequency", "DWord", "1");
                        WriteRegistryValue("HKLM", sub, "TCPNoDelay", "DWord", "1");
                        anyChangeWritten = true;
                    }
                }

                if (item.UltimatePowerAction != null)
                {
                    ActionOutcome planOutcome = ApplyUltimatePowerPlan(item, store);
                    if (!planOutcome.Success)
                    {
                        if (capturedNewBaseline && !anyChangeWritten)
                        {
                            store.Baselines.Remove(item.Id);
                            _baselineService.SaveStore(store);
                        }
                        return planOutcome;
                    }
                }

                if (touchedHkcu)
                {
                    NativeWin32.BroadcastEnvironmentChange("Policy");
                    NativeWin32.BroadcastEnvironmentChange("intl");
                }

                string modeNote = modeInTheWay == PowerMode.Balanced ? "" :
                    " Windows power mode: " + PowerMode.Name(modeInTheWay) + " -> Balanced, because it overrides this tweak.";
                _probe.InvalidateCaches();
                _baselineService.AppendHistory(new HistoryRecord
                {
                    OptimizationId = item.Id,
                    Title = item.Title,
                    Action = "Applied",
                    Success = true,
                    Details = "Applied optimization with baseline preserved." + modeNote
                });

                return Ok("Applied: " + item.Title + (modeNote.Length > 0 ? "." + modeNote : ""));
            }
            catch (Exception ex)
            {
                if (capturedNewBaseline && !anyChangeWritten)
                {
                    store.Baselines.Remove(item.Id);
                    _baselineService.SaveStore(store);
                }
                _probe.InvalidateCaches();
                _baselineService.AppendHistory(new HistoryRecord
                {
                    OptimizationId = item.Id,
                    Title = item.Title,
                    Action = "Failed",
                    Success = false,
                    Details = ex.Message
                });
                return Fail(ex.Message);
            }
        }

        public ActionOutcome Restore(OptimizationItem item)
        {
            if (item == null) return Fail("Null optimization item.");
            if (item.RequiresAdmin && !NativeWin32.IsAdministrator())
            {
                return Fail("Administrator privileges required to toggle this optimization backward.");
            }

            if (item.TaskActions.Count > 0) _probe.InvalidateCaches();
            BaselineStore store = _baselineService.LoadStore();
            OptimizationBaseline saved = store.Baselines.ContainsKey(item.Id) ? store.Baselines[item.Id] : null;
            bool touchedHkcu = false;

            try
            {
                if (saved != null)
                {
                    RestorePowerMode(item, saved, store); // first: if Windows refuses it, nothing else has changed and Toggle Back can be retried

                    for (int i = 0; i < saved.RegistryItems.Count; i++)
                    {
                        RegistryBaseline rb = saved.RegistryItems[i];
                        if (string.Equals(rb.Hive, "HKCU", StringComparison.OrdinalIgnoreCase)) touchedHkcu = true;
                        if (rb.Existed) WriteRegistryValue(rb.Hive, rb.SubKey, rb.ValueName, rb.ValueKind, rb.OriginalValue);
                        else DeleteRegistryValue(rb.Hive, rb.SubKey, rb.ValueName);
                    }

                    for (int i = 0; i < saved.ServiceItems.Count; i++)
                    {
                        ServiceBaseline sb = saved.ServiceItems[i];
                        if (!string.Equals(sb.OriginalStartMode, "NotFound", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(sb.OriginalStartMode, "Unknown", StringComparison.OrdinalIgnoreCase))
                        {
                            ConfigureServiceStartMode(sb.ServiceName, sb.OriginalStartMode);
                            if (sb.WasRunning) StartServiceSafe(sb.ServiceName);
                        }
                    }

                    if (saved.PowerItems.Count > 0)
                    {
                        for (int i = 0; i < saved.PowerItems.Count; i++)
                        {
                            PowerBaseline pb = saved.PowerItems[i];
                            string scheme = string.IsNullOrEmpty(pb.SchemeGuid) ? "SCHEME_CURRENT" : pb.SchemeGuid;
                            if (pb.OriginalAcValue >= 0)
                                RunChecked("powercfg", string.Format("/SETACVALUEINDEX {0} {1} {2} {3}", scheme, pb.SubgroupGuid, pb.SettingGuid, pb.OriginalAcValue));
                            if (pb.OriginalDcValue >= 0)
                                RunChecked("powercfg", string.Format("/SETDCVALUEINDEX {0} {1} {2} {3}", scheme, pb.SubgroupGuid, pb.SettingGuid, pb.OriginalDcValue));
                        }
                        RunChecked("powercfg", "/SETACTIVE SCHEME_CURRENT");
                    }

                    for (int i = 0; i < saved.TaskItems.Count; i++)
                    {
                        TaskBaseline tb = saved.TaskItems[i];
                        SetTaskEnabled(tb.FullTaskPath, tb.WasEnabled);
                    }

                    for (int i = 0; i < saved.FsutilItems.Count; i++)
                    {
                        FsutilBaseline fb = saved.FsutilItems[i];
                        if (fb.OriginalMode >= 0 && !string.IsNullOrEmpty(fb.BehaviorKey))
                        {
                            RunChecked("fsutil", string.Format("behavior set {0} {1}", fb.BehaviorKey, fb.OriginalMode));
                        }
                    }

                    if (saved.PowerPlanItem != null && !string.IsNullOrEmpty(saved.PowerPlanItem.OriginalActiveSchemeGuid))
                    {
                        RunChecked("powercfg", "/SETACTIVE " + saved.PowerPlanItem.OriginalActiveSchemeGuid);
                        if (!string.IsNullOrEmpty(saved.PowerPlanItem.CreatedUltimateSchemeGuid))
                            SystemProbe.RunCommandCapture("powercfg", "/DELETE " + saved.PowerPlanItem.CreatedUltimateSchemeGuid);
                    }

                    store.Baselines.Remove(item.Id);
                    _baselineService.SaveStore(store);
                }
                else
                {
                    for (int i = 0; i < item.RegistryActions.Count; i++)
                    {
                        RegistryActionSpec spec = item.RegistryActions[i];
                        if (string.Equals(spec.Hive, "HKCU", StringComparison.OrdinalIgnoreCase)) touchedHkcu = true;
                        if (spec.DefaultExists) WriteRegistryValue(spec.Hive, spec.SubKey, spec.ValueName, spec.ValueKind, spec.DefaultValue);
                        else DeleteRegistryValue(spec.Hive, spec.SubKey, spec.ValueName);
                    }

                    for (int i = 0; i < item.ServiceActions.Count; i++)
                    {
                        ServiceActionSpec spec = item.ServiceActions[i];
                        ConfigureServiceStartMode(spec.ServiceName, spec.DefaultStartMode);
                        if (string.Equals(spec.DefaultStartMode, "Automatic", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(spec.DefaultStartMode, "DelayedAuto", StringComparison.OrdinalIgnoreCase))
                        {
                            StartServiceSafe(spec.ServiceName);
                        }
                    }

                    if (item.PowerActions.Count > 0)
                    {
                        for (int i = 0; i < item.PowerActions.Count; i++)
                        {
                            PowerSettingSpec spec = item.PowerActions[i];
                            RunChecked("powercfg", string.Format("/SETACVALUEINDEX SCHEME_CURRENT {0} {1} {2}",
                                spec.SubgroupGuid, spec.SettingGuid, spec.DefaultAcValue));
                        }
                        RunChecked("powercfg", "/SETACTIVE SCHEME_CURRENT");
                    }

                    for (int i = 0; i < item.TaskActions.Count; i++)
                    {
                        SetTaskEnabled(item.TaskActions[i].FullTaskPath, true);
                    }

                    for (int i = 0; i < item.FsutilActions.Count; i++)
                    {
                        FsutilBehaviorSpec spec = item.FsutilActions[i];
                        RunChecked("fsutil", string.Format("behavior set {0} {1}", spec.BehaviorKey, spec.DefaultMode));
                    }

                    if (item.NicTcpAction != null)
                    {
                        List<string> nicGuids = SystemProbe.GetPhysicalActiveNicGuids();
                        for (int i = 0; i < nicGuids.Count; i++)
                        {
                            string sub = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + nicGuids[i];
                            DeleteRegistryValue("HKLM", sub, "TcpAckFrequency");
                            DeleteRegistryValue("HKLM", sub, "TCPNoDelay");
                        }
                    }

                    if (item.UltimatePowerAction != null)
                    {
                        RunChecked("powercfg", "/SETACTIVE " + item.UltimatePowerAction.BalancedGuid);
                    }
                }

                if (touchedHkcu)
                {
                    NativeWin32.BroadcastEnvironmentChange("Policy");
                    NativeWin32.BroadcastEnvironmentChange("intl");
                }

                _probe.InvalidateCaches();
                _baselineService.AppendHistory(new HistoryRecord
                {
                    OptimizationId = item.Id,
                    Title = item.Title,
                    Action = "Restored",
                    Success = true,
                    Details = saved != null ? "Restored exact saved pre-tweak baseline." : "Restored Windows default."
                });

                return Ok("Restored: " + item.Title);
            }
            catch (Exception ex)
            {
                _probe.InvalidateCaches();
                _baselineService.AppendHistory(new HistoryRecord
                {
                    OptimizationId = item.Id,
                    Title = item.Title,
                    Action = "Failed",
                    Success = false,
                    Details = "Restore error: " + ex.Message
                });
                return Fail(ex.Message);
            }
        }

        /// <summary>
        /// Writes only a real change and skips tasks this PC doesn't have. Windows protects some tasks even from administrators,
        /// so toggling back must not fail on one that never changed.
        /// </summary>
        private bool SetTaskEnabled(string fullTaskPath, bool enabled)
        {
            if (!_probe.CanReadScheduledTasks()) throw new InvalidOperationException("Windows didn't return the list of scheduled tasks. Try again.");
            bool? now = _probe.IsScheduledTaskEnabled(fullTaskPath);
            if (!now.HasValue || now.Value == enabled) return false;
            RunChecked("schtasks", string.Format("/Change /TN \"{0}\" {1}", fullTaskPath, enabled ? "/ENABLE" : "/DISABLE"));
            return true;
        }

        /// <summary>The power mode that would cancel this tweak, or Balanced when nothing is in the way.</summary>
        private Guid FindPowerModeInTheWay(OptimizationItem item)
        {
            if (item.PowerActions.Count == 0) return PowerMode.Balanced;
            Guid mode = PowerMode.InForce(_probe.GetActivePowerSchemeGuid());
            return IsOverriddenBy(item, mode) ? mode : PowerMode.Balanced;
        }

        private bool IsOverriddenBy(OptimizationItem item, Guid mode)
        {
            for (int i = 0; i < item.PowerActions.Count; i++)
            {
                PowerSettingSpec spec = item.PowerActions[i];
                int ac, dc;
                if (PowerMode.Overrides(mode, spec) && _probe.ReadCurrentPowerSetting(spec.SubgroupGuid, spec.SettingGuid, out ac, out dc)) return true;
            }
            return false;
        }

        private void RestorePowerMode(OptimizationItem item, OptimizationBaseline saved, BaselineStore store)
        {
            Guid mode;
            if (!Guid.TryParse(saved.OriginalPowerModeGuid, out mode) || mode == PowerMode.Balanced) return;
            if (PowerMode.ReadPluggedIn() != PowerMode.Balanced) return; // changed in Windows since: keep that choice

            // Another applied tweak may still need this mode out of the way. Then its baseline takes over putting it back.
            List<OptimizationItem> catalog = OptimizationCatalog.GetAll();
            for (int i = 0; i < catalog.Count; i++)
            {
                OptimizationItem other = catalog[i];
                if (string.Equals(other.Id, item.Id, StringComparison.OrdinalIgnoreCase) || !store.Baselines.ContainsKey(other.Id)) continue;
                if (!IsOverriddenBy(other, mode) || _probe.ProbeItem(other, null).Status != OptimizationStatus.Optimized) continue;
                store.Baselines[other.Id].OriginalPowerModeGuid = mode.ToString(); // saved together with this tweak's removal
                return;
            }

            if (PowerMode.OnBattery())
                throw new InvalidOperationException("Plug in the charger first. Toggling this back also puts the plugged-in power mode back to \"" + PowerMode.Name(mode) + "\".");
            PowerMode.Write(mode);
        }

        public ActionOutcome SetStartupEnabled(StartupAppItem app, bool enabled)
        {
            if (app == null) return Fail("Null startup item.");
            if (app.RequiresAdmin && !NativeWin32.IsAdministrator())
            {
                return Fail("Administrator privileges required to toggle HKLM startup item '" + app.Name + "'.");
            }
            try
            {
                RegistryKey root = string.Equals(app.Hive, "HKLM", StringComparison.OrdinalIgnoreCase)
                    ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    : RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);

                using (root)
                using (RegistryKey key = root.CreateSubKey(app.ApprovedSubKey))
                {
                    key.SetValue(app.Name, SystemProbe.BuildStartupApprovedBytes(enabled), RegistryValueKind.Binary);
                }

                app.IsEnabled = enabled;
                _baselineService.AppendHistory(new HistoryRecord
                {
                    OptimizationId = "startup:" + app.Name,
                    Title = "Startup: " + app.Name,
                    Action = "StartupToggle",
                    Success = true,
                    Details = enabled ? "Enabled at startup" : "Disabled at startup (via StartupApproved)"
                });
                return Ok((enabled ? "Enabled startup: " : "Disabled startup: ") + app.Name);
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        public ActionOutcome CleanJunkTarget(JunkTargetItem target)
        {
            if (target == null || string.IsNullOrEmpty(target.Path)) return Fail("Invalid target.");
            if (target.RequiresAdmin && !NativeWin32.IsAdministrator())
                return Fail("Admin privileges needed for full cleanup of " + target.Name);
            if (!Directory.Exists(target.Path)) return Ok(target.Name + " does not exist (0 MB).");

            int deleted = 0, skipped = 0;
            long freedBytes = 0;
            CleanDirectoryRecursive(target.Path, false, ref deleted, ref skipped, ref freedBytes);
            double freedMb = Math.Round(freedBytes / (1024.0 * 1024.0), 1);

            _baselineService.AppendHistory(new HistoryRecord
            {
                OptimizationId = "cleanup:" + target.Id,
                Title = target.Name,
                Action = "Cleanup",
                Success = true,
                Details = string.Format("Freed {0:0.0} MB ({1} files deleted, {2} locked/skipped)", freedMb, deleted, skipped)
            });
            return Ok(string.Format("Cleaned {0}: freed {1:0.0} MB ({2} files deleted, {3} in-use skipped)", target.Name, freedMb, deleted, skipped));
        }

        public ActionOutcome CreateSystemRestorePoint(string description)
        {
            if (!NativeWin32.IsAdministrator()) return Fail("Administrator privileges required to create a Windows System Restore Point.");
            try
            {
                string safeDesc = (description ?? "OptiToggle Snapshot").Replace("'", "");
                string cmd = string.Format("-NoProfile -Command \"Enable-ComputerRestore -Drive 'C:\\' -ErrorAction SilentlyContinue; Checkpoint-Computer -Description '{0}' -RestorePointType 'MODIFY_SETTINGS'\"", safeDesc);
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", cmd);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(30000);
                    if (p.ExitCode == 0)
                    {
                        _baselineService.AppendHistory(new HistoryRecord
                        {
                            OptimizationId = "restore_point",
                            Title = "Windows System Restore Point",
                            Action = "Snapshot",
                            Success = true,
                            Details = safeDesc
                        });
                        return Ok("System Restore Point created successfully.");
                    }
                    return Fail(string.IsNullOrEmpty(stderr) ? "Checkpoint-Computer failed." : stderr.Trim());
                }
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        private OptimizationBaseline CaptureBaseline(OptimizationItem item)
        {
            OptimizationBaseline b = new OptimizationBaseline();
            b.OptimizationId = item.Id;
            b.CapturedAtUtc = DateTime.UtcNow.ToString("o");

            for (int i = 0; i < item.RegistryActions.Count; i++)
                CaptureRegistryBaseline(b, item.RegistryActions[i].Hive, item.RegistryActions[i].SubKey, item.RegistryActions[i].ValueName, item.RegistryActions[i].ValueKind);

            if (item.NicTcpAction != null)
            {
                List<string> nicGuids = SystemProbe.GetPhysicalActiveNicGuids();
                for (int i = 0; i < nicGuids.Count; i++)
                {
                    string sub = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + nicGuids[i];
                    CaptureRegistryBaseline(b, "HKLM", sub, "TcpAckFrequency", "DWord");
                    CaptureRegistryBaseline(b, "HKLM", sub, "TCPNoDelay", "DWord");
                }
            }

            for (int i = 0; i < item.ServiceActions.Count; i++)
            {
                ServiceActionSpec spec = item.ServiceActions[i];
                b.ServiceItems.Add(new ServiceBaseline
                {
                    ServiceName = spec.ServiceName,
                    OriginalStartMode = SystemProbe.GetServiceStartMode(spec.ServiceName),
                    WasRunning = string.Equals(SystemProbe.GetServiceRunState(spec.ServiceName), "Running", StringComparison.OrdinalIgnoreCase)
                });
            }

            for (int i = 0; i < item.PowerActions.Count; i++)
            {
                PowerSettingSpec spec = item.PowerActions[i];
                int ac, dc;
                if (!_probe.ReadCurrentPowerSetting(spec.SubgroupGuid, spec.SettingGuid, out ac, out dc))
                    continue;
                b.PowerItems.Add(new PowerBaseline
                {
                    Key = spec.UniqueKey(),
                    SchemeGuid = _probe.GetActivePowerSchemeGuid(),
                    SubgroupGuid = spec.SubgroupGuid,
                    SettingGuid = spec.SettingGuid,
                    OriginalAcValue = ac,
                    OriginalDcValue = dc
                });
            }

            for (int i = 0; i < item.TaskActions.Count; i++)
            {
                ScheduledTaskSpec spec = item.TaskActions[i];
                bool? enabled = _probe.IsScheduledTaskEnabled(spec.FullTaskPath);
                if (!enabled.HasValue) continue;
                b.TaskItems.Add(new TaskBaseline
                {
                    FullTaskPath = spec.FullTaskPath,
                    WasEnabled = enabled.Value
                });
            }

            for (int i = 0; i < item.FsutilActions.Count; i++)
            {
                FsutilBehaviorSpec spec = item.FsutilActions[i];
                b.FsutilItems.Add(new FsutilBaseline
                {
                    BehaviorKey = spec.BehaviorKey,
                    OriginalMode = _probe.ReadFsutilBehavior(spec.BehaviorKey)
                });
            }

            if (item.UltimatePowerAction != null)
            {
                b.PowerPlanItem = new PowerPlanBaseline
                {
                    OriginalActiveSchemeGuid = _probe.GetActivePowerSchemeGuid(),
                    CreatedUltimateSchemeGuid = null
                };
            }

            return b;
        }

        private static void CaptureRegistryBaseline(OptimizationBaseline b, string hive, string subKey, string valueName, string valueKind)
        {
            bool existed;
            string orig = SystemProbe.ReadRegistryValueAsString(hive, subKey, valueName, valueKind, out existed);
            b.RegistryItems.Add(new RegistryBaseline
            {
                Key = hive + "\\" + subKey + "\\" + (valueName ?? "(Default)"),
                Hive = hive,
                SubKey = subKey,
                ValueName = valueName,
                ValueKind = valueKind,
                Existed = existed,
                OriginalValue = orig
            });
        }

        private ActionOutcome ApplyUltimatePowerPlan(OptimizationItem item, BaselineStore store)
        {
            string listOut = SystemProbe.RunCommandCapture("powercfg", "/list");
            string existingUltGuid = null;
            string[] lines = listOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].IndexOf("Ultimate Performance", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Match m = Regex.Match(lines[i], @"([0-9a-fA-F-]{36})");
                    if (m.Success) { existingUltGuid = m.Groups[1].Value; break; }
                }
            }

            if (string.IsNullOrEmpty(existingUltGuid))
            {
                string dupOut = SystemProbe.RunCommandCapture("powercfg", "/duplicatescheme " + item.UltimatePowerAction.UltimateTemplateGuid);
                Match m = Regex.Match(dupOut, @"([0-9a-fA-F-]{36})");
                if (!m.Success)
                    return Fail("Ultimate Performance scheme blocked by Modern Standby (S0ix) firmware on this laptop. Use the AC Core Unpark / EPP=0 / Boost tweaks instead.");
                existingUltGuid = m.Groups[1].Value;
                if (store.Baselines.ContainsKey(item.Id) && store.Baselines[item.Id].PowerPlanItem != null)
                {
                    store.Baselines[item.Id].PowerPlanItem.CreatedUltimateSchemeGuid = existingUltGuid;
                    _baselineService.SaveStore(store);
                }
            }

            RunChecked("powercfg", "/SETACTIVE " + existingUltGuid);
            _probe.InvalidateCaches();
            if (!string.Equals(_probe.GetActivePowerSchemeGuid(), existingUltGuid, StringComparison.OrdinalIgnoreCase))
                return Fail("Modern Standby (S0ix) firmware prevented switching away from Balanced. AC Core Unpark / EPP=0 / Boost tweaks still apply directly to Balanced.");
            return Ok("Activated Ultimate Performance power plan.");
        }

        public static void WriteRegistryValue(string hive, string subKey, string valueName, string valueKind, string rawValue)
        {
            RegistryKey root = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase)
                ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                : RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);

            using (root)
            using (RegistryKey key = root.CreateSubKey(subKey))
            {
                if (string.Equals(valueKind, "DWord", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(valueName, int.Parse(rawValue, CultureInfo.InvariantCulture), RegistryValueKind.DWord);
                else if (string.Equals(valueKind, "QWord", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(valueName, long.Parse(rawValue, CultureInfo.InvariantCulture), RegistryValueKind.QWord);
                else if (string.Equals(valueKind, "Binary", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(valueName, string.IsNullOrEmpty(rawValue) ? new byte[0] : Convert.FromBase64String(rawValue), RegistryValueKind.Binary);
                else
                    key.SetValue(valueName, rawValue ?? "", RegistryValueKind.String);
            }
        }

        public static void DeleteRegistryValue(string hive, string subKey, string valueName)
        {
            RegistryKey root = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase)
                ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                : RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);

            using (root)
            using (RegistryKey key = root.OpenSubKey(subKey, true))
            {
                if (key == null) return;
                if (key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) != null)
                    key.DeleteValue(valueName, false);
            }
        }

        private static void ConfigureServiceStartMode(string serviceName, string mode)
        {
            string scMode = "demand";
            if (string.Equals(mode, "Disabled", StringComparison.OrdinalIgnoreCase)) scMode = "disabled";
            else if (string.Equals(mode, "Automatic", StringComparison.OrdinalIgnoreCase)) scMode = "auto";
            else if (string.Equals(mode, "DelayedAuto", StringComparison.OrdinalIgnoreCase)) scMode = "delayed-auto";
            else if (string.Equals(mode, "Manual", StringComparison.OrdinalIgnoreCase)) scMode = "demand";
            RunChecked("sc.exe", string.Format("config \"{0}\" start= {1}", serviceName, scMode));
        }

        private static void StopServiceSafe(string serviceName)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    }
                }
            }
            catch { }
        }

        private static void StartServiceSafe(string serviceName)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    if (sc.Status == ServiceControllerStatus.Stopped)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
                    }
                }
            }
            catch { }
        }

        private static void RunChecked(string fileName, string args)
        {
            if (SystemProbe.CommandOverride != null)
            {
                SystemProbe.CommandOverride(fileName, args);
                return;
            }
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
                p.WaitForExit(10000);
                if (p.ExitCode != 0)
                {
                    string msg = !string.IsNullOrEmpty(stderr) ? stderr.Trim() : stdout.Trim();
                    throw new InvalidOperationException(string.Format("{0} {1} failed (exit {2}): {3}", fileName, args, p.ExitCode, msg));
                }
            }
        }

        private static void CleanDirectoryRecursive(string dir, bool deleteDirItself, ref int deleted, ref int skipped, ref long freed)
        {
            try
            {
                string[] files = Directory.GetFiles(dir);
                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        FileInfo fi = new FileInfo(files[i]);
                        long len = fi.Length;
                        fi.Attributes = FileAttributes.Normal;
                        fi.Delete();
                        deleted++;
                        freed += len;
                    }
                    catch { skipped++; }
                }
                string[] subDirs = Directory.GetDirectories(dir);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    if (SafeFileHelper.IsProtectedDirectory(subDirs[i])) continue;
                    CleanDirectoryRecursive(subDirs[i], true, ref deleted, ref skipped, ref freed);
                }
                if (deleteDirItself) { try { Directory.Delete(dir, false); } catch { } }
            }
            catch { }
        }

        private static ActionOutcome Ok(string msg) { return new ActionOutcome { Success = true, Message = msg }; }
        private static ActionOutcome Fail(string msg) { return new ActionOutcome { Success = false, Message = msg }; }
    }
}
