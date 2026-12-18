using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace OptiToggle
{
    public class MainWindow : Window
    {
        public const string AuthorHandle = "github.com/HisokaDrip";
        public const string AuthorUrl = "https://github.com/HisokaDrip";

        private readonly BaselineService _baselineService;
        private readonly SystemProbe _probe;
        private readonly OptimizationEngine _engine;
        private List<OptimizationItem> _catalog;

        private Grid _root;
        private SystemSnapshot _snapshot;
        private BaselineStore _store;
        private Dictionary<string, OptimizationProbeResult> _probeResults;
        private List<StartupAppItem> _startupItems;
        private List<ProcessMemItem> _memProcesses;
        private List<JunkTargetItem> _junkTargets;
        private List<SecurityCheckItem> _securityChecks;
        private List<NativeWin32.DisplayInfo> _displays;

        private readonly HashSet<int> _frozenPids;
        private bool _timerLocked;
        private bool _autoPurgeStandby;
        private DispatcherTimer _watchdogTimer;
        private DateTime _lastAutoPurge = DateTime.MinValue;

        private TweakCategory? _selectedCategory;
        private string _searchQuery = "";
        private string _selectedOptId;
        private int _activeTabIndex;
        private bool _isBusy;
        private bool _hudAnimated;
        private double _lastGaugeRatio;

        // Disk Space state
        private DiskSpaceScanner _spaceScanner;
        private SpaceFolderNode _spaceCurrentFolder;
        private bool _spaceLargestMode;
        private CancellationTokenSource _spaceCts;

        // Modal state
        private Action _modalConfirmAction;
        private bool _modalBusy;

        // UI controls
        private FrameworkElement[] _pages;
        private Image _brandLogoImg;
        private TextBlock _railSubtitle, _adminBadgeText, _railWatermarkText, _footerWatermarkText;
        private Ellipse _adminDot;
        private Button _elevateBtn, _restorePointBtn, _restartExpBtn;
        private TextBlock _navOptBadge, _navBoostBadge, _navStartupBadge, _navUndoBadge;

        private Ellipse _hudTimerDot;
        private TextBlock _hudTimerVal, _hudCpuSub, _hudRamVal, _hudCommitVal, _hudRamSub;
        private ColumnDefinition _hudRamUsedCol, _hudRamFreeCol;
        private FrameworkElement _hudRamBarGrid, _hudOptBarGrid;
        private TextBlock _hudHzVal, _hudGpuSub, _hudOptVal, _hudStorageSub;
        private ColumnDefinition _hudOptUsedCol, _hudOptRemCol;

        private Border _toastBar;
        private Ellipse _toastDot;
        private TextBlock _toastText;
        private Button _toastRefreshBtn;

        private System.Windows.Shapes.Path _gaugeArcPath;
        private TextBlock _gaugePctText, _gaugeSubText, _dashHeroTitle, _dashHeroSub, _dashDriveSummary, _startupSummaryText;
        private StackPanel _dashDriveBars, _dashAttentionList, _dashGoodList;

        private WrapPanel _categoryBar, _spaceTargetsPanel, _spaceCrumbsPanel;
        private TextBox _searchBox;
        private StackPanel _optListPanel, _inspDetailsList, _inspectorBody;
        private TextBlock _inspTitle, _inspMeta, _inspSummary, _inspWhy, _inspBaseline;
        private Button _inspectorToggleBtn, _inspectorRevertBtn;

        private Button _boostResumeAllBtn, _spaceModeBtn;
        private ScrollViewer _spaceScroll;
        private StackPanel _boostListPanel, _startupListPanel, _cleanerListPanel, _spaceListPanel, _securityListPanel;

        private Grid _modalLayer;
        private Border _modalCard;
        private TextBlock _modalTitle, _modalText;
        private ProgressBar _modalProgress;
        private StackPanel _modalLines;
        private Button _modalCancelBtn, _modalConfirmBtn, _modalDangerBtn;

        public MainWindow(BaselineService baselineService, SystemProbe probe, OptimizationEngine engine)
        {
            _baselineService = baselineService;
            _probe = probe;
            _engine = engine;
            _catalog = OptimizationCatalog.GetAll();
            _probeResults = new Dictionary<string, OptimizationProbeResult>(StringComparer.OrdinalIgnoreCase);
            _startupItems = new List<StartupAppItem>();
            _memProcesses = new List<ProcessMemItem>();
            _junkTargets = new List<JunkTargetItem>();
            _securityChecks = new List<SecurityCheckItem>();
            _displays = new List<NativeWin32.DisplayInfo>();
            _frozenPids = new HashSet<int>();
            if (_catalog.Count > 0) _selectedOptId = _catalog[0].Id;

            Title = "OptiToggle — " + AuthorHandle;
            Width = Math.Min(1260, SystemParameters.WorkArea.Width);
            Height = Math.Min(850, SystemParameters.WorkArea.Height);
            MinWidth = 980;
            MinHeight = 640;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            UseLayoutRounding = true;
            Background = BrushHex("#FF141417");
            Foreground = BrushHex("#FFF4F4F6");
            FontFamily = new FontFamily("Segoe UI");

            BitmapSource logoBmp = LoadEmbeddedLogo();
            if (logoBmp != null) Icon = logoBmp;

            LoadXamlShell(logoBmp);
            WireEvents();

            SourceInitialized += delegate
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                NativeWin32.EnableDarkTitleBar(hwnd, 0x00110E0E); // BGR for #0E0E11 matte rail
            };

            _watchdogTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(3) };
            _watchdogTimer.Tick += delegate { OnWatchdogTick(); };
            _watchdogTimer.Start();

            Loaded += delegate { RefreshAllAsync(); };
            Closing += delegate { OnWindowClosing(); };
        }

        private void LoadXamlShell(BitmapSource logoBmp)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("OptiToggle.MainWindow.xaml"))
            {
                if (s == null) throw new InvalidOperationException("Missing embedded MainWindow.xaml resource.");
                _root = (Grid)XamlReader.Load(s);
            }
            Content = _root;

            _brandLogoImg = Find<Image>("BrandLogoImg");
            if (_brandLogoImg != null && logoBmp != null) _brandLogoImg.Source = logoBmp;
            _railSubtitle = Find<TextBlock>("RailSubtitle");
            _adminDot = Find<Ellipse>("AdminDot");
            _adminBadgeText = Find<TextBlock>("AdminBadgeText");
            _elevateBtn = Find<Button>("ElevateBtn");
            _restorePointBtn = Find<Button>("RestorePointBtn");
            _restartExpBtn = Find<Button>("RestartExpBtn");
            _railWatermarkText = Find<TextBlock>("RailWatermarkText");
            _footerWatermarkText = Find<TextBlock>("FooterWatermarkText");

            _navOptBadge = Find<TextBlock>("NavOptBadge");
            _navBoostBadge = Find<TextBlock>("NavBoostBadge");
            _navStartupBadge = Find<TextBlock>("NavStartupBadge");
            _navUndoBadge = Find<TextBlock>("NavUndoBadge");

            _hudTimerDot = Find<Ellipse>("HudTimerDot");
            _hudTimerVal = Find<TextBlock>("HudTimerVal");
            _hudCpuSub = Find<TextBlock>("HudCpuSub");
            _hudRamVal = Find<TextBlock>("HudRamVal");
            _hudCommitVal = Find<TextBlock>("HudCommitVal");
            _hudRamBarGrid = Find<FrameworkElement>("HudRamBarGrid");
            _hudRamUsedCol = Find<ColumnDefinition>("HudRamUsedCol");
            _hudRamFreeCol = Find<ColumnDefinition>("HudRamFreeCol");
            _hudRamSub = Find<TextBlock>("HudRamSub");
            _hudHzVal = Find<TextBlock>("HudHzVal");
            _hudGpuSub = Find<TextBlock>("HudGpuSub");
            _hudOptVal = Find<TextBlock>("HudOptVal");
            _hudOptBarGrid = Find<FrameworkElement>("HudOptBarGrid");
            _hudOptUsedCol = Find<ColumnDefinition>("HudOptUsedCol");
            _hudOptRemCol = Find<ColumnDefinition>("HudOptRemCol");
            _hudStorageSub = Find<TextBlock>("HudStorageSub");

            _toastBar = Find<Border>("ToastBar");
            _toastDot = Find<Ellipse>("ToastDot");
            _toastText = Find<TextBlock>("ToastText");
            _toastRefreshBtn = Find<Button>("ToastRefreshBtn");

            _pages = new[]
            {
                Find<FrameworkElement>("PageDashboard"),
                Find<FrameworkElement>("PageOptimizations"),
                Find<FrameworkElement>("PageBoost"),
                Find<FrameworkElement>("PageStartup"),
                Find<FrameworkElement>("PageCleaner"),
                Find<FrameworkElement>("PageSpace"),
                Find<FrameworkElement>("PageSecurity")
            };

            _gaugeArcPath = Find<System.Windows.Shapes.Path>("GaugeArcPath");
            _gaugePctText = Find<TextBlock>("GaugePctText");
            _gaugeSubText = Find<TextBlock>("GaugeSubText");
            _dashHeroTitle = Find<TextBlock>("DashHeroTitle");
            _dashHeroSub = Find<TextBlock>("DashHeroSub");
            _dashDriveSummary = Find<TextBlock>("DashDriveSummary");
            _dashDriveBars = Find<StackPanel>("DashDriveBars");
            _dashAttentionList = Find<StackPanel>("DashAttentionList");
            _dashGoodList = Find<StackPanel>("DashGoodList");

            _searchBox = Find<TextBox>("SearchBox");
            _categoryBar = Find<WrapPanel>("CategoryBar");
            _optListPanel = Find<StackPanel>("OptListPanel");

            _inspectorBody = Find<StackPanel>("InspectorBody");
            _inspTitle = Find<TextBlock>("InspTitle");
            _inspMeta = Find<TextBlock>("InspMeta");
            _inspSummary = Find<TextBlock>("InspSummary");
            _inspWhy = Find<TextBlock>("InspWhy");
            _inspBaseline = Find<TextBlock>("InspBaseline");
            _inspDetailsList = Find<StackPanel>("InspDetailsList");
            _inspectorToggleBtn = Find<Button>("InspectorToggleBtn");
            _inspectorRevertBtn = Find<Button>("InspectorRevertBtn");

            _boostResumeAllBtn = Find<Button>("BoostResumeAllBtn");
            _boostListPanel = Find<StackPanel>("BoostListPanel");

            _startupSummaryText = Find<TextBlock>("StartupSummaryText");
            _startupListPanel = Find<StackPanel>("StartupListPanel");
            _cleanerListPanel = Find<StackPanel>("CleanerListPanel");

            _spaceModeBtn = Find<Button>("SpaceModeBtn");
            _spaceTargetsPanel = Find<WrapPanel>("SpaceTargetsPanel");
            _spaceCrumbsPanel = Find<WrapPanel>("SpaceCrumbsPanel");
            _spaceScroll = Find<ScrollViewer>("SpaceScroll");
            _spaceListPanel = Find<StackPanel>("SpaceListPanel");

            _securityListPanel = Find<StackPanel>("SecurityListPanel");

            _modalLayer = Find<Grid>("ModalLayer");
            _modalCard = Find<Border>("ModalCard");
            _modalTitle = Find<TextBlock>("ModalTitle");
            _modalText = Find<TextBlock>("ModalText");
            _modalProgress = Find<ProgressBar>("ModalProgress");
            _modalLines = Find<StackPanel>("ModalLines");
            _modalCancelBtn = Find<Button>("ModalCancelBtn");
            _modalConfirmBtn = Find<Button>("ModalConfirmBtn");
            _modalDangerBtn = Find<Button>("ModalDangerBtn");

            RebuildCategoryPills();
            BuildSpaceTargets();
        }

        private T Find<T>(string name) where T : class { return _root.FindName(name) as T; }
        private Style AppStyle(string key) { return _root.FindResource(key) as Style; }
        private Brush AppBrush(string key) { return _root.FindResource(key) as Brush; }

        private void WireEvents()
        {
            Find<RadioButton>("NavDashboard").Checked += delegate { SwitchTab(0); };
            Find<RadioButton>("NavOptimizations").Checked += delegate { SwitchTab(1); };
            Find<RadioButton>("NavBoost").Checked += delegate { SwitchTab(2); };
            Find<RadioButton>("NavStartup").Checked += delegate { SwitchTab(3); };
            Find<RadioButton>("NavCleaner").Checked += delegate { SwitchTab(4); };
            Find<RadioButton>("NavSpace").Checked += delegate { SwitchTab(5); };
            Find<RadioButton>("NavSecurity").Checked += delegate { SwitchTab(6); };

            _elevateBtn.Click += delegate { OnRelaunchAdmin(); };
            _restorePointBtn.Click += delegate { OnCreateRestorePoint(); };
            _restartExpBtn.Click += delegate { OnRestartExplorer(); };
            _toastRefreshBtn.Click += delegate { RefreshAllAsync(); };

            if (_railWatermarkText != null) _railWatermarkText.MouseLeftButtonUp += delegate { TryOpenTarget(AuthorUrl); };
            if (_footerWatermarkText != null) _footerWatermarkText.MouseLeftButtonUp += delegate { TryOpenTarget(AuthorUrl); };

            Find<Button>("DashSafeBtn").Click += delegate { AskApplyPreset(false); };
            Find<Button>("DashMaxBtn").Click += delegate { AskApplyPreset(true); };
            Find<Button>("DashRevertBtn").Click += delegate { AskRevertAll(); };

            Find<Button>("OptSafeBtn").Click += delegate { AskApplyPreset(false); };
            Find<Button>("OptMaxBtn").Click += delegate { AskApplyPreset(true); };
            Find<Button>("OptRevertBtn").Click += delegate { AskRevertAll(); };
            Find<Button>("OptExportBtn").Click += delegate { OnExportProfile(); };
            Find<Button>("OptImportBtn").Click += delegate { OnImportProfile(); };
            Find<Button>("OptRefreshBtn").Click += delegate { RefreshAllAsync(); };

            _searchBox.TextChanged += delegate
            {
                _searchQuery = _searchBox.Text ?? "";
                RenderOptimizationsList();
            };

            _inspectorToggleBtn.Click += delegate
            {
                OptimizationItem sel = FindSelectedOpt();
                if (sel == null) return;
                OptimizationProbeResult pr;
                bool isOpt = _probeResults.TryGetValue(sel.Id, out pr) && pr.Status == OptimizationStatus.Optimized;
                OnToggleOptimization(sel, !isOpt, null);
            };
            _inspectorRevertBtn.Click += delegate
            {
                OptimizationItem sel = FindSelectedOpt();
                if (sel != null) OnToggleOptimization(sel, false, null);
            };

            Find<Button>("BoostFreezeHogsBtn").Click += delegate { OnFreezeCommonHogs(); };
            _boostResumeAllBtn.Click += delegate
            {
                int resumed = ResumeAllFrozenPids();
                SetToast("Resumed " + resumed + " paused processes.", "StatusOk");
                RefreshAllAsync();
            };

            Find<Button>("StartupRescanBtn").Click += delegate { RefreshAllAsync(); };
            Find<Button>("CleanSafeAllBtn").Click += delegate { AskCleanSafeRecommended(); };
            Find<Button>("TrimAllRamBtn").Click += delegate { OnTrimAllNonSystem(); };
            _spaceModeBtn.Click += delegate { SwitchSpaceViewMode(); };

            Find<Button>("OpenDataDirBtn").Click += delegate
            {
                try { Directory.CreateDirectory(_baselineService.DataDir); Process.Start("explorer.exe", _baselineService.DataDir); } catch { }
            };
            Find<Button>("SecRevertAllBtn").Click += delegate { AskRevertAll(); };

            _modalCancelBtn.Click += delegate { CloseModal(); };
            _modalConfirmBtn.Click += delegate { RunModalAction(); };
            _modalDangerBtn.Click += delegate { RunModalAction(); };

            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape && _modalLayer.Visibility == Visibility.Visible && !_modalBusy)
                {
                    CloseModal();
                    e.Handled = true;
                }
            };
        }

        private void SwitchTab(int idx)
        {
            if (_pages == null || idx < 0 || idx >= _pages.Length) return;
            int dir = idx >= _activeTabIndex ? 1 : -1;
            _activeTabIndex = idx;
            for (int i = 0; i < _pages.Length; i++)
            {
                if (_pages[i] != null)
                    _pages[i].Visibility = (i == idx) ? Visibility.Visible : Visibility.Collapsed;
            }
            MotionFX.SlideFadeIn(_pages[idx], 0, dir * 16.0, 210);
        }

        private void OnWindowClosing()
        {
            try
            {
                if (_spaceCts != null) _spaceCts.Cancel();
                if (_watchdogTimer != null) _watchdogTimer.Stop();
                if (_timerLocked)
                {
                    double dummy;
                    NativeWin32.SetTimerResolutionHalfMs(false, out dummy);
                    _timerLocked = false;
                }
                ResumeAllFrozenPids();
            }
            catch { }
        }

        // ============================================================ FULL SYSTEM REFRESH

        private void RefreshAllAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            SetToast("Scanning CPU power indexes, standby memory, displays, security, and junk caches...", "Accent");

            ThreadPool.QueueUserWorkItem(delegate
            {
                _probe.InvalidateCaches();
                SystemSnapshot snap = _probe.CaptureSnapshot();
                BaselineStore store = _baselineService.LoadStore();
                List<OptimizationItem> adaptedCatalog = OptimizationCatalog.GetAll(snap);
                Dictionary<string, OptimizationProbeResult> results = new Dictionary<string, OptimizationProbeResult>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < adaptedCatalog.Count; i++)
                    results[adaptedCatalog[i].Id] = _probe.ProbeItem(adaptedCatalog[i], store);
                List<StartupAppItem> startups = _probe.EnumerateStartupApps();
                List<ProcessMemItem> procs = _probe.GetTopMemoryProcesses(16, _frozenPids);
                List<JunkTargetItem> junk = _probe.ScanJunkTargets();
                List<HistoryRecord> history = _baselineService.LoadHistory(60);
                List<SecurityCheckItem> sec = SecurityAuditor.RunAudit();
                List<NativeWin32.DisplayInfo> disp = NativeWin32.EnumDisplays();

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _snapshot = snap;
                    _store = store;
                    _catalog = adaptedCatalog;
                    if (FindSelectedOpt() == null && _catalog.Count > 0) _selectedOptId = _catalog[0].Id;
                    _probeResults = results;
                    _startupItems = startups;
                    _memProcesses = procs;
                    _junkTargets = junk;
                    _securityChecks = sec;
                    _displays = disp;

                    RenderSnapshot();
                    RenderDashboard();
                    RenderOptimizationsList();
                    RenderInspector();
                    RenderBoostTab();
                    RenderStartupList();
                    RenderCleanerList();
                    RenderSecurityAndUndo(history);

                    _isBusy = false;
                    SetToast("Scan complete (" + _catalog.Count + " optimizations monitored).", "StatusOk");
                }));
            });
        }

        // ============================================================ OPEN NZXT CAM STYLE METRICS

        private void RenderSnapshot()
        {
            if (_snapshot == null) return;
            if (_snapshot.IsAdmin)
            {
                _adminDot.Fill = AppBrush("StatusOk");
                _adminBadgeText.Text = "Administrator";
                _adminBadgeText.Foreground = AppBrush("TextMain");
                _elevateBtn.Visibility = Visibility.Collapsed;
                _restorePointBtn.IsEnabled = true;
            }
            else
            {
                _adminDot.Fill = AppBrush("StatusWarn");
                _adminBadgeText.Text = "Standard user";
                _adminBadgeText.Foreground = AppBrush("TextSub");
                _elevateBtn.Visibility = Visibility.Visible;
                _restorePointBtn.IsEnabled = false;
            }

            string shortCpu = ShortCpu(_snapshot.CpuName);
            string shortGpu = ShortGpu(_snapshot.GpuSummary);
            _railSubtitle.Text = shortCpu + " · " + shortGpu.Split('+')[0].Trim();

            _hudTimerVal.Text = _snapshot.TimerResMs.ToString("0.###", CultureInfo.InvariantCulture) + " ms";
            _hudTimerDot.Fill = _snapshot.TimerResMs <= 1.2 ? AppBrush("Accent") : AppBrush("TextDim");
            _hudCpuSub.Text = string.Format("{0} ({1}C/{2}T) · {3}", shortCpu, _snapshot.Cores, _snapshot.Threads, _snapshot.ActivePowerPlan);

            _hudRamVal.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} / {1:0.0} GB", _snapshot.FreeRamGB, _snapshot.TotalRamGB);
            _hudCommitVal.Text = _snapshot.CommitHealthy ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} GB commit", _snapshot.CommitLimitGB) : "Low commit";
            _hudCommitVal.Foreground = _snapshot.CommitHealthy ? AppBrush("TextSub") : AppBrush("StatusBad");
            _hudRamSub.Text = string.Format(CultureInfo.InvariantCulture, "Standby cache: {0:0.00} GB", _snapshot.StandbyRamGB);
            double usedRamRatio = _snapshot.TotalRamGB > 0 ? Math.Max(0.05, Math.Min(1.0, _snapshot.UsedRamGB / _snapshot.TotalRamGB)) : 0.5;
            _hudRamUsedCol.Width = new GridLength(usedRamRatio * 100, GridUnitType.Star);
            _hudRamFreeCol.Width = new GridLength((1.0 - usedRamRatio) * 100, GridUnitType.Star);

            if (_displays != null && _displays.Count > 0)
            {
                NativeWin32.DisplayInfo d = _displays[0];
                _hudHzVal.Text = d.CurrentHz + " Hz";
                _hudHzVal.Foreground = d.MaxHz > d.CurrentHz + 5 ? AppBrush("StatusWarn") : AppBrush("TextMain");
            }
            _hudGpuSub.Text = string.Format("{0} · HVCI {1}", shortGpu, _snapshot.HvciRunning ? "On" : "Off");

            int optCount = _probeResults.Values.Count(p => p.Status == OptimizationStatus.Optimized);
            int naCount = _probeResults.Values.Count(p => p.Status == OptimizationStatus.NotApplicable);
            int total = Math.Max(1, _catalog.Count - naCount);
            int pct = (int)Math.Round(optCount * 100.0 / total);
            _hudOptVal.Text = optCount + " / " + total;
            _hudOptUsedCol.Width = new GridLength(Math.Max(2, pct), GridUnitType.Star);
            _hudOptRemCol.Width = new GridLength(Math.Max(0, 100 - pct), GridUnitType.Star);
            _hudStorageSub.Text = BuildStorageSummary();

            _navOptBadge.Text = optCount + "/" + total;
            _navBoostBadge.Text = _frozenPids.Count > 0 ? _frozenPids.Count + " paused" : _timerLocked ? "0.5ms" : "";
            int enabledStart = _startupItems.Count(s => s.IsEnabled);
            _navStartupBadge.Text = enabledStart > 0 ? enabledStart.ToString(CultureInfo.InvariantCulture) : "";
            _navUndoBadge.Text = _store.Baselines.Count > 0 ? _store.Baselines.Count.ToString(CultureInfo.InvariantCulture) : "";

            if (!_hudAnimated)
            {
                _hudAnimated = true;
                MotionFX.SweepBarX(_hudRamBarGrid, 420);
                MotionFX.SweepBarX(_hudOptBarGrid, 480);
            }
        }

        // ============================================================ OVERVIEW / ARC GAUGE + HAIRLINE TABLES

        private void RenderDashboard()
        {
            if (_snapshot == null) return;
            int optCount = _probeResults.Values.Count(p => p.Status == OptimizationStatus.Optimized);
            int naCount = _probeResults.Values.Count(p => p.Status == OptimizationStatus.NotApplicable);
            int total = Math.Max(1, _catalog.Count - naCount);
            double ratio = (double)optCount / total;
            int pct = (int)Math.Round(ratio * 100.0);
            int unappliedSafe = _catalog.Count(c => c.IncludeInRecommended &&
                (!_probeResults.ContainsKey(c.Id) || (_probeResults[c.Id].Status != OptimizationStatus.Optimized && _probeResults[c.Id].Status != OptimizationStatus.NotApplicable)));

            _gaugePctText.Text = pct + "%";
            _gaugeSubText.Text = optCount + " of " + total;
            MotionFX.AnimateArcGauge(_gaugeArcPath, 66, 66, 58, _lastGaugeRatio, ratio, 480);
            _lastGaugeRatio = ratio;

            _dashHeroTitle.Text = unappliedSafe == 0 ? "Recommended Baseline Met" : (unappliedSafe == 1 ? "1 Safe Tweak Available" : unappliedSafe + " Safe Tweaks Available");
            _dashHeroSub.Text = string.Format(CultureInfo.InvariantCulture,
                "{0} baselines stored for 1-click restore. Commit limit is {1:0.0} GB ({2}).",
                _store.Baselines.Count, _snapshot.CommitLimitGB, _snapshot.CommitHealthy ? "guarded" : "low");

            // LACT-style borderless Storage & Commit rows
            _dashDriveBars.Children.Clear();
            double sumJunkMb = _junkTargets.Sum(j => j.SizeMB);
            _dashDriveSummary.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB temp junk", sumJunkMb);

            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                try
                {
                    long drvTotal = Math.Max(1, d.TotalSize);
                    long free = d.AvailableFreeSpace;
                    long used = drvTotal - free;
                    double usedPct = Math.Round(used * 100.0 / drvTotal, 1);
                    AddLactMeterRow(_dashDriveBars, "Drive " + d.Name.TrimEnd('\\'),
                        string.Format(CultureInfo.InvariantCulture, "{0} free of {1}  ({2}% used)", DiskSpaceScanner.FormatBytes(free), DiskSpaceScanner.FormatBytes(drvTotal), usedPct),
                        (double)used / drvTotal, usedPct > 90 ? "StatusBad" : "Accent");
                }
                catch { }
            }
            AddLactMeterRow(_dashDriveBars, "Virtual Commit", _snapshot.PagefileSummary,
                _snapshot.CommitLimitGB > 0 ? Math.Min(1.0, _snapshot.CommitUsedGB / _snapshot.CommitLimitGB) : 0.3,
                _snapshot.CommitHealthy ? "Accent" : "StatusBad");

            // Clean hairline tables
            _dashAttentionList.Children.Clear();
            _dashGoodList.Children.Clear();

            if (!_snapshot.IsAdmin)
                AddHairlineRow(_dashAttentionList, "Running without Administrator rights", "Elevate to toggle CPU power, MMCSS, NIC, NTFS, and standby purge.", "Elevate", "StatusWarn", delegate { OnRelaunchAdmin(); });
            if (_displays != null)
            {
                foreach (NativeWin32.DisplayInfo disp in _displays)
                {
                    if (disp.MaxHz > disp.CurrentHz + 5)
                        AddHairlineRow(_dashAttentionList, "Display at " + disp.CurrentHz + " Hz (supports " + disp.MaxHz + " Hz)", "Switch under Advanced display for smoother motion.", "Display", "StatusWarn", delegate { TryOpenTarget("ms-settings:display-advanced"); });
                }
            }
            if (unappliedSafe > 0)
                AddHairlineRow(_dashAttentionList,
                    unappliedSafe == 1 ? "1 recommended setting off" : unappliedSafe + " recommended settings off",
                    "Safe tweaks with full baseline backup.", "Review", "Accent", delegate { Find<RadioButton>("NavOptimizations").IsChecked = true; });
            if (sumJunkMb > 250)
                AddHairlineRow(_dashAttentionList, string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB temporary files", sumJunkMb), "Clean safely without touching personal files.", "Cleaner", "Accent", delegate { Find<RadioButton>("NavCleaner").IsChecked = true; });
            foreach (SecurityCheckItem s in _securityChecks.Where(x => x.Severity == AuditSeverity.Bad || x.Severity == AuditSeverity.Warn))
                AddHairlineRow(_dashAttentionList, s.Title, s.Detail, "Check", s.Severity == AuditSeverity.Bad ? "StatusBad" : "StatusWarn", delegate { Find<RadioButton>("NavSecurity").IsChecked = true; });

            if (_dashAttentionList.Children.Count == 0)
                AddHairlineRow(_dashAttentionList, "Zero pending system alerts", "All monitored protections and storage thresholds look healthy.", null, "StatusOk", null);

            foreach (OptimizationItem item in _catalog)
            {
                OptimizationProbeResult pr;
                if (_probeResults.TryGetValue(item.Id, out pr) && pr.Status == OptimizationStatus.Optimized)
                    AddHairlineRow(_dashGoodList, item.Title, pr.LiveSummary, null, "Accent", null);
            }
        }

        private void AddLactMeterRow(StackPanel host, string keyLabel, string valText, double fillRatio, string barBrushKey)
        {
            Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 9) };
            StackPanel sp = new StackPanel();
            DockPanel dp = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            TextBlock right = Tabular(new TextBlock { Text = valText, FontSize = 12, Foreground = AppBrush("TextSub") });
            DockPanel.SetDock(right, Dock.Right);
            dp.Children.Add(right);
            dp.Children.Add(new TextBlock { Text = keyLabel, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(dp);

            double clamped = Math.Max(0.02, Math.Min(1.0, fillRatio));
            Grid bar = new Grid { Height = 3 };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clamped * 100, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((1.0 - clamped) * 100, GridUnitType.Star) });
            Border track = new Border { Background = BrushHex("#FF25252B"), CornerRadius = new CornerRadius(1.5) };
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            Border fill = new Border { Background = AppBrush(barBrushKey), CornerRadius = new CornerRadius(1.5) };
            bar.Children.Add(fill);
            sp.Children.Add(bar);
            row.Child = sp;
            host.Children.Add(row);
            MotionFX.SweepBarX(fill, 440);
        }

        private void AddHairlineRow(StackPanel host, string title, string sub, string actionText, string dotBrushKey, Action onClick)
        {
            if (host.Children.Count >= 14) return;
            Border b = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 8) };
            DockPanel dp = new DockPanel();
            if (!string.IsNullOrEmpty(actionText) && onClick != null)
            {
                Button act = new Button { Style = AppStyle("LinkBtn"), Content = actionText, VerticalAlignment = VerticalAlignment.Center };
                act.Click += delegate { onClick(); };
                DockPanel.SetDock(act, Dock.Right);
                dp.Children.Add(act);
            }
            Ellipse dot = new Ellipse { Width = 6, Height = 6, Fill = AppBrush(dotBrushKey), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 10, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            dp.Children.Add(dot);
            StackPanel sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(sub))
                sp.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = AppBrush("TextSub"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
            dp.Children.Add(sp);
            b.Child = dp;
            host.Children.Add(b);
        }

        // ============================================================ MASTER-DETAIL TWEAKS WORKSPACE

        private void RebuildCategoryPills()
        {
            _categoryBar.Children.Clear();
            AddCategoryTab("All", null);
            AddCategoryTab("Gaming & GPU", TweakCategory.GamingGpu);
            AddCategoryTab("CPU & Power", TweakCategory.CpuPower);
            AddCategoryTab("Storage", TweakCategory.MemoryStorage);
            AddCategoryTab("Network", TweakCategory.NetworkLatency);
            AddCategoryTab("Desktop UI", TweakCategory.UiDesktop);
            AddCategoryTab("Privacy", TweakCategory.PrivacyTelemetry);
            AddCategoryTab("Caution", TweakCategory.AdvancedCaution);
        }

        private void AddCategoryTab(string label, TweakCategory? cat)
        {
            Button btn = new Button
            {
                Style = AppStyle("UnderTabBtn"),
                Tag = (_selectedCategory == cat) ? "Selected" : null,
                Content = label
            };
            btn.Click += delegate
            {
                _selectedCategory = cat;
                RebuildCategoryPills();
                RenderOptimizationsList();
            };
            _categoryBar.Children.Add(btn);
        }

        private OptimizationItem FindSelectedOpt()
        {
            return _catalog.FirstOrDefault(x => string.Equals(x.Id, _selectedOptId, StringComparison.OrdinalIgnoreCase));
        }

        private void RenderOptimizationsList()
        {
            _optListPanel.Children.Clear();
            string q = (_searchQuery ?? "").Trim().ToLowerInvariant();
            int shown = 0;

            for (int i = 0; i < _catalog.Count; i++)
            {
                OptimizationItem item = _catalog[i];
                if (_selectedCategory.HasValue && item.Category != _selectedCategory.Value) continue;
                if (!string.IsNullOrEmpty(q))
                {
                    string hay = (item.Title + " " + item.Summary + " " + item.WhyItHelps + " " + item.Id).ToLowerInvariant();
                    if (hay.IndexOf(q, StringComparison.Ordinal) < 0) continue;
                }
                OptimizationProbeResult probe = _probeResults.ContainsKey(item.Id) ? _probeResults[item.Id] : new OptimizationProbeResult();
                _optListPanel.Children.Add(BuildMasterRow(item, probe));
                shown++;
            }

            if (shown == 0)
                _optListPanel.Children.Add(new TextBlock { Text = "No tweaks match the current filter.", Foreground = AppBrush("TextSub"), Margin = new Thickness(0, 18, 0, 8) });
        }

        private Border BuildMasterRow(OptimizationItem item, OptimizationProbeResult probe)
        {
            bool selected = string.Equals(item.Id, _selectedOptId, StringComparison.OrdinalIgnoreCase);
            bool isOpt = probe.Status == OptimizationStatus.Optimized;

            Border row = new Border
            {
                Background = selected ? AppBrush("BgRowSelected") : Brushes.Transparent,
                BorderBrush = AppBrush("Hairline"),
                BorderThickness = new Thickness(selected ? 2 : 0, 0, 0, 1),
                Padding = new Thickness(12, 10, 12, 10),
                Cursor = Cursors.Hand
            };
            if (selected) row.BorderBrush = AppBrush("Accent");

            row.MouseEnter += delegate { if (!selected) row.Background = AppBrush("BgRowHover"); };
            row.MouseLeave += delegate { if (!selected) row.Background = Brushes.Transparent; };
            row.MouseLeftButtonUp += delegate
            {
                _selectedOptId = item.Id;
                RenderOptimizationsList();
                RenderInspector();
            };

            Grid g = TwoColGrid();
            StackPanel left = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
            StackPanel titleLine = new StackPanel { Orientation = Orientation.Horizontal };

            Ellipse statusDot = new Ellipse
            {
                Width = 6,
                Height = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0),
                Fill = isOpt ? AppBrush("Accent") : probe.Status == OptimizationStatus.Partial ? AppBrush("StatusWarn") : item.Risk == RiskLevel.Caution ? AppBrush("StatusBad") : AppBrush("TextDim")
            };
            titleLine.Children.Add(statusDot);
            titleLine.Children.Add(new TextBlock { Text = item.Title, FontSize = 13, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
            if (item.RequiresAdmin && (_snapshot == null || !_snapshot.IsAdmin))
                titleLine.Children.Add(new TextBlock { FontFamily = (FontFamily)_root.FindResource("Icons"), Text = "\uE72E", FontSize = 10, Foreground = AppBrush("TextDim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0), ToolTip = "Requires Administrator" });

            left.Children.Add(titleLine);
            left.Children.Add(new TextBlock { Text = item.Summary, FontSize = 11.5, Foreground = AppBrush("TextSub"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(15, 2, 0, 0) });
            Grid.SetColumn(left, 0);
            g.Children.Add(left);

            StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bool isNa = probe.Status == OptimizationStatus.NotApplicable;
            string stateLabel = isOpt ? "Active" : isNa ? "N/A" : probe.Status == OptimizationStatus.Partial ? (probe.OverridingPowerMode != null ? "Overridden" : "Partial") : item.Impact == ApplyImpact.Reboot ? "Reboot" : "Stock";
            right.Children.Add(new TextBlock
            {
                Text = stateLabel,
                FontSize = 11.5,
                Foreground = isOpt ? AppBrush("Accent") : AppBrush("TextDim"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });

            ToggleButton sw = new ToggleButton { Style = AppStyle("HardwareSwitch"), IsChecked = isOpt, IsEnabled = !isNa };
            sw.Click += delegate(object sender, RoutedEventArgs e)
            {
                e.Handled = true;
                _selectedOptId = item.Id;
                RenderInspector();
                bool want = (sw.IsChecked == true);
                OnToggleOptimization(item, want, sw);
            };
            right.Children.Add(sw);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);

            row.Child = g;
            return row;
        }

        private void RenderInspector()
        {
            OptimizationItem item = FindSelectedOpt();
            if (item == null) return;
            OptimizationProbeResult probe = _probeResults.ContainsKey(item.Id) ? _probeResults[item.Id] : new OptimizationProbeResult();
            bool isOpt = probe.Status == OptimizationStatus.Optimized;

            _inspTitle.Text = item.Title;
            _inspMeta.Text = string.Format("{0}  ·  {1}  ·  {2}{3}",
                item.Category, item.Risk, FormatImpact(item.Impact), item.RequiresAdmin ? "  ·  Admin" : "");
            _inspMeta.Foreground = item.Risk == RiskLevel.Caution ? AppBrush("StatusBad") : AppBrush("Accent");
            _inspSummary.Text = item.Summary;
            _inspWhy.Text = item.WhyItHelps;
            _inspBaseline.Text = probe.BaselineSummary ?? "No baseline modified yet";

            _inspDetailsList.Children.Clear();
            for (int i = 0; i < probe.DetailLines.Count; i++)
            {
                Border kv = new Border { Background = AppBrush("BgWell"), BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 0, 0, 5) };
                kv.Child = new TextBlock { Text = probe.DetailLines[i], FontFamily = new FontFamily("Consolas"), FontSize = 10.5, Foreground = AppBrush("TextSub"), TextWrapping = TextWrapping.Wrap };
                _inspDetailsList.Children.Add(kv);
            }

            bool isNa = probe.Status == OptimizationStatus.NotApplicable;
            _inspectorToggleBtn.Content = isNa ? "Unavailable" : isOpt ? "Toggle Back" : "Apply";
            _inspectorToggleBtn.Style = AppStyle(isOpt || isNa ? "FlatBtn" : "PrimaryBtn");
            _inspectorToggleBtn.IsEnabled = !isNa;
            _inspectorRevertBtn.IsEnabled = probe.HasSavedBaseline || (probe.Status != OptimizationStatus.Default && !isNa);
            MotionFX.SlideFadeIn(_inspectorBody, 8.0, 0, 150);
        }

        // ============================================================ LIVE BOOST CONSOLE

        private void RenderBoostTab()
        {
            _boostListPanel.Children.Clear();
            _boostResumeAllBtn.Content = "Resume All (" + _frozenPids.Count + ")";
            _boostResumeAllBtn.IsEnabled = _frozenPids.Count > 0;

            double timerMs = NativeWin32.QueryTimerResolutionMs();
            double standbyGb = NativeWin32.QueryStandbyRamGB();
            double freeRam = _snapshot != null ? _snapshot.FreeRamGB : 0;

            // Two-column matte hardware instrument console wells
            Grid topGrid = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border timerWell = new Border { Background = AppBrush("BgWell"), BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(18, 16, 18, 16) };
            StackPanel tw = new StackPanel();
            DockPanel tTop = new DockPanel();
            ToggleButton timerSw = new ToggleButton { Style = AppStyle("HardwareSwitch"), IsChecked = _timerLocked };
            timerSw.Click += delegate
            {
                bool want = (timerSw.IsChecked == true);
                double actual;
                if (NativeWin32.SetTimerResolutionHalfMs(want, out actual))
                {
                    _timerLocked = want;
                    if (_snapshot != null) _snapshot.TimerResMs = actual;
                    SetToast(string.Format(CultureInfo.InvariantCulture, "Timer resolution {0} ({1:0.###} ms).", want ? "locked" : "released", actual), "Accent");
                    RenderSnapshot();
                    RenderBoostTab();
                }
                else timerSw.IsChecked = _timerLocked;
            };
            DockPanel.SetDock(timerSw, Dock.Right);
            tTop.Children.Add(timerSw);
            tTop.Children.Add(new TextBlock { Text = "KERNEL TIMER RESOLUTION", FontSize = 10.5, Foreground = AppBrush("TextDim"), VerticalAlignment = VerticalAlignment.Center });
            tw.Children.Add(tTop);
            tw.Children.Add(Tabular(new TextBlock { Text = timerMs.ToString("0.###", CultureInfo.InvariantCulture) + " ms", FontSize = 28, FontWeight = FontWeights.Light, Foreground = timerMs <= 1.2 ? AppBrush("Accent") : AppBrush("TextMain"), Margin = new Thickness(0, 6, 0, 4) }));
            tw.Children.Add(new TextBlock { Text = "Locks maximum kernel tick (~0.5 ms vs 15.625 ms Windows default) while open.", FontSize = 12, Foreground = AppBrush("TextSub"), TextWrapping = TextWrapping.Wrap });
            timerWell.Child = tw;
            Grid.SetColumn(timerWell, 0);
            topGrid.Children.Add(timerWell);

            Border sbWell = new Border { Background = AppBrush("BgWell"), BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(18, 16, 18, 16) };
            StackPanel swPanel = new StackPanel();
            DockPanel sTop = new DockPanel();
            StackPanel sbCtrl = new StackPanel { Orientation = Orientation.Horizontal };
            Button purgeBtn = new Button { Style = AppStyle("FlatBtn"), Content = "Purge Standby", Padding = new Thickness(10, 4.5, 10, 4.5), FontSize = 12, Margin = new Thickness(0, 0, 10, 0), IsEnabled = _snapshot == null || _snapshot.IsAdmin };
            purgeBtn.Click += delegate
            {
                string msg;
                bool ok = NativeWin32.PurgeStandbyList(out msg);
                SetToast(msg, ok ? "StatusOk" : "StatusWarn");
                RefreshAllAsync();
            };
            sbCtrl.Children.Add(purgeBtn);
            sbCtrl.Children.Add(new TextBlock { Text = "Watchdog", FontSize = 11.5, Foreground = AppBrush("TextSub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            ToggleButton wdSw = new ToggleButton { Style = AppStyle("HardwareSwitch"), IsChecked = _autoPurgeStandby, IsEnabled = _snapshot == null || _snapshot.IsAdmin };
            wdSw.Click += delegate
            {
                _autoPurgeStandby = (wdSw.IsChecked == true);
                SetToast(_autoPurgeStandby ? "Standby Auto-Watchdog active (< 1.5 GB Free RAM)." : "Auto-Watchdog disabled.", "Accent");
            };
            sbCtrl.Children.Add(wdSw);
            DockPanel.SetDock(sbCtrl, Dock.Right);
            sTop.Children.Add(sbCtrl);
            sTop.Children.Add(new TextBlock { Text = "STANDBY CACHE / FREE RAM", FontSize = 10.5, Foreground = AppBrush("TextDim"), VerticalAlignment = VerticalAlignment.Center });
            swPanel.Children.Add(sTop);
            swPanel.Children.Add(Tabular(new TextBlock { Text = string.Format(CultureInfo.InvariantCulture, "{0:0.00} GB standby  ·  {1:0.0} GB free", standbyGb, freeRam), FontSize = 21, FontWeight = FontWeights.Light, Margin = new Thickness(0, 9, 0, 6) }));
            swPanel.Children.Add(new TextBlock { Text = "Purges stale standby pages via NtSetSystemInformation (requires Admin). Auto-Watchdog triggers under 1.5 GB free.", FontSize = 12, Foreground = AppBrush("TextSub"), TextWrapping = TextWrapping.Wrap });
            sbWell.Child = swPanel;
            Grid.SetColumn(sbWell, 2);
            topGrid.Children.Add(sbWell);
            _boostListPanel.Children.Add(topGrid);

            _boostListPanel.Children.Add(new TextBlock { Text = "BACKGROUND PROCESS FREEZER", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = AppBrush("TextDim"), Margin = new Thickness(0, 4, 0, 6) });
            for (int i = 0; i < _memProcesses.Count; i++)
            {
                ProcessMemItem p = _memProcesses[i];
                if (p.IsProtectedSystem) continue;

                Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 9, 4, 9) };
                row.MouseEnter += delegate { row.Background = AppBrush("BgRowHover"); };
                row.MouseLeave += delegate { row.Background = Brushes.Transparent; };

                Grid g = TwoColGrid();
                StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = p.IsFrozen ? AppBrush("Accent") : AppBrush("TextDim"), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                left.Children.Add(new TextBlock { Text = p.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Width = 190, TextTrimming = TextTrimming.CharacterEllipsis });
                left.Children.Add(Tabular(new TextBlock { Text = p.ProcessCount + " proc", FontSize = 12, Foreground = AppBrush("TextDim"), Width = 70 }));
                left.Children.Add(Tabular(new TextBlock { Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", p.WorkingSetMB), FontSize = 12.5, Foreground = p.WorkingSetMB > 500 ? AppBrush("StatusWarn") : AppBrush("TextSub"), Width = 90, TextAlignment = TextAlignment.Right }));
                if (p.IsFrozen) left.Children.Add(new TextBlock { Text = "  Paused", FontSize = 11.5, Foreground = AppBrush("Accent"), VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(left, 0);
                g.Children.Add(left);

                Button actBtn = new Button { Style = AppStyle(p.IsFrozen ? "PrimaryBtn" : "FlatBtn"), Content = p.IsFrozen ? "Resume" : "Freeze + Trim", Padding = new Thickness(11, 4.5, 11, 4.5), FontSize = 12 };
                actBtn.Click += delegate
                {
                    if (p.IsFrozen)
                    {
                        for (int k = 0; k < p.Pids.Length; k++)
                            if (NativeWin32.ResumeProcess(p.Pids[k])) _frozenPids.Remove(p.Pids[k]);
                        SetToast("Resumed " + p.Name + ".", "StatusOk");
                    }
                    else
                    {
                        for (int k = 0; k < p.Pids.Length; k++)
                        {
                            if (NativeWin32.SuspendProcess(p.Pids[k]))
                            {
                                _frozenPids.Add(p.Pids[k]);
                                NativeWin32.TrimProcessWorkingSet(p.Pids[k]);
                            }
                        }
                        SetToast("Paused " + p.Name + " (auto-resumes when closed).", "Accent");
                    }
                    RefreshAllAsync();
                };
                Grid.SetColumn(actBtn, 1);
                g.Children.Add(actBtn);
                row.Child = g;
                _boostListPanel.Children.Add(row);
            }
        }

        private void OnFreezeCommonHogs()
        {
            HashSet<string> targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "brave", "opera", "chrome", "msedge", "msedgewebview2", "Discord",
                "wallpaper64", "wallpaper32", "FilmoraTray", "DubbingAI", "Steam", "steamwebhelper",
                "RiotClientServices", "Teams", "ms-teams", "WhatsApp.Root", "Telegram"
            };
            int frozen = 0;
            for (int i = 0; i < _memProcesses.Count; i++)
            {
                ProcessMemItem p = _memProcesses[i];
                if (p.IsProtectedSystem || p.IsFrozen || !targets.Contains(p.Name)) continue;
                for (int k = 0; k < p.Pids.Length; k++)
                {
                    if (NativeWin32.SuspendProcess(p.Pids[k]))
                    {
                        _frozenPids.Add(p.Pids[k]);
                        NativeWin32.TrimProcessWorkingSet(p.Pids[k]);
                        frozen++;
                    }
                }
            }
            SetToast(frozen > 0 ? "Paused " + frozen + " background hog processes." : "No matching background hogs currently active.", "Accent");
            RefreshAllAsync();
        }

        private int ResumeAllFrozenPids()
        {
            int count = 0;
            foreach (int pid in _frozenPids.ToArray())
            {
                if (NativeWin32.ResumeProcess(pid)) count++;
                _frozenPids.Remove(pid);
            }
            return count;
        }

        private void OnWatchdogTick()
        {
            if (_isBusy) return;
            double timerMs = NativeWin32.QueryTimerResolutionMs();
            _hudTimerVal.Text = timerMs.ToString("0.###", CultureInfo.InvariantCulture) + " ms";
            if (_autoPurgeStandby && NativeWin32.IsAdministrator() && (DateTime.UtcNow - _lastAutoPurge).TotalSeconds > 20)
            {
                SystemSnapshot snap = _probe.CaptureSnapshot();
                if (snap.FreeRamGB > 0 && snap.FreeRamGB < 1.5)
                {
                    _lastAutoPurge = DateTime.UtcNow;
                    string msg;
                    if (NativeWin32.PurgeStandbyList(out msg)) SetToast("[Watchdog] " + msg, "Accent");
                }
            }
            if (_activeTabIndex == 2) RenderBoostTab();
        }

        // ============================================================ STARTUP APPS (BORDERLESS HAIRLINE LIST)

        private void RenderStartupList()
        {
            _startupListPanel.Children.Clear();
            int enabledCount = _startupItems.Count(s => s.IsEnabled);
            _startupSummaryText.Text = string.Format("{0} of {1} startup items enabled at sign-in.", enabledCount, _startupItems.Count);

            for (int i = 0; i < _startupItems.Count; i++)
            {
                StartupAppItem app = _startupItems[i];
                Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 10, 4, 10) };
                row.MouseEnter += delegate { row.Background = AppBrush("BgRowHover"); };
                row.MouseLeave += delegate { row.Background = Brushes.Transparent; };

                Grid g = TwoColGrid();
                StackPanel sp = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
                StackPanel top = new StackPanel { Orientation = Orientation.Horizontal };
                top.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = app.IsEnabled ? AppBrush("StatusWarn") : AppBrush("TextDim"), Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center });
                top.Children.Add(new TextBlock { Text = app.Name, FontSize = 13, FontWeight = FontWeights.SemiBold });
                top.Children.Add(new TextBlock { Text = "  ·  " + app.Hive + (app.RequiresAdmin ? " (Admin)" : ""), FontSize = 11.5, Foreground = AppBrush("TextDim"), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(top);
                sp.Children.Add(new TextBlock { Text = app.Command, FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = AppBrush("TextSub"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(15, 2, 0, 0) });
                Grid.SetColumn(sp, 0);
                g.Children.Add(sp);

                ToggleButton sw = new ToggleButton { Style = AppStyle("HardwareSwitch"), IsChecked = app.IsEnabled };
                sw.Click += delegate
                {
                    bool enable = (sw.IsChecked == true);
                    ActionOutcome res = _engine.SetStartupEnabled(app, enable);
                    if (!res.Success) { sw.IsChecked = !enable; SetToast(res.Message, "StatusWarn"); }
                    else { SetToast(res.Message, "StatusOk"); RenderStartupList(); }
                };
                Grid.SetColumn(sw, 1);
                g.Children.Add(sw);
                row.Child = g;
                _startupListPanel.Children.Add(row);
            }
        }

        // ============================================================ CLEANER & RAM

        private void RenderCleanerList()
        {
            _cleanerListPanel.Children.Clear();
            _cleanerListPanel.Children.Add(new TextBlock { Text = "TEMPORARY & SHADER LOCATIONS", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = AppBrush("TextDim"), Margin = new Thickness(0, 2, 0, 6) });

            for (int i = 0; i < _junkTargets.Count; i++)
            {
                JunkTargetItem t = _junkTargets[i];
                Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 10, 4, 10) };
                row.MouseEnter += delegate { row.Background = AppBrush("BgRowHover"); };
                row.MouseLeave += delegate { row.Background = Brushes.Transparent; };

                Grid g = TwoColGrid();
                StackPanel sp = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
                sp.Children.Add(new TextBlock { Text = t.Name, FontSize = 13, FontWeight = FontWeights.SemiBold });
                sp.Children.Add(new TextBlock { Text = t.Description + "  —  " + t.Path, FontSize = 11.5, Foreground = AppBrush("TextSub"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
                Grid.SetColumn(sp, 0);
                g.Children.Add(sp);

                StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                right.Children.Add(Tabular(new TextBlock { Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB ({1})", t.SizeMB, t.FileCount), FontSize = 12.5, Foreground = t.SizeMB > 50 ? AppBrush("StatusWarn") : AppBrush("TextSub"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }));
                Button cleanBtn = new Button { Style = AppStyle("FlatBtn"), Content = "Clean...", Padding = new Thickness(11, 5, 11, 5), IsEnabled = t.FileCount > 0 };
                cleanBtn.Click += delegate { AskCleanSingleTarget(t); };
                right.Children.Add(cleanBtn);
                Grid.SetColumn(right, 1);
                g.Children.Add(right);
                row.Child = g;
                _cleanerListPanel.Children.Add(row);
            }

            _cleanerListPanel.Children.Add(new TextBlock { Text = "ACTIVE MEMORY WORKING SETS", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = AppBrush("TextDim"), Margin = new Thickness(0, 18, 0, 6) });
            for (int i = 0; i < _memProcesses.Count; i++)
            {
                ProcessMemItem p = _memProcesses[i];
                Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 8, 4, 8) };
                Grid g = TwoColGrid();
                StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new TextBlock { Text = p.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Width = 190, TextTrimming = TextTrimming.CharacterEllipsis });
                sp.Children.Add(Tabular(new TextBlock { Text = p.ProcessCount + " proc", FontSize = 12, Foreground = AppBrush("TextDim"), Width = 70 }));
                sp.Children.Add(Tabular(new TextBlock { Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", p.WorkingSetMB), FontSize = 12.5, Foreground = p.WorkingSetMB > 500 ? AppBrush("StatusWarn") : AppBrush("TextSub"), Width = 90, TextAlignment = TextAlignment.Right }));
                if (p.IsProtectedSystem) sp.Children.Add(new TextBlock { Text = "   System", FontSize = 11, Foreground = AppBrush("TextDim"), VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(sp, 0);
                g.Children.Add(sp);

                if (!p.IsProtectedSystem)
                {
                    Button trimBtn = new Button { Style = AppStyle("FlatBtn"), Content = "Trim", Padding = new Thickness(11, 4.5, 11, 4.5), FontSize = 12 };
                    trimBtn.Click += delegate
                    {
                        int trimmed = 0;
                        for (int k = 0; k < p.Pids.Length; k++) if (NativeWin32.TrimProcessWorkingSet(p.Pids[k])) trimmed++;
                        SetToast("Trimmed working set on " + trimmed + " " + p.Name + " processes.", "Accent");
                        RefreshAllAsync();
                    };
                    Grid.SetColumn(trimBtn, 1);
                    g.Children.Add(trimBtn);
                }
                row.Child = g;
                _cleanerListPanel.Children.Add(row);
            }
        }

        // ============================================================ DISK SPACE ANALYZER

        private void BuildSpaceTargets()
        {
            _spaceTargetsPanel.Children.Clear();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                string root = d.Name;
                AddSpaceTargetBtn("Drive " + root.TrimEnd('\\'), root);
            }
            AddSpaceTargetBtn("User Profile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            string dl = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(dl)) AddSpaceTargetBtn("Downloads", dl);
        }

        private void AddSpaceTargetBtn(string label, string path)
        {
            Button b = new Button { Style = AppStyle("FlatBtn"), Content = label, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(11, 5.5, 11, 5.5) };
            b.Click += delegate { StartSpaceScan(path); };
            _spaceTargetsPanel.Children.Add(b);
        }

        private void StartSpaceScan(string path)
        {
            if (_spaceCts != null) _spaceCts.Cancel();
            CancellationTokenSource cts = new CancellationTokenSource();
            _spaceCts = cts;
            _spaceScanner = new DiskSpaceScanner();
            _spaceCurrentFolder = null;
            _spaceLargestMode = false;
            _spaceModeBtn.Visibility = Visibility.Collapsed;
            _spaceCrumbsPanel.Children.Clear();
            _spaceListPanel.Children.Clear();
            _spaceListPanel.Children.Add(new TextBlock { Text = "Scanning " + path + " ...", FontSize = 13, Foreground = AppBrush("Accent"), Margin = new Thickness(0, 12, 0, 0) });

            DispatcherTimer liveTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            liveTick.Tick += delegate
            {
                if (_spaceCts == cts && _spaceListPanel.Children.Count == 1 && _spaceListPanel.Children[0] is TextBlock)
                    ((TextBlock)_spaceListPanel.Children[0]).Text = string.Format("Scanning {0} — {1} files ({2})...",
                        path, _spaceScanner.FilesSoFar.ToString("N0"), DiskSpaceScanner.FormatBytes(_spaceScanner.BytesSoFar));
            };
            liveTick.Start();

            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                try { _spaceScanner.Scan(path, cts.Token); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = ex.Message; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    liveTick.Stop();
                    if (_spaceCts != cts || cts.IsCancellationRequested) return;
                    if (error != null || _spaceScanner.Root == null)
                    {
                        _spaceListPanel.Children.Clear();
                        _spaceListPanel.Children.Add(new TextBlock { Text = "Could not scan " + path + (error != null ? ": " + error : ""), Foreground = AppBrush("StatusBad") });
                        return;
                    }
                    ShowSpaceFolder(_spaceScanner.Root);
                }));
            });
        }

        private void ShowSpaceFolder(SpaceFolderNode folder)
        {
            _spaceCurrentFolder = folder;
            _spaceLargestMode = false;
            _spaceModeBtn.Visibility = Visibility.Visible;
            _spaceModeBtn.Content = "Largest Files (>50 MB)";
            RebuildSpaceBreadcrumbs(folder);

            _spaceListPanel.Children.Clear();
            long parentTotal = Math.Max(1, folder.Size);

            foreach (SpaceFolderNode child in folder.Children.Take(150))
            {
                SpaceFolderNode target = child;
                AddSpaceItemRow("\uE8B7", target.Name, target.Unreadable && target.Size == 0 ? "Needs Administrator to read" : target.Files.ToString("N0") + " files",
                    target.Size, (double)target.Size / parentTotal, target.FullPath, delegate { if (target.Size > 0) ShowSpaceFolder(target); });
            }

            string folderPath = folder.FullPath.TrimEnd('\\') + (folder.FullPath.Length <= 3 ? "\\" : "");
            foreach (SpaceBigFile bf in _spaceScanner.LargestFiles.Where(f => string.Equals(System.IO.Path.GetDirectoryName(f.Path), folderPath, StringComparison.OrdinalIgnoreCase)).Take(80))
            {
                SpaceBigFile file = bf;
                AddSpaceItemRow("\uE8A5", System.IO.Path.GetFileName(file.Path), file.Modified.ToString("d MMM yyyy"),
                    file.Size, (double)file.Size / parentTotal, file.Path, delegate { RevealInExplorer(file.Path); });
            }

            if (_spaceScroll != null) _spaceScroll.ScrollToTop();
            MotionFX.SlideFadeIn(_spaceListPanel, 0, 10.0, 170);
        }

        private void SwitchSpaceViewMode()
        {
            if (_spaceScanner == null || _spaceCurrentFolder == null) return;
            if (_spaceLargestMode) { ShowSpaceFolder(_spaceCurrentFolder); return; }
            _spaceLargestMode = true;
            _spaceModeBtn.Content = "Show Folders";
            _spaceListPanel.Children.Clear();

            string rootPrefix = _spaceCurrentFolder.FullPath.TrimEnd('\\') + "\\";
            long total = Math.Max(1, _spaceCurrentFolder.Size);
            List<SpaceBigFile> matches = _spaceScanner.LargestFiles
                .Where(f => f.Path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || string.Equals(System.IO.Path.GetDirectoryName(f.Path), _spaceCurrentFolder.FullPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                .Take(150).ToList();

            foreach (SpaceBigFile bf in matches)
            {
                SpaceBigFile file = bf;
                AddSpaceItemRow("\uE8A5", System.IO.Path.GetFileName(file.Path), System.IO.Path.GetDirectoryName(file.Path) + " · " + file.Modified.ToString("d MMM yyyy"),
                    file.Size, (double)file.Size / total, file.Path, delegate { RevealInExplorer(file.Path); });
            }
            if (matches.Count == 0)
                _spaceListPanel.Children.Add(new TextBlock { Text = "No files larger than 50 MB inside this folder.", Foreground = AppBrush("TextSub"), Margin = new Thickness(0, 12, 0, 0) });
            MotionFX.SlideFadeIn(_spaceListPanel, 0, 10.0, 170);
        }

        private void RebuildSpaceBreadcrumbs(SpaceFolderNode node)
        {
            _spaceCrumbsPanel.Children.Clear();
            List<SpaceFolderNode> chain = new List<SpaceFolderNode>();
            for (SpaceFolderNode n = node; n != null; n = n.Parent) chain.Insert(0, n);

            for (int i = 0; i < chain.Count; i++)
            {
                if (i > 0) _spaceCrumbsPanel.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)_root.FindResource("Icons"), FontSize = 9, Foreground = AppBrush("TextDim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1, 2, 0) });
                SpaceFolderNode target = chain[i];
                Button link = new Button { Style = AppStyle("LinkBtn"), Content = target.Name, Padding = new Thickness(4, 2, 4, 2) };
                link.Click += delegate { ShowSpaceFolder(target); };
                _spaceCrumbsPanel.Children.Add(link);
            }
        }

        private void AddSpaceItemRow(string glyph, string title, string sub, long bytes, double share, string fullPath, Action onClick)
        {
            Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 8, 4, 8) };
            row.MouseEnter += delegate { row.Background = AppBrush("BgRowHover"); };
            row.MouseLeave += delegate { row.Background = Brushes.Transparent; };

            DockPanel dp = new DockPanel();
            Button rev = new Button { Style = AppStyle("LinkBtn"), Content = "\uE8A7", FontFamily = (FontFamily)_root.FindResource("Icons"), FontSize = 12.5, ToolTip = "Show in File Explorer", Margin = new Thickness(8, 0, 0, 0) };
            rev.Click += delegate { RevealInExplorer(fullPath); };
            DockPanel.SetDock(rev, Dock.Right);
            dp.Children.Add(rev);

            TextBlock szTxt = Tabular(new TextBlock { Text = DiskSpaceScanner.FormatBytes(bytes), FontSize = 12.5, Width = 80, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(szTxt, Dock.Right);
            dp.Children.Add(szTxt);

            double clamped = Math.Max(0.0, Math.Min(1.0, share));
            Grid bar = new Grid { Width = 140, Height = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 12, 0) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clamped, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0 - clamped, GridUnitType.Star) });
            Border bgTrack = new Border { Background = BrushHex("#FF25252B"), CornerRadius = new CornerRadius(1.5) };
            Grid.SetColumnSpan(bgTrack, 2);
            bar.Children.Add(bgTrack);
            bar.Children.Add(new Border { Background = clamped > 0.45 ? AppBrush("StatusWarn") : AppBrush("Accent"), CornerRadius = new CornerRadius(1.5) });
            DockPanel.SetDock(bar, Dock.Right);
            dp.Children.Add(bar);

            Button mainArea = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = onClick != null ? Cursors.Hand : Cursors.Arrow, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(0) };
            mainArea.Template = PlainButtonTemplate();
            DockPanel inner = new DockPanel();
            TextBlock ico = new TextBlock { FontFamily = (FontFamily)_root.FindResource("Icons"), Text = glyph, FontSize = 14, Foreground = AppBrush("TextSub"), Width = 24, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(ico, Dock.Left);
            inner.Children.Add(ico);
            StackPanel labels = new StackPanel();
            labels.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            labels.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = AppBrush("TextSub"), TextTrimming = TextTrimming.CharacterEllipsis });
            inner.Children.Add(labels);
            mainArea.Content = inner;
            if (onClick != null) mainArea.Click += delegate { onClick(); };
            dp.Children.Add(mainArea);

            row.Child = dp;
            _spaceListPanel.Children.Add(row);
        }

        // ============================================================ SECURITY & BASELINE AUDIT

        private void RenderSecurityAndUndo(List<HistoryRecord> history)
        {
            _securityListPanel.Children.Clear();
            _securityListPanel.Children.Add(new TextBlock { Text = "WINDOWS SECURITY POSTURE", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = AppBrush("TextDim"), Margin = new Thickness(0, 0, 0, 6) });

            for (int i = 0; i < _securityChecks.Count; i++)
            {
                SecurityCheckItem c = _securityChecks[i];
                string dotKey = c.Severity == AuditSeverity.Good ? "StatusOk" : c.Severity == AuditSeverity.Warn ? "StatusWarn" : c.Severity == AuditSeverity.Bad ? "StatusBad" : "Accent";

                Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 9, 4, 9) };
                Grid g = TwoColGrid();
                StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
                left.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = AppBrush(dotKey), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 10, 0) });
                StackPanel sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = c.Title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
                sp.Children.Add(new TextBlock { Text = c.Detail, FontSize = 11.5, Foreground = AppBrush("TextSub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
                left.Children.Add(sp);
                Grid.SetColumn(left, 0);
                g.Children.Add(left);

                if (!string.IsNullOrEmpty(c.ActionTarget))
                {
                    SecurityCheckItem target = c;
                    Button link = new Button { Style = AppStyle("FlatBtn"), Content = target.ActionText ?? "Settings", Padding = new Thickness(10, 4.5, 10, 4.5), FontSize = 12 };
                    link.Click += delegate { TryOpenTarget(target.ActionTarget); };
                    Grid.SetColumn(link, 1);
                    g.Children.Add(link);
                }
                row.Child = g;
                _securityListPanel.Children.Add(row);
            }

            _securityListPanel.Children.Add(new TextBlock { Text = "SAVED BASELINE OVERRIDES (" + _store.Baselines.Count + ")", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = AppBrush("TextDim"), Margin = new Thickness(0, 18, 0, 6) });
            if (_store.Baselines.Count == 0)
            {
                _securityListPanel.Children.Add(new TextBlock { Text = "No active baseline overrides stored.", Foreground = AppBrush("TextSub"), FontSize = 12, Margin = new Thickness(4, 4, 0, 8) });
            }
            else
            {
                foreach (KeyValuePair<string, OptimizationBaseline> kv in _store.Baselines)
                {
                    string id = kv.Key;
                    OptimizationItem item = _catalog.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                    Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 8, 4, 8) };
                    Grid g = TwoColGrid();
                    StackPanel sp = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                    sp.Children.Add(new TextBlock { Text = item != null ? item.Title : id, FontWeight = FontWeights.SemiBold, FontSize = 13 });
                    sp.Children.Add(new TextBlock
                    {
                        Text = string.Format("{0}  ·  Reg:{1} Svc:{2} Pwr:{3} Tasks:{4} Fs:{5}",
                            kv.Value.CapturedAtUtc, kv.Value.RegistryItems.Count, kv.Value.ServiceItems.Count,
                            kv.Value.PowerItems.Count, kv.Value.TaskItems.Count, kv.Value.FsutilItems.Count),
                        FontFamily = new FontFamily("Consolas"), FontSize = 11, Foreground = AppBrush("TextSub"), Margin = new Thickness(0, 1, 0, 0)
                    });
                    Grid.SetColumn(sp, 0);
                    g.Children.Add(sp);
                    if (item != null)
                    {
                        Button undoBtn = new Button { Style = AppStyle("FlatBtn"), Content = "Undo", Padding = new Thickness(10, 4.5, 10, 4.5), FontSize = 12 };
                        undoBtn.Click += delegate
                        {
                            ActionOutcome r = _engine.Restore(item);
                            SetToast(r.Message, r.Success ? "StatusOk" : "StatusBad");
                            RefreshAllAsync();
                        };
                        Grid.SetColumn(undoBtn, 1);
                        g.Children.Add(undoBtn);
                    }
                    row.Child = g;
                    _securityListPanel.Children.Add(row);
                }
            }

            _securityListPanel.Children.Add(new TextBlock { Text = "AUDIT LOG", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = AppBrush("TextDim"), Margin = new Thickness(0, 18, 0, 6) });
            for (int i = 0; i < history.Count; i++)
            {
                HistoryRecord h = history[i];
                Border row = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 6, 4, 6) };
                row.Child = new TextBlock
                {
                    Text = string.Format("[{0}]  {1}  —  {2}:  {3}", h.TimestampUtc, h.Action, h.Title, h.Details),
                    FontFamily = new FontFamily("Consolas"), FontSize = 11,
                    Foreground = h.Success ? AppBrush("TextSub") : AppBrush("StatusBad"),
                    TextWrapping = TextWrapping.Wrap
                };
                _securityListPanel.Children.Add(row);
            }
        }

        // ============================================================ MODALS & ENGINE ACTIONS

        private void OpenModal(string title, string subtitle, List<string> previewLines, string okLabel, bool danger, Action onConfirm)
        {
            _modalTitle.Text = title;
            _modalText.Text = subtitle;
            _modalLines.Children.Clear();
            if (previewLines != null)
            {
                for (int i = 0; i < previewLines.Count; i++)
                {
                    Border line = new Border { BorderBrush = AppBrush("Hairline"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 7, 0, 7) };
                    line.Child = new TextBlock { Text = previewLines[i], FontSize = 12, Foreground = AppBrush("TextMain"), TextWrapping = TextWrapping.Wrap };
                    _modalLines.Children.Add(line);
                }
            }
            _modalProgress.Value = 0;
            _modalProgress.Visibility = Visibility.Collapsed;
            _modalBusy = false;
            _modalConfirmAction = onConfirm;
            _modalCancelBtn.Content = onConfirm == null ? "Close" : "Cancel";
            _modalCancelBtn.IsEnabled = true;
            _modalConfirmBtn.Visibility = (onConfirm != null && !danger) ? Visibility.Visible : Visibility.Collapsed;
            _modalDangerBtn.Visibility = (onConfirm != null && danger) ? Visibility.Visible : Visibility.Collapsed;
            _modalConfirmBtn.Content = okLabel ?? "Confirm";
            _modalDangerBtn.Content = okLabel ?? "Confirm";

            _modalLayer.Visibility = Visibility.Visible;
            MotionFX.SpringModalOpen(_modalLayer, _modalCard);
        }

        private void CloseModal()
        {
            if (_modalBusy) return;
            _modalLayer.Visibility = Visibility.Collapsed;
        }

        private void RunModalAction()
        {
            if (_modalBusy || _modalConfirmAction == null) return;
            Action act = _modalConfirmAction;
            _modalConfirmAction = null;
            act();
        }

        private void OnToggleOptimization(OptimizationItem item, bool wantOptimize, ToggleButton senderToggle)
        {
            if (_isBusy) return;
            if (item.RequiresAdmin && !NativeWin32.IsAdministrator())
            {
                if (senderToggle != null) senderToggle.IsChecked = !wantOptimize;
                OpenModal("Administrator Rights Needed",
                    "'" + item.Title + "' modifies machine settings requiring Administrator access. Relaunch as Administrator?",
                    new List<string> { item.Summary }, "Relaunch as Admin", false, OnRelaunchAdmin);
                return;
            }
            _isBusy = true;
            SetToast((wantOptimize ? "Applying " : "Restoring ") + item.Title + "...", "Accent");
            ThreadPool.QueueUserWorkItem(delegate
            {
                ActionOutcome outcome = wantOptimize ? _engine.Apply(item) : _engine.Restore(item);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isBusy = false;
                    SetToast(outcome.Message, outcome.Success ? "StatusOk" : "StatusBad");
                    RefreshAllAsync();
                }));
            });
        }

        private void AskApplyPreset(bool maximum)
        {
            if (_isBusy) return;
            bool isAdmin = NativeWin32.IsAdministrator();
            List<OptimizationItem> todo = _catalog.Where(item =>
                (maximum ? item.IncludeInMaximum : item.IncludeInRecommended) &&
                (!item.RequiresAdmin || isAdmin) &&
                (!_probeResults.ContainsKey(item.Id) || (_probeResults[item.Id].Status != OptimizationStatus.Optimized && _probeResults[item.Id].Status != OptimizationStatus.NotApplicable))).ToList();

            int needAdmin = isAdmin ? 0 : _catalog.Count(item =>
                (maximum ? item.IncludeInMaximum : item.IncludeInRecommended) && item.RequiresAdmin &&
                (!_probeResults.ContainsKey(item.Id) || (_probeResults[item.Id].Status != OptimizationStatus.Optimized && _probeResults[item.Id].Status != OptimizationStatus.NotApplicable)));

            if (todo.Count == 0 && needAdmin > 0)
            {
                OpenModal("Elevate for Remaining Tweaks",
                    needAdmin + " deep CPU/GPU/NIC/NTFS optimizations need Administrator access. Relaunch elevated now?",
                    null, "Relaunch as Admin", false, OnRelaunchAdmin);
                return;
            }
            if (todo.Count == 0)
            {
                OpenModal("Already Optimized", "Every setting in this preset is already active.", null, null, false, null);
                return;
            }

            List<string> lines = todo.Select(t => "• " + t.Title + (t.Impact == ApplyImpact.Reboot ? "  (Reboot)" : "")).ToList();
            string modeInTheWay = todo.Select(t => _probeResults.ContainsKey(t.Id) ? _probeResults[t.Id].OverridingPowerMode : null).FirstOrDefault(m => m != null);
            if (modeInTheWay != null) lines.Add("Windows power mode (plugged in): " + modeInTheWay + " -> Balanced, because it overrides these CPU tweaks. Undo puts it back.");
            if (needAdmin > 0) lines.Add("• Skipped: " + needAdmin + " tweaks require Administrator");

            OpenModal(
                maximum ? "Apply Maximum Preset (" + todo.Count + " tweaks)?" : "Apply Safe Preset (" + todo.Count + " tweaks)?",
                "Exact pre-change baselines are backed up before writing.",
                lines, "Apply " + todo.Count, false, delegate
                {
                    _modalBusy = true;
                    _modalProgress.Visibility = Visibility.Visible;
                    _modalConfirmBtn.Visibility = Visibility.Collapsed;
                    _modalCancelBtn.IsEnabled = false;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        int ok = 0, fail = 0;
                        List<string> doneLines = new List<string>();
                        for (int i = 0; i < todo.Count; i++)
                        {
                            OptimizationItem item = todo[i];
                            ActionOutcome res = _engine.Apply(item);
                            if (res.Success) { ok++; doneLines.Add("[OK] " + item.Title); }
                            else { fail++; doneLines.Add("[ERR] " + item.Title + ": " + res.Message); }
                            int pct = (int)Math.Round((i + 1) * 100.0 / todo.Count);
                            Dispatcher.BeginInvoke(new Action(delegate { _modalProgress.Value = pct; _modalText.Text = item.Title + " (" + pct + "%)"; }));
                        }
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _modalBusy = false;
                            _modalTitle.Text = "Complete — " + ok + " applied" + (fail > 0 ? ", " + fail + " failed" : "");
                            _modalText.Text = "Pre-change baselines saved cleanly.";
                            _modalLines.Children.Clear();
                            for (int i = 0; i < doneLines.Count; i++)
                                _modalLines.Children.Add(new TextBlock { Text = doneLines[i], FontSize = 12, Foreground = doneLines[i].StartsWith("[OK]") ? AppBrush("StatusOk") : AppBrush("StatusBad"), Margin = new Thickness(0, 2, 0, 2) });
                            _modalCancelBtn.Content = "Done";
                            _modalCancelBtn.IsEnabled = true;
                            RefreshAllAsync();
                        }));
                    });
                });
        }

        private void AskRevertAll()
        {
            if (_isBusy) return;
            BaselineStore store = _baselineService.LoadStore();
            if (store.Baselines.Count == 0)
            {
                OpenModal("Nothing to Revert", "No saved baseline overrides are currently active.", null, null, false, null);
                return;
            }
            List<OptimizationItem> items = _catalog.Where(c => store.Baselines.ContainsKey(c.Id)).ToList();
            List<string> lines = items.Select(c => "↩ Restore: " + c.Title).ToList();
            OpenModal("Revert " + items.Count + " Settings?",
                "Restores every setting modified by OptiToggle back to its saved pre-change baseline.",
                lines, "Revert All", true, delegate
                {
                    _modalBusy = true;
                    _modalProgress.Visibility = Visibility.Visible;
                    _modalDangerBtn.Visibility = Visibility.Collapsed;
                    _modalCancelBtn.IsEnabled = false;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        int ok = 0, fail = 0;
                        string lastError = "";
                        for (int i = 0; i < items.Count; i++)
                        {
                            ActionOutcome r = _engine.Restore(items[i]);
                            if (r.Success) ok++; else { fail++; lastError = r.Message; }
                            int pct = (int)Math.Round((i + 1) * 100.0 / Math.Max(1, items.Count));
                            Dispatcher.BeginInvoke(new Action(delegate { _modalProgress.Value = pct; }));
                        }
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _modalBusy = false;
                            CloseModal();
                            SetToast("Reverted " + ok + " settings to stock baseline" + (fail > 0 ? " (" + fail + " failed: " + lastError + ")" : "."), fail > 0 ? "StatusWarn" : "StatusOk");
                            RefreshAllAsync();
                        }));
                    });
                });
        }

        private void AskCleanSingleTarget(JunkTargetItem t)
        {
            string note = string.Equals(t.Id, "nv_dxcache", StringComparison.OrdinalIgnoreCase)
                ? "Clearing NVIDIA DXCache removes compiled shader caches; games recompile shaders cleanly once on next launch."
                : "Temporary files inside this folder will be deleted permanently. Reparse junctions are skipped.";
            OpenModal("Clean " + t.Name + "?",
                note + " (" + t.SizeMB.ToString("0.0", CultureInfo.InvariantCulture) + " MB across " + t.FileCount + " files)",
                new List<string> { t.Path }, "Delete Files", true, delegate
                {
                    ActionOutcome res = _engine.CleanJunkTarget(t);
                    CloseModal();
                    SetToast(res.Message, res.Success ? "StatusOk" : "StatusWarn");
                    RefreshAllAsync();
                });
        }

        private void AskCleanSafeRecommended()
        {
            bool admin = NativeWin32.IsAdministrator();
            List<JunkTargetItem> safe = _junkTargets.Where(t =>
                !string.Equals(t.Id, "nv_dxcache", StringComparison.OrdinalIgnoreCase) &&
                (!t.RequiresAdmin || admin) && t.FileCount > 0).ToList();
            if (safe.Count == 0)
            {
                OpenModal("Already Clean", "No temporary files ready to delete right now.", null, null, false, null);
                return;
            }
            double totalMb = safe.Sum(x => x.SizeMB);
            List<string> lines = safe.Select(x => string.Format(CultureInfo.InvariantCulture, "• {0} — {1:0.0} MB ({2} files)", x.Name, x.SizeMB, x.FileCount)).ToList();
            OpenModal(string.Format(CultureInfo.InvariantCulture, "Clean {0:0.0} MB of Safe Temp Files?", totalMb),
                "Deletes only temporary and crash files below. Personal folders and shader cache stay untouched.",
                lines, "Clean Now", true, delegate
                {
                    _modalBusy = true;
                    _modalProgress.Visibility = Visibility.Visible;
                    _modalDangerBtn.Visibility = Visibility.Collapsed;
                    _modalCancelBtn.IsEnabled = false;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        for (int i = 0; i < safe.Count; i++)
                        {
                            _engine.CleanJunkTarget(safe[i]);
                            int pct = (int)Math.Round((i + 1) * 100.0 / safe.Count);
                            Dispatcher.BeginInvoke(new Action(delegate { _modalProgress.Value = pct; }));
                        }
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _modalBusy = false;
                            CloseModal();
                            SetToast("Safe temporary file cleanup complete.", "StatusOk");
                            RefreshAllAsync();
                        }));
                    });
                });
        }

        private void OnExportProfile()
        {
            SaveFileDialog dlg = new SaveFileDialog { Filter = "JSON Profile (*.json)|*.json", FileName = "optitoggle-profile.json" };
            if (dlg.ShowDialog() == true)
            {
                List<string> enabled = _catalog.Where(c => _probeResults.ContainsKey(c.Id) && _probeResults[c.Id].Status == OptimizationStatus.Optimized).Select(c => c.Id).ToList();
                File.WriteAllText(dlg.FileName, new JavaScriptSerializer().Serialize(enabled));
                SetToast("Exported " + enabled.Count + " optimization IDs.", "StatusOk");
            }
        }

        private void OnImportProfile()
        {
            OpenFileDialog dlg = new OpenFileDialog { Filter = "JSON Profile (*.json)|*.json" };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    List<string> ids = new JavaScriptSerializer().Deserialize<List<string>>(File.ReadAllText(dlg.FileName));
                    if (ids == null) return;
                    HashSet<string> wanted = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
                    int ok = 0, fail = 0;
                    foreach (OptimizationItem c in _catalog.Where(x => wanted.Contains(x.Id)))
                        if (_engine.Apply(c).Success) ok++; else fail++;
                    SetToast("Imported profile: " + ok + " applied, " + fail + " skipped/failed.", "Accent");
                    RefreshAllAsync();
                }
                catch (Exception ex) { SetToast("Import failed: " + ex.Message, "StatusBad"); }
            }
        }

        private void OnTrimAllNonSystem()
        {
            int count = 0;
            for (int i = 0; i < _memProcesses.Count; i++)
            {
                ProcessMemItem p = _memProcesses[i];
                if (p.IsProtectedSystem) continue;
                for (int k = 0; k < p.Pids.Length; k++) if (NativeWin32.TrimProcessWorkingSet(p.Pids[k])) count++;
            }
            SetToast("Trimmed working sets across " + count + " background processes.", "Accent");
            RefreshAllAsync();
        }

        private void OnRelaunchAdmin()
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            if (NativeWin32.RelaunchAsAdmin(exe, "")) Application.Current.Shutdown();
        }

        private void OnCreateRestorePoint()
        {
            if (_isBusy) return;
            _isBusy = true;
            SetToast("Creating Windows System Restore Point...", "Accent");
            ThreadPool.QueueUserWorkItem(delegate
            {
                ActionOutcome res = _engine.CreateSystemRestorePoint("OptiToggle Snapshot (" + AuthorHandle + ")");
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isBusy = false;
                    SetToast(res.Message, res.Success ? "StatusOk" : "StatusWarn");
                }));
            });
        }

        private void OnRestartExplorer()
        {
            OpenModal("Restart Windows Explorer?",
                "Reloads taskbar and Explorer shell so UI policies update immediately.",
                null, "Restart Shell", false, delegate
                {
                    CloseModal();
                    NativeWin32.RestartExplorer();
                    SetToast("Windows Explorer restarted.", "StatusOk");
                });
        }

        private void SetToast(string msg, string dotKey)
        {
            _toastText.Text = msg;
            _toastDot.Fill = AppBrush(dotKey);
            MotionFX.SlideFadeIn(_toastBar, 0, 8.0, 160);
        }

        private static TextBlock Tabular(TextBlock tb) { Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular); return tb; }
        private static Grid TwoColGrid()
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            return g;
        }

        private static ControlTemplate PlainButtonTemplate()
        {
            ControlTemplate t = new ControlTemplate(typeof(Button));
            t.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            return t;
        }

        private static void TryOpenTarget(string target)
        {
            try
            {
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !System.IO.Path.IsPathRooted(target))
                    Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, target)) { UseShellExecute = true });
                else
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch { }
        }

        private static void RevealInExplorer(string path)
        {
            try
            {
                string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, "/select,\"" + path + "\"") { UseShellExecute = true });
            }
            catch { }
        }

        private static string ShortCpu(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Unknown CPU";
            string s = Regex.Replace(name, @"^\d+(?:th|st|nd|rd)\s+Gen\s+", "", RegexOptions.IgnoreCase);
            s = s.Replace("Intel(R) Core(TM) ", "").Replace("AMD ", "").Replace("(R)", "").Replace("(TM)", "");
            int withIdx = s.IndexOf(" with Radeon", StringComparison.OrdinalIgnoreCase);
            if (withIdx > 0) s = s.Substring(0, withIdx);
            return s.Trim();
        }
        private static string ShortGpu(string gpu)
        {
            if (string.IsNullOrEmpty(gpu)) return "Unknown GPU";
            return gpu.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon ", "Radeon ").Replace("Intel(R) ", "").Trim();
        }
        private static string BuildStorageSummary()
        {
            List<string> parts = new List<string>();
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    double freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:0.0} GB", d.Name.TrimEnd('\\'), freeGb));
                    if (parts.Count >= 3) break;
                }
            }
            catch { }
            return parts.Count > 0 ? string.Join("  ·  ", parts.ToArray()) + " free" : "No fixed drives";
        }
        private static string FormatImpact(ApplyImpact impact) { return impact == ApplyImpact.RestartExplorer ? "Restart Explorer" : impact == ApplyImpact.SignOut ? "Sign-out" : impact == ApplyImpact.Reboot ? "Reboot" : "Instant"; }

        private static SolidColorBrush BrushHex(string hex)
        {
            SolidColorBrush b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        private static BitmapSource LoadEmbeddedLogo()
        {
            try
            {
                Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("OptiToggle.logo.png");
                if (s != null)
                {
                    using (s)
                    {
                        BitmapImage bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.StreamSource = s;
                        bi.EndInit();
                        bi.Freeze();
                        return bi;
                    }
                }
                string fallback = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"assets\logo.png");
                if (File.Exists(fallback))
                {
                    BitmapImage bi = new BitmapImage(new Uri(fallback));
                    bi.Freeze();
                    return bi;
                }
            }
            catch { }
            return null;
        }
    }
}
