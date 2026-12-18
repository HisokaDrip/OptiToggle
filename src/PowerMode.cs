using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace OptiToggle
{
    /// <summary>
    /// The Windows power mode (Settings > System > Power). A mode sits on top of the Balanced plan and replaces the plan's
    /// value for every setting it defines, so Best performance can park cores that the plan keeps awake.
    /// </summary>
    public static class PowerMode
    {
        public static readonly Guid Balanced = Guid.Empty;
        public static readonly Guid BestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
        private static readonly Guid BetterPerformance = new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f");
        private static readonly Guid BestEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private const string BalancedPlan = "381b4222-f694-41f0-9685-ff5bb260df2e";
        private const string UserSchemes = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
        private const string SettingDefaults = @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\";

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public uint BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveOverlayScheme(Guid overlay);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);

        // Everything that reaches Windows is replaceable, so the unit tests never touch the real power settings.
        public static Func<Guid> ReadPluggedIn = ReadPluggedInFromWindows;
        public static Action<Guid> Write = WriteToWindows;
        public static Func<bool> OnBattery = IsOnBattery;
        public static Func<Guid, PowerSettingSpec, int> ReadModeValue = ReadModeValueFromWindows;

        /// <summary>The plugged-in mode that overrides the plan right now. Windows only uses modes with the Balanced plan.</summary>
        public static Guid InForce(string activePlanGuid)
        {
            return string.Equals(activePlanGuid, BalancedPlan, StringComparison.OrdinalIgnoreCase) ? ReadPluggedIn() : Balanced;
        }

        /// <summary>True when the mode has its own value for this setting and it differs from the optimized one.</summary>
        public static bool Overrides(Guid mode, PowerSettingSpec spec)
        {
            if (mode == Balanced) return false;
            int own = ReadModeValue(mode, spec);
            return own >= 0 && own != spec.TargetAcValue;
        }

        public static string Name(Guid mode)
        {
            if (mode == Balanced) return "Balanced";
            if (mode == BestPerformance) return "Best performance";
            if (mode == BetterPerformance) return "Better performance";
            if (mode == BestEfficiency) return "Best power efficiency";
            return "Custom";
        }

        private static Guid ReadPluggedInFromWindows()
        {
            bool existed;
            Guid mode;
            string saved = SystemProbe.ReadRegistryValueAsString("HKLM", UserSchemes, "ActiveOverlayAcPowerScheme", "String", out existed);
            if (existed && Guid.TryParse(saved, out mode)) return mode;
            return PowerGetEffectiveOverlayScheme(out mode) == 0 ? mode : Balanced;
        }

        private static void WriteToWindows(Guid mode)
        {
            uint error = PowerSetActiveOverlayScheme(mode);
            if (error != 0) throw new InvalidOperationException("Windows refused the power mode change (error " + error + ").");
        }

        private static bool IsOnBattery()
        {
            SYSTEM_POWER_STATUS status;
            return GetSystemPowerStatus(out status) && status.ACLineStatus == 0;
        }

        /// <summary>The plugged-in value the mode itself sets, or -1 when it leaves the setting to the plan.</summary>
        private static int ReadModeValueFromWindows(Guid mode, PowerSettingSpec spec)
        {
            // Asked about a setting the mode doesn't define, the API returns a default. Only the registry tells them apart.
            string shipped = SettingDefaults + spec.SubgroupGuid + "\\" + spec.SettingGuid + @"\DefaultPowerSchemeValues\" + mode;
            int own = ReadDword(UserSchemes + "\\" + mode + "\\" + spec.SubgroupGuid + "\\" + spec.SettingGuid, "ACSettingIndex");
            if (own < 0) own = ReadDword(shipped, "ProvAcSettingIndex");
            if (own < 0) own = ReadDword(shipped, "AcSettingIndex");
            if (own < 0) return -1;

            Guid subgroup = new Guid(spec.SubgroupGuid), setting = new Guid(spec.SettingGuid);
            uint live;
            return PowerReadACValueIndex(IntPtr.Zero, ref mode, ref subgroup, ref setting, out live) == 0 ? (int)live : own;
        }

        private static int ReadDword(string subKey, string valueName)
        {
            bool existed;
            int value;
            string raw = SystemProbe.ReadRegistryValueAsString("HKLM", subKey, valueName, "DWord", out existed);
            return existed && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : -1;
        }
    }
}