using System;
using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    [CreateAssetMenu(fileName = "EnvironmentSchedule", menuName = "GoodCopBadCop/Environment Schedule")]
    public sealed class EnvironmentSchedule : ScriptableObject
    {
        [Serializable]
        public struct ScheduleEntry
        {
            [Tooltip("Applied at the start of the shift (morning/day look).")]
            public EnvironmentPreset preset;

            [Tooltip("Target look the environment progressively lerps toward as the shift's suspect lineup is processed. Leave empty to keep the day preset fixed for the whole shift.")]
            public EnvironmentPreset nightPreset;

            public bool rainEnabled;
        }

        [Serializable]
        public struct DayOverride
        {
            [Tooltip("Campaign day (1-based) this entry replaces the looping schedule for.")]
            [Min(1)] public int day;
            public ScheduleEntry entry;
        }

        [SerializeField] private CheckpointWeather checkpointWeather;
        public CheckpointWeather CheckpointWeather => checkpointWeather;

        [SerializeField] private ScheduleEntry[] dayLoop;

        [Tooltip("One-off looks for specific days (e.g. Day 5 Lamp Day). Checked before the loop, so the loop's repeats are unaffected.")]
        [SerializeField] private DayOverride[] dayOverrides;

        [Tooltip("Seconds it takes the environment to catch up to the current day/night target blend after each suspect is processed.")]
        [SerializeField, Min(0.01f)] private float dayNightBlendSeconds = 1.5f;

        public float DayNightBlendSeconds => dayNightBlendSeconds;

        public int Count => dayLoop != null ? dayLoop.Length : 0;

        private bool TryGetEntryForDay(int day, out ScheduleEntry entry)
        {
            int safeDay = Mathf.Max(1, day);

            if (dayOverrides != null)
            {
                foreach (DayOverride o in dayOverrides)
                {
                    if (o.day == safeDay && o.entry.preset != null)
                    {
                        entry = o.entry;
                        return true;
                    }
                }
            }

            if (dayLoop == null || dayLoop.Length == 0)
            {
                entry = default;
                return false;
            }

            entry = dayLoop[(safeDay - 1) % dayLoop.Length];
            return true;
        }

        public EnvironmentPreset GetPresetForDay(int day)
        {
            return TryGetEntryForDay(day, out ScheduleEntry entry) ? entry.preset : null;
        }

        public bool GetRainEnabledForDay(int day)
        {
            return TryGetEntryForDay(day, out ScheduleEntry entry) && entry.rainEnabled;
        }

        public EnvironmentPreset GetPresetAtLoopIndex(int index)
        {
            if (dayLoop == null || dayLoop.Length == 0)
            {
                return null;
            }

            int wrappedIndex = ((index % dayLoop.Length) + dayLoop.Length) % dayLoop.Length;
            return dayLoop[wrappedIndex].preset;
        }

        /// <summary>
        /// The environment preset the shift should be fully lerped to by the time the last
        /// suspect in the lineup has been processed. Returns null when the day has no night
        /// preset configured, in which case the day preset stays fixed for the whole shift.
        /// </summary>
        public EnvironmentPreset GetNightPresetForDay(int day)
        {
            return TryGetEntryForDay(day, out ScheduleEntry entry) ? entry.nightPreset : null;
        }

        public EnvironmentPreset GetNightPresetAtLoopIndex(int index)
        {
            if (dayLoop == null || dayLoop.Length == 0)
            {
                return null;
            }

            int wrappedIndex = ((index % dayLoop.Length) + dayLoop.Length) % dayLoop.Length;
            return dayLoop[wrappedIndex].nightPreset;
        }
    }

}
