using System;
using System.Reflection;

namespace PSAppDeployToolkit.Tests.TestHelpers
{
    /// <summary>
    /// Moves this process's cached local time zone, as clearing the cache does once the machine's zone has changed, and
    /// puts the machine's own back when disposed of.
    /// </summary>
    /// <remarks>
    /// Only this process is affected, and the machine's settings are left alone. Every test using this belongs to
    /// <see cref="LocalTimeZoneCollection"/>, as the zone moves for the whole process. PSADT.Tests has the same harness.
    /// <see cref="DateTime.Now"/> still follows the machine's own zone, which Windows answers directly. Only conversions
    /// use the moved one.
    /// </remarks>
    public sealed class CachedLocalTimeZone : IDisposable
    {
        /// <summary>
        /// Moves the cached local zone to the given one, until this is disposed of.
        /// </summary>
        /// <param name="zone">The zone local times are to be converted in.</param>
        /// <returns>What puts the machine's own zone back once disposed of.</returns>
        public static CachedLocalTimeZone Begin(TimeZoneInfo zone)
        {
            Set(zone);
            return new();
        }

        /// <summary>
        /// Makes a zone 2:17 ahead of UTC that keeps daylight saving for a season around this month.
        /// </summary>
        /// <remarks>Its transitions are a month or more away, whichever clock reads the date. No machine keeps its
        /// offset.</remarks>
        /// <returns>The zone.</returns>
        public static TimeZoneInfo DaylightAroundNow()
        {
            // The season runs from the first of two months back to the first of two months on.
            int month = DateTime.UtcNow.Month;
            return Daylight("PSAppDeployToolkit.Tests.DaylightAroundNow", new TimeSpan(2, 17, 0), ((month + 9) % 12) + 1, ((month + 1) % 12) + 1);
        }

        /// <summary>
        /// Puts the machine's own zone back, which clearing the cache does.
        /// </summary>
        public void Dispose()
        {
            TimeZoneInfo.ClearCachedData();
        }

        /// <summary>
        /// Replaces the zone this process has cached as its local one.
        /// </summary>
        /// <param name="zone">The zone to cache in its place.</param>
        /// <exception cref="InvalidOperationException">Thrown if the framework no longer keeps the cache where this looks for it.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The cache is private to the framework, and moving it is the one way to change the local zone without changing the machine's.")]
        private static void Set(TimeZoneInfo zone)
        {
            // The field holding it is named differently on .NET Framework.
            object cachedData = typeof(TimeZoneInfo).GetField("s_cachedData", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) ?? throw new InvalidOperationException("The time zone cache could not be found.");
            FieldInfo localTimeZone = cachedData.GetType().GetField("_localTimeZone", BindingFlags.Instance | BindingFlags.NonPublic) ?? cachedData.GetType().GetField("m_localTimeZone", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("The cached local time zone could not be found.");
            localTimeZone.SetValue(cachedData, zone);
        }

        /// <summary>
        /// Makes a zone that keeps an hour of daylight saving between the given months.
        /// </summary>
        /// <param name="id">The zone's identifier.</param>
        /// <param name="baseUtcOffset">The zone's offset from UTC outside daylight saving.</param>
        /// <param name="startMonth">The month daylight saving starts, on its first day.</param>
        /// <param name="endMonth">The month daylight saving ends, on its first day.</param>
        /// <returns>The zone.</returns>
        private static TimeZoneInfo Daylight(string id, TimeSpan baseUtcOffset, int startMonth, int endMonth)
        {
            TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date,
                DateTime.MaxValue.Date,
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), startMonth, 1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), endMonth, 1));
            return TimeZoneInfo.CreateCustomTimeZone(id, baseUtcOffset, id, id, id, [rule]);
        }

        /// <summary>
        /// Gets a zone ten hours ahead of UTC that keeps daylight saving from April to October.
        /// </summary>
        public static TimeZoneInfo NorthernDaylight { get; } = Daylight("PSAppDeployToolkit.Tests.NorthernDaylight", TimeSpan.FromHours(10), 4, 10);

        /// <summary>
        /// Gets a zone two hours and seventeen minutes ahead of UTC, an offset no machine keeps.
        /// </summary>
        public static TimeZoneInfo Offbeat { get; } = TimeZoneInfo.CreateCustomTimeZone("PSAppDeployToolkit.Tests.Offbeat", new TimeSpan(2, 17, 0), "PSAppDeployToolkit.Tests.Offbeat", "PSAppDeployToolkit.Tests.Offbeat");
    }
}
