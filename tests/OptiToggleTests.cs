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
