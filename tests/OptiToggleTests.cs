using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using Microsoft.Win32;

namespace OptiToggle
{
    public static class OptiToggleTests
    {
        [STAThread]
        public static int Main()
        {
            int passed = 0;
            Run("CatalogIntegrity", TestCatalogIntegrity, ref passed);
            Run("BaselineJsonRoundTrip", TestBaselineJsonRoundTrip, ref passed);
            Run("RegistryApplyAndBackwardRestore", TestRegistryApplyAndBackwardRestore, ref passed);
            Run("StartupApprovedBinaryHelpers", TestStartupApprovedBinaryHelpers, ref passed);
            Run("NonAdminGuard", TestNonAdminGuard, ref passed);
            Run("PowerModeOverrideIsReported", TestPowerModeOverrideIsReported, ref passed);
            Run("PowerModeMovesAsideAndComesBack", TestPowerModeMovesAsideAndComesBack, ref passed);
            Run("PowerModeKeepsOtherTweakWorking", TestPowerModeKeepsOtherTweakWorking, ref passed);
            Run("PowerModeOnBatteryChangesNothing", TestPowerModeOnBatteryChangesNothing, ref passed);
            Run("PowerModeWithOlderBaseline", TestPowerModeWithOlderBaseline, ref passed);
            Run("ProtectedScheduledTask", TestProtectedScheduledTask, ref passed);
            Run("TimerAndMemoryProbes", TestTimerAndMemoryProbes, ref passed);
            Run("FsutilAndNicProbes", TestFsutilAndNicProbes, ref passed);
            Run("DiskSpaceAndSecurityAudit", TestDiskSpaceAndSecurityAudit, ref passed);
            Run("XamlUiShellAndMotion", TestXamlUiShellAndMotion, ref passed);

            Console.WriteLine("All " + passed + " tests passed.");
            return 0;
        }

        private static void Run(string name, Action body, ref int passed)
        {
            body();
            passed++;
            Console.WriteLine("[PASS] " + name);
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException("Assertion failed: " + msg);
        }

        private static void TestCatalogIntegrity()
        {
            List<OptimizationItem> items = OptimizationCatalog.GetAll();
            Assert(items.Count >= 38, "Expected V2 catalog with at least 38 optimizations, got " + items.Count);

            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                OptimizationItem item = items[i];
                Assert(!string.IsNullOrEmpty(item.Id), "Missing ID");
                Assert(ids.Add(item.Id), "Duplicate ID: " + item.Id);
                Assert(!string.IsNullOrEmpty(item.Title), "Missing title: " + item.Id);
                Assert(!string.IsNullOrEmpty(item.Summary), "Missing summary: " + item.Id);
                Assert(!string.IsNullOrEmpty(item.WhyItHelps), "Missing why: " + item.Id);

                int actionCount = item.RegistryActions.Count + item.ServiceActions.Count +
                    item.PowerActions.Count + item.TaskActions.Count +
                    item.FsutilActions.Count +
                    (item.UltimatePowerAction != null ? 1 : 0) +
                    (item.NicTcpAction != null ? 1 : 0);
                Assert(actionCount > 0, "No concrete actions for: " + item.Id);

                for (int r = 0; r < item.RegistryActions.Count; r++)
                {
                    Assert(!string.Equals(item.RegistryActions[r].ValueName, "PagingFiles", StringComparison.OrdinalIgnoreCase),
                        "Must never touch PagingFiles");
                }
            }

            SystemSnapshot fakeAmd = new SystemSnapshot
            {
                CpuName = "AMD Ryzen 7 7800X3D",
                GpuSummary = "AMD Radeon RX 7800 XT",
                TotalRamGB = 32.0
            };
            List<OptimizationItem> amdItems = OptimizationCatalog.GetAll(fakeAmd);
            Assert(amdItems.Count >= 41, "Expected adaptive catalog for other hardware, got " + amdItems.Count);
            for (int i = 0; i < amdItems.Count; i++)
            {
                string blob = amdItems[i].Title + " " + amdItems[i].Summary + " " + amdItems[i].WhyItHelps;
                Assert(blob.IndexOf("4060", StringComparison.OrdinalIgnoreCase) < 0, "Hardcoded RTX 4060 leaked into " + amdItems[i].Id);
                Assert(blob.IndexOf("13700HX", StringComparison.OrdinalIgnoreCase) < 0, "Hardcoded 13700HX leaked into " + amdItems[i].Id);
            }
        }

        private static void TestBaselineJsonRoundTrip()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OptiToggleTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                BaselineService svc = new BaselineService(tempDir);
                BaselineStore store = new BaselineStore();

                OptimizationBaseline ob = new OptimizationBaseline
                {
                    OptimizationId = "test_tweak",
                    CapturedAtUtc = "2026-12-17T00:00:00Z"
                };
                ob.RegistryItems.Add(new RegistryBaseline
                {
                    Key = @"HKCU\Software\Test\ValA",
                    Hive = "HKCU",
                    SubKey = @"Software\Test",
                    ValueName = "ValA",
                    ValueKind = "DWord",
                    Existed = true,
                    OriginalValue = "42"
                });
                ob.RegistryItems.Add(new RegistryBaseline
                {
                    Key = @"HKCU\Software\Test\ValB",
                    Hive = "HKCU",
                    SubKey = @"Software\Test",
                    ValueName = "ValB",
                    ValueKind = "DWord",
                    Existed = false,
                    OriginalValue = null
                });
                ob.FsutilItems.Add(new FsutilBaseline { BehaviorKey = "disable8dot3", OriginalMode = 2 });
                store.Baselines["test_tweak"] = ob;
                svc.SaveStore(store);

                BaselineStore loaded = svc.LoadStore();
                Assert(loaded.Baselines.ContainsKey("test_tweak"), "Baseline key missing after reload");
                OptimizationBaseline lob = loaded.Baselines["test_tweak"];
                Assert(lob.RegistryItems.Count == 2, "Expected 2 registry baseline items");
                Assert(lob.RegistryItems[0].Existed && lob.RegistryItems[0].OriginalValue == "42", "ValA mismatch");
                Assert(!lob.RegistryItems[1].Existed && lob.RegistryItems[1].OriginalValue == null, "ValB mismatch");
                Assert(lob.FsutilItems.Count == 1 && lob.FsutilItems[0].BehaviorKey == "disable8dot3", "Fsutil baseline mismatch");

                svc.AppendHistory(new HistoryRecord
                {
                    OptimizationId = "test_tweak",
                    Title = "Test Tweak",
                    Action = "Applied",
                    Success = true,
                    Details = "ok"
                });
                List<HistoryRecord> hist = svc.LoadHistory(10);
                Assert(hist.Count == 1 && hist[0].OptimizationId == "test_tweak", "History load mismatch");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestRegistryApplyAndBackwardRestore()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OptiToggleRegTest_" + Guid.NewGuid().ToString("N"));
            string subKey = @"Software\OptiToggle_UnitTest_" + Guid.NewGuid().ToString("N");

            try
            {
                OptimizationEngine.WriteRegistryValue("HKCU", subKey, "ExistingVal", "DWord", "42");

                OptimizationItem item = new OptimizationItem
                {
                    Id = "unit_reg_tweak",
                    Title = "Unit Registry Tweak",
                    Category = TweakCategory.UiDesktop,
                    Summary = "test",
                    WhyItHelps = "test",
                    RequiresAdmin = false
                };
                item.RegistryActions.Add(new RegistryActionSpec
                {
                    Hive = "HKCU",
                    SubKey = subKey,
                    ValueName = "ExistingVal",
                    ValueKind = "DWord",
                    OptimizedValue = "1",
                    DefaultExists = true,
                    DefaultValue = "42"
                });
                item.RegistryActions.Add(new RegistryActionSpec
                {
                    Hive = "HKCU",
                    SubKey = subKey,
                    ValueName = "NewVal",
                    ValueKind = "DWord",
                    OptimizedValue = "99",
                    DefaultExists = false,
                    DefaultValue = null
                });

                BaselineService svc = new BaselineService(tempDir);
                SystemProbe probe = new SystemProbe();
                OptimizationEngine engine = new OptimizationEngine(svc, probe);

                Assert(probe.ProbeItem(item, svc.LoadStore()).Status == OptimizationStatus.Default, "Should start as Default");
                Assert(engine.Apply(item).Success, "Apply should succeed");
                OptimizationProbeResult mid = probe.ProbeItem(item, svc.LoadStore());
                Assert(mid.Status == OptimizationStatus.Optimized && mid.HasSavedBaseline, "Should probe Optimized with baseline");

                Assert(engine.Restore(item).Success, "Restore should succeed");
                OptimizationProbeResult after = probe.ProbeItem(item, svc.LoadStore());
                Assert(after.Status == OptimizationStatus.Default && !after.HasSavedBaseline, "Should restore back to Default");

                bool existed;
                Assert(SystemProbe.ReadRegistryValueAsString("HKCU", subKey, "ExistingVal", "DWord", out existed) == "42" && existed, "ExistingVal should revert to 42");
                SystemProbe.ReadRegistryValueAsString("HKCU", subKey, "NewVal", "DWord", out existed);
                Assert(!existed, "NewVal should be deleted on restore");
            }
            finally
            {
                try
                {
                    using (RegistryKey hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                        hkcu.DeleteSubKeyTree(subKey, false);
                }
                catch { }
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestStartupApprovedBinaryHelpers()
        {
            byte[] onBytes = SystemProbe.BuildStartupApprovedBytes(true);
            byte[] offBytes = SystemProbe.BuildStartupApprovedBytes(false);
            Assert(onBytes.Length == 12 && offBytes.Length == 12, "Expected 12-byte StartupApproved arrays");
            Assert(SystemProbe.IsStartupApprovedEnabled(onBytes), "onBytes should decode enabled");
            Assert(!SystemProbe.IsStartupApprovedEnabled(offBytes), "offBytes should decode disabled");
            Assert(SystemProbe.IsStartupApprovedEnabled(null), "null blob defaults to enabled");
        }

        private static void TestNonAdminGuard()
        {
            if (NativeWin32.IsAdministrator()) return;
            string tempDir = Path.Combine(Path.GetTempPath(), "OptiToggleGuard_" + Guid.NewGuid().ToString("N"));
            try
            {
                OptimizationEngine engine = new OptimizationEngine(new BaselineService(tempDir), new SystemProbe());
                ActionOutcome outc = engine.Apply(new OptimizationItem { Id = "admin_only", Title = "Admin Only", RequiresAdmin = true });
                Assert(!outc.Success, "Non-admin should be blocked cleanly from Admin tweaks");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        // ------------------------------------------------------------ Windows power mode against the plan

        /// <summary>A pretend PC for power tests: no powercfg call and no mode change reaches the real one.</summary>
        private sealed class FakePower : IDisposable
        {
            public const string Parking = "0cc5b647-c1df-4637-891a-dec35c31858", Epp = "36687f9e-e3a5-4dbf-b1dc-15eb381c686";
            public static readonly Guid Best = PowerMode.BestPerformance, Efficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");

            public readonly SortedDictionary<string, int> Ac = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public Guid Mode = PowerMode.Balanced;
            public bool Battery;
            public string Plan = "381b4222-f694-41f0-9685-ff5bb260df2e";
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "OptiTogglePower_" + Guid.NewGuid().ToString("N"));
            public readonly BaselineService Baselines;
            public readonly SystemProbe Probe = new SystemProbe();
            public readonly OptimizationEngine Engine;

            private readonly Func<Guid> _read = PowerMode.ReadPluggedIn;
            private readonly Action<Guid> _write = PowerMode.Write;
            private readonly Func<bool> _battery = PowerMode.OnBattery;
            private readonly Func<Guid, PowerSettingSpec, int> _value = PowerMode.ReadModeValue;

            public FakePower(bool tuned)
            {
                Ac[Parking + "3"] = tuned ? 100 : 4;
                Ac[Parking + "4"] = tuned ? 100 : 0;
                Ac[Epp + "3"] = Ac[Epp + "4"] = tuned ? 0 : 45;
                Ac[Epp + "5"] = tuned ? 0 : 33;
                SystemProbe.CommandOverride = Run;
                PowerMode.ReadPluggedIn = delegate { return Mode; };
                PowerMode.Write = delegate(Guid mode)
                {
                    Assert(!Battery, "The mode must not be written on battery");
                    Mode = mode;
                };
                PowerMode.OnBattery = delegate { return Battery; };
                PowerMode.ReadModeValue = ModeValue;
                Baselines = new BaselineService(Dir);
                Engine = new OptimizationEngine(Baselines, Probe);
            }

            /// <summary>Best performance as a real laptop ships it: 4% of the cores, EPP 25, nothing for the third class.</summary>
            private static int ModeValue(Guid mode, PowerSettingSpec spec)
            {
                if (spec.SettingGuid == Parking + "3") return 4;
                if (spec.SettingGuid == Epp + "3" || spec.SettingGuid == Epp + "4") return mode == Best ? 25 : 60;
                return -1;
            }

            private string Run(string file, string args)
            {
                string[] a = args.Split(' ');
                if (file != "powercfg") throw new InvalidOperationException("SAFETY: power test ran " + file + " " + args);
                if (args == "/getactivescheme") return "Power Scheme GUID: " + Plan + "  (Plan)";
                if (args == "/SETACTIVE SCHEME_CURRENT") return "";
                if (args == "/qh SCHEME_CURRENT")
                {
                    string all = "";
                    foreach (KeyValuePair<string, int> kv in Ac)
                        all += "Power Setting GUID: " + kv.Key + "\r\n  Current AC Power Setting Index: 0x" + kv.Value.ToString("x8") + "\r\n  Current DC Power Setting Index: 0x00000007\r\n";
                    return all;
                }
                if (a[0] == "/SETACVALUEINDEX" && Ac.ContainsKey(a[3])) { Ac[a[3]] = int.Parse(a[4]); return ""; }
                if (a[0] == "/SETDCVALUEINDEX" && a[4] == "7") return "";
                throw new InvalidOperationException("SAFETY: unexpected powercfg " + args);
            }

            public OptimizationItem Item(string id)
            {
                OptimizationItem item = OptimizationCatalog.GetAll().Find(delegate(OptimizationItem x) { return x.Id == id; });
                item.RequiresAdmin = false; // only the pretend PC is changed
                return item;
            }

            public OptimizationProbeResult Look(string id)
            {
                Probe.InvalidateCaches();
                return Probe.ProbeItem(Item(id), Baselines.LoadStore());
            }

            public string State()
            {
                string s = "mode=" + Mode;
                foreach (KeyValuePair<string, int> kv in Ac) s += " " + kv.Key.Substring(30) + "=" + kv.Value;
                return s;
            }

            public void Dispose()
            {
                SystemProbe.CommandOverride = null;
                PowerMode.ReadPluggedIn = _read;
                PowerMode.Write = _write;
                PowerMode.OnBattery = _battery;
                PowerMode.ReadModeValue = _value;
                try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch { }
            }
        }

        private static void TestPowerModeOverrideIsReported()
        {
            using (FakePower pc = new FakePower(true))
            {
                string[] ids = { "ac_core_unpark", "ac_epp_zero" };
                foreach (string id in ids)
                {
                    pc.Mode = FakePower.Best;
                    OptimizationProbeResult r = pc.Look(id);
                    Assert(r.Status == OptimizationStatus.Partial, id + " is overridden, so it must not count as optimized: " + r.Status);
                    Assert(r.OverridingPowerMode == "Best performance", id + " should name the mode: " + r.OverridingPowerMode);
                    Assert(r.DetailLines[0].StartsWith("[PowerMode]"), "The inspector should explain it");
                    Assert(r.LiveSummary.Contains("power mode overrides to"), "--status should show it: " + r.LiveSummary);

                    pc.Mode = PowerMode.Balanced;
                    r = pc.Look(id);
                    Assert(r.Status == OptimizationStatus.Optimized && r.OverridingPowerMode == null, id + " works in Balanced mode");

                    pc.Mode = FakePower.Best;
                    pc.Plan = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
                    Assert(pc.Look(id).Status == OptimizationStatus.Optimized, "Modes only count with the Balanced plan");
                    pc.Plan = "381b4222-f694-41f0-9685-ff5bb260df2e";
                }
            }
        }

        private static void TestPowerModeMovesAsideAndComesBack()
        {
            string[][] orders = { new[] { "ac_core_unpark", "ac_epp_zero" }, new[] { "ac_epp_zero", "ac_core_unpark" } };
            foreach (Guid start in new[] { FakePower.Best, FakePower.Efficiency, PowerMode.Balanced })
                foreach (bool tuned in new[] { false, true })
                    foreach (string[] on in orders)
                        foreach (string[] off in orders)
                            using (FakePower pc = new FakePower(tuned))
                            {
                                pc.Mode = start;
                                string what = PowerMode.Name(start) + " tuned=" + tuned + " on=" + on[0] + " off=" + off[0];
                                string before = pc.State();
                                foreach (string id in on)
                                {
                                    ActionOutcome applied = pc.Engine.Apply(pc.Item(id));
                                    Assert(applied.Success, what + ": " + applied.Message);
                                    bool first = id == on[0] && start != PowerMode.Balanced;
                                    Assert(applied.Message.Contains("-> Balanced") == first, what + ": the message should say when the mode changes: " + applied.Message);
                                }
                                foreach (string id in on) Assert(pc.Look(id).Status == OptimizationStatus.Optimized, what + ": " + id + " should work");
                                Assert(pc.Mode == PowerMode.Balanced, what + ": mode moved aside");

                                foreach (string id in off) Assert(pc.Engine.Restore(pc.Item(id)).Success, what + ": restore " + id);
                                Assert(pc.State() == before, what + ": expected " + before + " but got " + pc.State());
                                Assert(pc.Baselines.LoadStore().Baselines.Count == 0, what + ": no baselines left");
                            }
        }

        private static void TestPowerModeKeepsOtherTweakWorking()
        {
            string[] ids = { "ac_core_unpark", "ac_epp_zero" };
            foreach (string undone in ids)
                using (FakePower pc = new FakePower(false))
                {
                    string kept = undone == ids[0] ? ids[1] : ids[0];
                    pc.Mode = FakePower.Best;
                    foreach (string id in ids) Assert(pc.Engine.Apply(pc.Item(id)).Success, "apply " + id);
                    Assert(pc.Engine.Restore(pc.Item(undone)).Success, "restore " + undone);
                    Assert(pc.Look(kept).Status == OptimizationStatus.Optimized, kept + " must keep working after " + undone + " is toggled back");
                    Assert(pc.Engine.Restore(pc.Item(kept)).Success, "restore " + kept);
                    Assert(pc.Mode == FakePower.Best, "The mode comes back with the last one");
                }

            using (FakePower pc = new FakePower(false))
            {
                pc.Mode = FakePower.Best;
                Assert(pc.Engine.Apply(pc.Item(ids[0])).Success, "apply");
                pc.Mode = FakePower.Efficiency; // picked by hand in Windows Settings afterwards
                Assert(pc.Engine.Restore(pc.Item(ids[0])).Success, "restore");
                Assert(pc.Mode == FakePower.Efficiency, "A mode picked by hand since is kept");
            }
        }

        private static void TestPowerModeOnBatteryChangesNothing()
        {
            using (FakePower pc = new FakePower(false))
            {
                OptimizationItem item = pc.Item("ac_core_unpark");
                pc.Mode = FakePower.Best;
                string before = pc.State();
                pc.Battery = true;
                ActionOutcome outcome = pc.Engine.Apply(item);
                Assert(!outcome.Success && outcome.Message.Contains("Plug in the charger"), "Should ask for the charger: " + outcome.Message);
                Assert(pc.State() == before && pc.Baselines.LoadStore().Baselines.Count == 0, "Nothing changed or saved");

                pc.Battery = false;
                Assert(pc.Engine.Apply(item).Success, "Apply works plugged in");
                string during = pc.State();
                pc.Battery = true;
                outcome = pc.Engine.Restore(item);
                Assert(!outcome.Success && outcome.Message.Contains("Plug in the charger"), "Restore should ask too: " + outcome.Message);
                Assert(pc.State() == during && pc.Baselines.LoadStore().Baselines.Count == 1, "A refused restore changes nothing and can be retried");
                pc.Battery = false;
                Assert(pc.Engine.Restore(item).Success && pc.State() == before, "Plugged in, it restores everything");
            }
        }

        private static void TestPowerModeWithOlderBaseline()
        {
            using (FakePower pc = new FakePower(true))
            {
                // Saved by an earlier OptiToggle: no power mode in it, and Best performance has cancelled the tweak since.
                Directory.CreateDirectory(pc.Dir);
                File.WriteAllText(pc.Baselines.BaselinePath, "{\"Version\":1,\"Baselines\":{\"ac_core_unpark\":{\"OptimizationId\":\"ac_core_unpark\",\"CapturedAtUtc\":\"2026-12-17T00:00:00Z\",\"RegistryItems\":[],\"ServiceItems\":[],\"PowerItems\":[" +
                    "{\"Key\":\"k\",\"SchemeGuid\":\"" + pc.Plan + "\",\"SubgroupGuid\":\"54533251-82be-4824-96c1-47b60b740d00\",\"SettingGuid\":\"" + FakePower.Parking + "3\",\"OriginalAcValue\":4,\"OriginalDcValue\":7}," +
                    "{\"Key\":\"k\",\"SchemeGuid\":\"" + pc.Plan + "\",\"SubgroupGuid\":\"54533251-82be-4824-96c1-47b60b740d00\",\"SettingGuid\":\"" + FakePower.Parking + "4\",\"OriginalAcValue\":0,\"OriginalDcValue\":7}]," +
                    "\"TaskItems\":[],\"FsutilItems\":[],\"PowerPlanItem\":null}}}");
                pc.Mode = FakePower.Best;
                Assert(pc.Look("ac_core_unpark").HasSavedBaseline, "The older file still loads");
                Assert(pc.Engine.Apply(pc.Item("ac_core_unpark")).Success, "Applying again fixes it");
                Assert(pc.Look("ac_core_unpark").Status == OptimizationStatus.Optimized, "and it works now");
                Assert(pc.Engine.Restore(pc.Item("ac_core_unpark")).Success, "restore");
                Assert(pc.Mode == FakePower.Best && pc.Ac[FakePower.Parking + "3"] == 4 && pc.Ac[FakePower.Parking + "4"] == 0, "Original values and mode are back: " + pc.State());
            }
        }

        // ------------------------------------------------------------ scheduled tasks Windows protects

        private static void TestProtectedScheduledTask()
        {
            const string exp = @"\Microsoft\Windows\Application Experience\", ceip = @"\Microsoft\Windows\Customer Experience Improvement Program\";
            const string guarded = exp + "SdbinstMergeDbTask";
            SortedDictionary<string, bool> tasks = new SortedDictionary<string, bool>();
            HashSet<string> denied = new HashSet<string> { guarded };
            bool listWorks = true;
            Func<string> state = delegate
            {
                string s = "";
                foreach (KeyValuePair<string, bool> kv in tasks) s += kv.Key + "=" + kv.Value + ";";
                return s;
            };
            string tempDir = Path.Combine(Path.GetTempPath(), "OptiToggleTasks_" + Guid.NewGuid().ToString("N"));
            try
            {
                SystemProbe.CommandOverride = delegate(string file, string args)
                {
                    if (file != "schtasks") throw new InvalidOperationException("SAFETY: task test ran " + file + " " + args);
                    if (args == "/query /fo CSV /nh")
                    {
                        string csv = "";
                        if (listWorks) foreach (KeyValuePair<string, bool> kv in tasks) csv += "\"" + kv.Key + "\",\"N/A\",\"" + (kv.Value ? "Ready" : "Disabled") + "\"\r\n";
                        return csv;
                    }
                    string[] parts = args.Split('"'); // /Change /TN "path" /DISABLE
                    if (parts.Length != 3 || !tasks.ContainsKey(parts[1])) throw new InvalidOperationException("ERROR: The system cannot find the file specified.");
                    if (denied.Contains(parts[1])) throw new InvalidOperationException("ERROR: Access is denied.");
                    tasks[parts[1]] = parts[2].Trim() == "/ENABLE";
                    return "SUCCESS";
                };
                BaselineService svc = new BaselineService(tempDir);
                SystemProbe probe = new SystemProbe();
                OptimizationEngine engine = new OptimizationEngine(svc, probe);
                OptimizationItem item = OptimizationCatalog.GetAll().Find(delegate(OptimizationItem x) { return x.Id == "disable_telemetry_tasks"; });
                item.RequiresAdmin = false; // only the pretend tasks are changed

                // MareBackup was already off and UsbCeip doesn't exist here.
                tasks[exp + "MareBackup"] = false;
                tasks[exp + "PcaPatchDbTask"] = true;
                tasks[guarded] = true;
                tasks[ceip + "Consolidator"] = true;
                string before = state();

                ActionOutcome outcome = engine.Apply(item);
                Assert(outcome.Success, "The protected task must not stop the tweak: " + outcome.Message);
                Assert(probe.ProbeItem(item, svc.LoadStore()).Status == OptimizationStatus.Optimized, "All other tasks are off");
                Assert(tasks[guarded], "The protected task is left alone");
                outcome = engine.Restore(item);
                Assert(outcome.Success && state() == before, "Toggle Back returns each task to how it was: " + outcome.Message + " " + state());

                // Without a saved baseline, the Windows default is on for every task that exists.
                outcome = engine.Restore(item);
                Assert(outcome.Success && tasks[exp + "MareBackup"], "Default restore skips missing and protected tasks: " + outcome.Message);

                // A baseline from an earlier OptiToggle that stopped halfway at the protected task.
                OptimizationBaseline old = new OptimizationBaseline { OptimizationId = item.Id, CapturedAtUtc = "2026-12-17T00:00:00Z" };
                string[] saved = { exp + "MareBackup", exp + "PcaPatchDbTask", guarded, ceip + "Consolidator", exp + "RemovedByAnUpdate" };
                foreach (string path in saved) old.TaskItems.Add(new TaskBaseline { FullTaskPath = path, WasEnabled = true });
                BaselineStore store = svc.LoadStore();
                store.Baselines[item.Id] = old;
                svc.SaveStore(store);
                tasks[exp + "MareBackup"] = tasks[exp + "PcaPatchDbTask"] = tasks[ceip + "Consolidator"] = false;

                listWorks = false;
                outcome = engine.Restore(item);
                Assert(!outcome.Success && svc.LoadStore().Baselines.ContainsKey(item.Id), "Without a task list nothing is claimed as restored, and the baseline stays");
                listWorks = true;
                outcome = engine.Restore(item);
                Assert(outcome.Success, "The stuck baseline can be toggled back now: " + outcome.Message);
                Assert(tasks[exp + "MareBackup"] && tasks[exp + "PcaPatchDbTask"] && tasks[ceip + "Consolidator"], "Every task is on again: " + state());
                Assert(svc.LoadStore().Baselines.Count == 0, "and the baseline is gone");

                // Another task turns out to be protected: it says so, and Toggle Back still works.
                denied.Add(ceip + "Consolidator");
                before = state();
                outcome = engine.Apply(item);
                Assert(!outcome.Success && outcome.Message.Contains("denied"), "A refused task is reported");
                outcome = engine.Restore(item);
                Assert(outcome.Success && state() == before, "The tasks changed before it come back: " + outcome.Message + " " + state());
            }
            finally
            {
                SystemProbe.CommandOverride = null;
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestTimerAndMemoryProbes()
        {
            double ms = NativeWin32.QueryTimerResolutionMs();
            Assert(ms > 0.0 && ms <= 20.0, "Unexpected timer resolution: " + ms);
            double standby = NativeWin32.QueryStandbyRamGB();
            Assert(standby >= 0.0, "Unexpected standby RAM: " + standby);
        }

        private static void TestFsutilAndNicProbes()
        {
            SystemProbe probe = new SystemProbe();
            int lastAccess = probe.ReadFsutilBehavior("disablelastaccess");
            int eightDotThree = probe.ReadFsutilBehavior("disable8dot3");
            Assert(lastAccess >= 0 && eightDotThree >= 0, "fsutil queries should parse valid modes");
            List<string> nics = SystemProbe.GetPhysicalActiveNicGuids();
            Assert(nics != null, "NIC list must not be null");
        }

        private static void TestDiskSpaceAndSecurityAudit()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OptiToggleSpace_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempDir, "sub"));
                File.WriteAllBytes(Path.Combine(tempDir, "sub", "data.bin"), new byte[2 * 1024 * 1024]);
                DiskSpaceScanner scanner = new DiskSpaceScanner();
                scanner.Scan(tempDir, CancellationToken.None);
                Assert(scanner.Root != null && scanner.Root.Files == 1, "Expected 1 scanned file");
                Assert(scanner.Root.Size == 2L * 1024 * 1024, "Expected exact 2 MB total");
                Assert(scanner.Root.Children.Count == 1 && scanner.Root.Children[0].Name == "sub", "Expected sub folder node");
                Assert(DiskSpaceScanner.FormatBytes(2L << 20) == "2 MB", "FormatBytes mismatch");

                List<SecurityCheckItem> sec = SecurityAuditor.RunAudit();
                Assert(sec != null && sec.Count >= 3, "Expected live Windows security audit checks");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestXamlUiShellAndMotion()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OptiToggleUiTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("OptiToggle.MainWindow.xaml"))
                {
                    Assert(s != null, "OptiToggle.MainWindow.xaml resource missing");
                    object parsed = XamlReader.Load(s);
                    Assert(parsed is System.Windows.Controls.Grid, "Expected Grid root in MainWindow.xaml");
                }
                BaselineService svc = new BaselineService(tempDir);
                SystemProbe probe = new SystemProbe();
                OptimizationEngine engine = new OptimizationEngine(svc, probe);
                MainWindow w = new MainWindow(svc, probe, engine);
                w.Left = -20000;
                w.ShowInTaskbar = false;
                w.ShowActivated = false;
                Assert(MainWindow.AuthorHandle == "github.com/HisokaDrip", "Expected HisokaDrip watermark");
                System.Windows.Shapes.Path arc = new System.Windows.Shapes.Path();
                MotionFX.DrawArcGauge(arc, 66, 66, 58, 0.65);
                Assert(arc.Data != null, "Expected arc gauge geometry");
                w.Show();
                Assert(w.IsVisible, "MainWindow should open cleanly");
                w.Close();
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
