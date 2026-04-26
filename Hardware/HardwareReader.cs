using LibreHardwareMonitor.Hardware;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace PcMonitor.Hardware
{
    public sealed class HardwareReader : IDisposable
    {
        private const int NoPriority = -1;

        private readonly Computer _computer;
        private IHardware _cpu;
        private bool _disposed;

        // Cached values populated by Refresh(), read by getters.
        private float? _temperature;
        private float? _usage;
        private float? _packagePower;
        private float _averageFrequency = 800f;

        public HardwareReader()
        {
            _computer = new Computer { IsCpuEnabled = true };
            _computer.Open();

            foreach (var hw in _computer.Hardware)
            {
                if (hw.HardwareType == HardwareType.Cpu)
                {
                    _cpu = hw;
                    break;
                }
            }
        }

        // Call once per tick before reading any values.
        // Performs a single hw.Update() and reads all sensors in one pass.
        public void Refresh()
        {
            if (_cpu == null || _disposed)
                return;

            UpdateHardware();

            _temperature = null;
            _usage = null;
            _packagePower = null;

            int temperaturePriority = NoPriority;
            int usagePriority = NoPriority;
            int powerPriority = NoPriority;
            int fallbackAverageClockPriority = NoPriority;

            float? fallbackAverageClock = null;
            float effectiveFreqSum = 0f;
            int effectiveFreqCount = 0;
            float standardFreqSum = 0f;
            int standardFreqCount = 0;

            ReadSensors(
                _cpu.Sensors,
                ref effectiveFreqSum,
                ref effectiveFreqCount,
                ref standardFreqSum,
                ref standardFreqCount,
                ref fallbackAverageClock,
                ref fallbackAverageClockPriority,
                ref temperaturePriority,
                ref usagePriority,
                ref powerPriority);

            if (_cpu.SubHardware != null)
            {
                foreach (var sub in _cpu.SubHardware)
                {
                    ReadSensors(
                        sub.Sensors,
                        ref effectiveFreqSum,
                        ref effectiveFreqCount,
                        ref standardFreqSum,
                        ref standardFreqCount,
                        ref fallbackAverageClock,
                        ref fallbackAverageClockPriority,
                        ref temperaturePriority,
                        ref usagePriority,
                        ref powerPriority);
                }
            }

            if (effectiveFreqCount > 0)
                _averageFrequency = effectiveFreqSum / effectiveFreqCount;
            else if (standardFreqCount > 0)
                _averageFrequency = standardFreqSum / standardFreqCount;
            else if (fallbackAverageClock != null)
                _averageFrequency = fallbackAverageClock.Value;
        }

        // ===============================
        // CPU info (no Update: call Refresh first)
        // ===============================
        public string GetCpuName() => _cpu?.Name ?? "Unknown CPU";

        public int GetCoreCount()
        {
            if (_cpu == null || _disposed)
                return 0;

            var coreNumbers = new HashSet<int>();
            CollectDistinctCoreNumbers(_cpu.Sensors, coreNumbers);

            if (_cpu.SubHardware != null)
            {
                foreach (var sub in _cpu.SubHardware)
                    CollectDistinctCoreNumbers(sub.Sensors, coreNumbers);
            }

            return coreNumbers.Count;
        }

        // ===============================
        // Cached reads: call Refresh() before these each tick
        // ===============================
        public float? GetCpuTemperature() => _temperature;
        public float? GetCpuUsage() => _usage;
        public float? GetCpuPackagePower() => _packagePower;
        public float GetCpuAverageFrequency() => _averageFrequency;

        private void UpdateHardware()
        {
            _cpu.Update();

            if (_cpu.SubHardware == null)
                return;

            foreach (var sub in _cpu.SubHardware)
                sub.Update();
        }

        private void ReadSensors(
            ISensor[] sensors,
            ref float effectiveFreqSum,
            ref int effectiveFreqCount,
            ref float standardFreqSum,
            ref int standardFreqCount,
            ref float? fallbackAverageClock,
            ref int fallbackAverageClockPriority,
            ref int temperaturePriority,
            ref int usagePriority,
            ref int powerPriority)
        {
            foreach (var sensor in sensors)
            {
                if (sensor.Value == null)
                    continue;

                float value = sensor.Value.Value;

                switch (sensor.SensorType)
                {
                    case SensorType.Temperature:
                        int nextTemperaturePriority = GetTemperaturePriority(sensor.Name);
                        if (nextTemperaturePriority > temperaturePriority)
                        {
                            _temperature = value;
                            temperaturePriority = nextTemperaturePriority;
                        }
                        break;

                    case SensorType.Load:
                        int nextUsagePriority = GetUsagePriority(sensor.Name);
                        if (nextUsagePriority > usagePriority)
                        {
                            _usage = value;
                            usagePriority = nextUsagePriority;
                        }
                        break;

                    case SensorType.Power:
                        int nextPowerPriority = GetPowerPriority(sensor.Name);
                        if (nextPowerPriority > powerPriority)
                        {
                            _packagePower = value;
                            powerPriority = nextPowerPriority;
                        }
                        break;

                    case SensorType.Clock:
                        if (value <= 0)
                            break;

                        if (TryGetCoreNumber(sensor.Name, out _))
                        {
                            if (ContainsIgnoreCase(sensor.Name, "Effective"))
                            {
                                effectiveFreqSum += value;
                                effectiveFreqCount++;
                            }
                            else
                            {
                                standardFreqSum += value;
                                standardFreqCount++;
                            }
                            break;
                        }

                        int nextAverageClockPriority = GetAverageClockPriority(sensor.Name);
                        if (nextAverageClockPriority > fallbackAverageClockPriority)
                        {
                            fallbackAverageClock = value;
                            fallbackAverageClockPriority = nextAverageClockPriority;
                        }
                        break;
                }
            }
        }

        private static void CollectDistinctCoreNumbers(ISensor[] sensors, ISet<int> coreNumbers)
        {
            foreach (var sensor in sensors)
            {
                if ((sensor.SensorType == SensorType.Load || sensor.SensorType == SensorType.Clock) &&
                    TryGetCoreNumber(sensor.Name, out var coreNumber))
                {
                    coreNumbers.Add(coreNumber);
                }
            }
        }

        private static bool ContainsIgnoreCase(string text, string value)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            return text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool EqualsIgnoreCase(string text, string value)
        {
            return string.Equals(text, value, StringComparison.OrdinalIgnoreCase);
        }

        private static int GetTemperaturePriority(string sensorName)
        {
            if (EqualsIgnoreCase(sensorName, "CPU Package"))
                return 400;

            if (ContainsIgnoreCase(sensorName, "Tctl/Tdie"))
                return 350;

            if (ContainsIgnoreCase(sensorName, "Package"))
                return 300;

            if (ContainsIgnoreCase(sensorName, "Core Max"))
                return 200;

            return NoPriority;
        }

        private static int GetUsagePriority(string sensorName)
        {
            if (EqualsIgnoreCase(sensorName, "CPU Total"))
                return 200;

            if (EqualsIgnoreCase(sensorName, "Total"))
                return 150;

            if (ContainsIgnoreCase(sensorName, "Total"))
                return 100;

            return NoPriority;
        }

        private static int GetPowerPriority(string sensorName)
        {
            if (EqualsIgnoreCase(sensorName, "CPU Package"))
                return 300;

            if (ContainsIgnoreCase(sensorName, "Package"))
                return 200;

            return NoPriority;
        }

        private static int GetAverageClockPriority(string sensorName)
        {
            if (ContainsIgnoreCase(sensorName, "Average Effective"))
                return 300;

            if (ContainsIgnoreCase(sensorName, "Average Clock"))
                return 250;

            if (ContainsIgnoreCase(sensorName, "Average"))
                return 200;

            return NoPriority;
        }

        private static bool TryGetCoreNumber(string sensorName, out int coreNumber)
        {
            coreNumber = -1;

            if (string.IsNullOrEmpty(sensorName))
                return false;

            const string marker = "Core #";
            int markerIndex = sensorName.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIndex < 0)
                return false;

            int start = markerIndex + marker.Length;
            int end = start;
            while (end < sensorName.Length && char.IsDigit(sensorName[end]))
                end++;

            if (end == start)
                return false;

            return int.TryParse(
                sensorName.Substring(start, end - start),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out coreNumber);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                _computer.Close();
            }
            catch
            {
                // Best effort during shutdown.
            }
        }
    }
}
