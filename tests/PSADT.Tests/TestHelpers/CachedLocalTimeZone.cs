using System;
using System.Reflection;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Moves this process's cached local time zone, as clearing the cache does once the machine's zone has changed, and
    /// puts the machine's own back when disposed of.
    /// </summary>
    /// <remarks>
    /// Only this process is affected, and the machine's settings are left alone. Every test using this belongs to
    /// <see cref="LocalTimeZoneCollection"/>, as the zone moves for the whole process.
    /// </remarks>
    internal sealed class CachedLocalTimeZone : IDisposable
    {
        /// <summary>
        /// Moves the cached local zone to the given one, until this is moved again or disposed of.
        /// </summary>
        /// <param name="zone">The zone local times are to be converted in.</param>
        /// <returns>What puts the machine's own zone back once disposed of.</returns>
        public static CachedLocalTimeZone Begin(TimeZoneInfo zone)
        {
            Set(zone);
            return new();
        }

        /// <summary>
        /// Moves the cached local zone again.
        /// </summary>
        /// <param name="zone">The zone local times are to be converted in from now on.</param>
        /// <exception cref="ObjectDisposedException">Thrown if the machine's zone has already been put back, which a move
        /// made afterwards would outlive.</exception>
        public void MoveTo(TimeZoneInfo zone)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Set(zone);
        }

        /// <summary>
        /// Puts the machine's own zone back, which clearing the cache does.
        /// </summary>
        public void Dispose()
        {
            disposed = true;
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
        /// Gets a zone twelve hours behind UTC, as far behind as any zone is.
        /// </summary>
        public static TimeZoneInfo Behind { get; } = TimeZoneInfo.CreateCustomTimeZone("PSADT.Tests.Behind", TimeSpan.FromHours(-12), "UTC-12", "UTC-12");

        /// <summary>
        /// Gets a zone fourteen hours ahead of UTC, as far ahead as any zone is, so that a time converted after moving here
        /// from <see cref="Behind"/> reads later than any time converted before.
        /// </summary>
        public static TimeZoneInfo Ahead { get; } = TimeZoneInfo.CreateCustomTimeZone("PSADT.Tests.Ahead", TimeSpan.FromHours(14), "UTC+14", "UTC+14");

        /// <summary>
        /// Whether the machine's own zone has been put back.
        /// </summary>
        private bool disposed;
    }
}
