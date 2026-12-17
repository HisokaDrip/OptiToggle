using System;
using System.Collections.Generic;
using System.Windows;

namespace OptiToggle
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            BaselineService baselineService = new BaselineService(null);
            SystemProbe probe = new SystemProbe();
            OptimizationEngine engine = new OptimizationEngine(baselineService, probe);

            if (args != null && args.Length > 0)
            {
                return RunCli(args, baselineService, probe, engine);
            }

            Application app = new Application();
            MainWindow window = new MainWindow(baselineService, probe, engine);
            app.Run(window);
            return 0;
        }

        private static int RunCli(string[] args, BaselineService baselineService, SystemProbe probe, OptimizationEngine engine)
        {
            string cmd = args[0].Trim().ToLowerInvariant();
            List<OptimizationItem> catalog = OptimizationCatalog.GetAll();
            BaselineStore store = baselineService.LoadStore();

            if (cmd == "--status")
            {
                SystemSnapshot snap = probe.CaptureSnapshot();
                Console.WriteLine("OptiToggle V2 by HisokaDrip (https://github.com/HisokaDrip)");
                Console.WriteLine("Admin=" + snap.IsAdmin + " | Power=" + snap.ActivePowerPlan +
                    " | FreeRAM=" + snap.FreeRamGB + "/" + snap.TotalRamGB + "GB | CommitFree=" + snap.CommitFreeGB + "/" + snap.CommitLimitGB + "GB");
                for (int i = 0; i < catalog.Count; i++)
                {
                    OptimizationProbeResult r = probe.ProbeItem(catalog[i], store);
                    Console.WriteLine(string.Format("{0,-32} | {1,-10} | Baseline={2} | {3}",
                        catalog[i].Id, r.Status, r.HasSavedBaseline, r.LiveSummary));
                }
                return 0;
            }

            if (cmd == "--apply-user-safe")
            {
                int applied = 0;
                int skipped = 0;
                for (int i = 0; i < catalog.Count; i++)
                {
                    OptimizationItem item = catalog[i];
                    if (!item.IncludeInRecommended || item.RequiresAdmin) continue;
                    OptimizationProbeResult r = probe.ProbeItem(item, store);
                    if (r.Status == OptimizationStatus.Optimized || r.Status == OptimizationStatus.NotApplicable)
                    {
                        skipped++;
                        continue;
                    }
                    ActionOutcome outc = engine.Apply(item);
                    Console.WriteLine((outc.Success ? "[OK] " : "[ERR] ") + item.Id + " -> " + outc.Message);
                    if (outc.Success) applied++;
                }
                Console.WriteLine(string.Format("User-safe tweaks: {0} applied, {1} already optimized.", applied, skipped));
                return 0;
            }

            if (cmd == "--apply-maximum")
            {
                int applied = 0;
                int failed = 0;
                for (int i = 0; i < catalog.Count; i++)
                {
                    OptimizationItem item = catalog[i];
                    if (!item.IncludeInMaximum) continue;
                    if (item.RequiresAdmin && !NativeWin32.IsAdministrator()) continue;
                    OptimizationProbeResult r = probe.ProbeItem(item, store);
                    if (r.Status == OptimizationStatus.Optimized || r.Status == OptimizationStatus.NotApplicable) continue;
                    ActionOutcome outc = engine.Apply(item);
                    Console.WriteLine((outc.Success ? "[OK] " : "[ERR] ") + item.Id + " -> " + outc.Message);
                    if (outc.Success) applied++; else failed++;
                }
                Console.WriteLine(string.Format("Maximum tweaks: {0} applied, {1} failed.", applied, failed));
                return failed > 0 ? 1 : 0;
            }

            if (cmd == "--revert-all")
            {
                int reverted = 0;
                int failed = 0;
                for (int i = 0; i < catalog.Count; i++)
                {
                    if (store.Baselines.ContainsKey(catalog[i].Id))
                    {
                        ActionOutcome outc = engine.Restore(catalog[i]);
                        Console.WriteLine((outc.Success ? "[REVERTED] " : "[ERR] ") + catalog[i].Id + " -> " + outc.Message);
                        if (outc.Success) reverted++; else failed++;
                    }
                }
                Console.WriteLine(string.Format("Reverted {0} optimizations ({1} failed).", reverted, failed));
                return failed > 0 ? 1 : 0;
            }

            Console.WriteLine("Usage: OptiToggle.exe [--status | --apply-user-safe | --apply-maximum | --revert-all]");
            return 2;
        }
    }
}
