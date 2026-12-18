using System;
using System.Collections.Generic;

namespace OptiToggle
{
    public enum TweakCategory
    {
        GamingGpu = 0,
        CpuPower = 1,
        MemoryStorage = 2,
        NetworkLatency = 3,
        UiDesktop = 4,
        PrivacyTelemetry = 5,
        AdvancedCaution = 6
    }

    public enum ApplyImpact
    {
        Instant = 0,
        RestartExplorer = 1,
        SignOut = 2,
        Reboot = 3
    }

    public enum RiskLevel
    {
        Safe = 0,
        Moderate = 1,
        Caution = 2
    }

    public enum OptimizationStatus
    {
        Default = 0,
        Optimized = 1,
        Partial = 2,
        Error = 3,
        NotApplicable = 4
    }

    public class RegistryActionSpec
    {
        public string Hive { get; set; }        // "HKCU" or "HKLM"
        public string SubKey { get; set; }
        public string ValueName { get; set; }
        public string ValueKind { get; set; }   // "DWord", "String", "QWord", "Binary"
        public string OptimizedValue { get; set; }
        public string DefaultValue { get; set; } // null means default is value absent
        public bool DefaultExists { get; set; }

        public RegistryActionSpec()
        {
            Hive = "HKCU";
            ValueKind = "DWord";
            DefaultExists = false;
        }

        public string UniqueKey()
        {
            return Hive + "\\" + SubKey + "\\" + (ValueName ?? "(Default)");
        }
    }

    public class ServiceActionSpec
    {
        public string ServiceName { get; set; }
        public string TargetStartMode { get; set; }  // "Disabled", "Manual", "Automatic"
        public string DefaultStartMode { get; set; }
        public bool StopServiceWhenDisabling { get; set; }

        public ServiceActionSpec()
        {
            TargetStartMode = "Disabled";
            DefaultStartMode = "Automatic";
            StopServiceWhenDisabling = true;
        }
    }

    public class PowerSettingSpec
    {
        public string SubgroupGuid { get; set; }
        public string SettingGuid { get; set; }
        public int TargetAcValue { get; set; }
        public int DefaultAcValue { get; set; }
        public bool SetAcOnly { get; set; }
        public int TargetDcValue { get; set; }
        public int DefaultDcValue { get; set; }

        public PowerSettingSpec()
        {
            SetAcOnly = true;
        }

        public string UniqueKey()
        {
            return SubgroupGuid + "\\" + SettingGuid;
        }
    }

    public class ScheduledTaskSpec
    {
        public string FullTaskPath { get; set; } // e.g. \Microsoft\Windows\Customer Experience Improvement Program\Consolidator
        public bool DisableTarget { get; set; }

        public ScheduledTaskSpec()
        {
            DisableTarget = true;
        }
    }

    public class FsutilBehaviorSpec
    {
        public string BehaviorKey { get; set; } // "disablelastaccess" or "disable8dot3"
        public int TargetMode { get; set; }
        public int DefaultMode { get; set; }

        public FsutilBehaviorSpec()
        {
            BehaviorKey = "disablelastaccess";
            TargetMode = 1;
            DefaultMode = 2;
        }
    }

    public class NicTcpNoDelaySpec
    {
        public bool EnableTcpNoDelay { get; set; }

        public NicTcpNoDelaySpec()
        {
            EnableTcpNoDelay = true;
        }
    }

    public class UltimatePowerPlanSpec
    {
        public string UltimateTemplateGuid { get; set; }
        public string BalancedGuid { get; set; }

        public UltimatePowerPlanSpec()
        {
            UltimateTemplateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
            BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
        }
    }

    public class OptimizationItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public TweakCategory Category { get; set; }
        public string Summary { get; set; }
        public string WhyItHelps { get; set; }
        public ApplyImpact Impact { get; set; }
        public RiskLevel Risk { get; set; }
        public bool RequiresAdmin { get; set; }
        public bool IncludeInRecommended { get; set; }
        public bool IncludeInMaximum { get; set; }

        public List<RegistryActionSpec> RegistryActions { get; set; }
        public List<ServiceActionSpec> ServiceActions { get; set; }
        public List<PowerSettingSpec> PowerActions { get; set; }
        public List<ScheduledTaskSpec> TaskActions { get; set; }
        public List<FsutilBehaviorSpec> FsutilActions { get; set; }
        public UltimatePowerPlanSpec UltimatePowerAction { get; set; }
        public NicTcpNoDelaySpec NicTcpAction { get; set; }

        public OptimizationItem()
        {
            RegistryActions = new List<RegistryActionSpec>();
            ServiceActions = new List<ServiceActionSpec>();
            PowerActions = new List<PowerSettingSpec>();
            TaskActions = new List<ScheduledTaskSpec>();
            FsutilActions = new List<FsutilBehaviorSpec>();
        }
    }

    public class OptimizationProbeResult
    {
        public string Id { get; set; }
        public OptimizationStatus Status { get; set; }
        public bool HasSavedBaseline { get; set; }
        public string LiveSummary { get; set; }
        public string BaselineSummary { get; set; }
        public string OverridingPowerMode { get; set; } // name of the Windows power mode that cancels this tweak, or null
        public List<string> DetailLines { get; set; }
        public string ErrorMessage { get; set; }

        public OptimizationProbeResult()
        {
            DetailLines = new List<string>();
        }
    }

    public class RegistryBaseline
    {
        public string Key { get; set; }
        public string Hive { get; set; }
        public string SubKey { get; set; }
        public string ValueName { get; set; }
        public string ValueKind { get; set; }
        public bool Existed { get; set; }
        public string OriginalValue { get; set; }
    }

    public class ServiceBaseline
    {
        public string ServiceName { get; set; }
        public string OriginalStartMode { get; set; }
        public bool WasRunning { get; set; }
    }

    public class PowerBaseline
    {
        public string Key { get; set; }
        public string SchemeGuid { get; set; }
        public string SubgroupGuid { get; set; }
        public string SettingGuid { get; set; }
        public int OriginalAcValue { get; set; }
        public int OriginalDcValue { get; set; }
    }

    public class TaskBaseline
    {
        public string FullTaskPath { get; set; }
        public bool WasEnabled { get; set; }
    }

    public class FsutilBaseline
    {
        public string BehaviorKey { get; set; }
        public int OriginalMode { get; set; }
    }

    public class PowerPlanBaseline
    {
        public string OriginalActiveSchemeGuid { get; set; }
        public string CreatedUltimateSchemeGuid { get; set; }
    }

    public class OptimizationBaseline
    {
        public string OptimizationId { get; set; }
        public string CapturedAtUtc { get; set; }
        public List<RegistryBaseline> RegistryItems { get; set; }
        public List<ServiceBaseline> ServiceItems { get; set; }
        public List<PowerBaseline> PowerItems { get; set; }
        public List<TaskBaseline> TaskItems { get; set; }
        public List<FsutilBaseline> FsutilItems { get; set; }
        public PowerPlanBaseline PowerPlanItem { get; set; }
        public string OriginalPowerModeGuid { get; set; } // set only when this tweak moved the Windows power mode out of its way

        public OptimizationBaseline()
        {
            RegistryItems = new List<RegistryBaseline>();
            ServiceItems = new List<ServiceBaseline>();
            PowerItems = new List<PowerBaseline>();
            TaskItems = new List<TaskBaseline>();
            FsutilItems = new List<FsutilBaseline>();
        }
    }

    public class BaselineStore
    {
        public int Version { get; set; }
        public Dictionary<string, OptimizationBaseline> Baselines { get; set; }

        public BaselineStore()
        {
            Version = 1;
            Baselines = new Dictionary<string, OptimizationBaseline>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class HistoryRecord
    {
        public string TimestampUtc { get; set; }
        public string OptimizationId { get; set; }
        public string Title { get; set; }
        public string Action { get; set; } // "Applied", "Restored", "Failed", "Cleanup", "StartupToggle"
        public bool Success { get; set; }
        public string Details { get; set; }
    }

    public class StartupAppItem
    {
        public string Name { get; set; }
        public string Hive { get; set; }          // "HKCU" or "HKLM"
        public string RunSubKey { get; set; }     // Run or Run32
        public string ApprovedSubKey { get; set; }
        public string Command { get; set; }
        public bool IsEnabled { get; set; }
        public bool RequiresAdmin { get; set; }
    }

    public class ProcessMemItem
    {
        public string Name { get; set; }
        public int ProcessCount { get; set; }
        public double WorkingSetMB { get; set; }
        public int[] Pids { get; set; }
        public bool IsProtectedSystem { get; set; }
        public bool IsFrozen { get; set; }
    }

    public class JunkTargetItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public double SizeMB { get; set; }
        public int FileCount { get; set; }
        public bool RequiresAdmin { get; set; }
        public string Description { get; set; }
    }

    public class SystemSnapshot
    {
        public string OsCaption { get; set; }
        public string OsBuild { get; set; }
        public string CpuName { get; set; }
        public int Cores { get; set; }
        public int Threads { get; set; }
        public string GpuSummary { get; set; }
        public double TotalRamGB { get; set; }
        public double FreeRamGB { get; set; }
        public double UsedRamGB { get; set; }
        public double CommitLimitGB { get; set; }
        public double CommitUsedGB { get; set; }
        public double CommitFreeGB { get; set; }
        public string PagefileSummary { get; set; }
        public bool CommitHealthy { get; set; }
        public double DiskCFreeGB { get; set; }
        public double DiskDFreeGB { get; set; }
        public string ActivePowerPlan { get; set; }
        public bool HvciRunning { get; set; }
        public bool IsAdmin { get; set; }
        public double TimerResMs { get; set; }
        public double StandbyRamGB { get; set; }
    }
}
