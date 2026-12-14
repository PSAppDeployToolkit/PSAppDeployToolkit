using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.AccessControl;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PSADT.Utilities;
using Xunit;

namespace PSADT.Tests.Utilities
{
    /// <summary>
    /// Tests the registry helpers, against keys every Windows installation has.
    /// </summary>
    /// <remarks>
    /// Only the subkey tests write, to a scratch key of their own beneath
    /// <c language="text">HKCU\SOFTWARE\PSAppDeployToolkit.Tests</c> that each removes again. The last-write time
    /// is read through a native query because the framework does not expose it at all, and the path parser exists
    /// so a caller can hand over a key path in any of the spellings PowerShell produces - including the
    /// provider-qualified form, which is what <c language="powershell">Get-Item</c> hands back.
    /// </remarks>
    public sealed class RegistryUtilitiesTests
    {
        /// <summary>
        /// Verifies that the last-write time of a key that exists on every machine is a plausible past
        /// moment, rather than the zero value a failed query would leave behind.
        /// </summary>
        [Fact]
        public void GetRegistryKeyLastWriteTime_ReadsAPlausibleTime()
        {
            // Act
            DateTime lastWrite = RegistryUtilities.GetRegistryKeyLastWriteTime(CurrentVersionKeyPath);

            // Assert: after Windows existed, and not in the future
            Assert.True(lastWrite > new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Local), $"Unexpectedly early: {lastWrite.ToString(CultureInfo.InvariantCulture)}.");
            Assert.True(lastWrite <= DateTime.Now.AddMinutes(1), $"Unexpectedly late: {lastWrite.ToString(CultureInfo.InvariantCulture)}.");
        }

        /// <summary>
        /// Verifies that the handle overload agrees with the path overload, since the path form opens a
        /// handle and forwards to it and a divergence would be silent.
        /// </summary>
        [Fact]
        public void GetRegistryKeyLastWriteTime_AgreesBetweenItsOverloads()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(CurrentVersionSubKey);
            Assert.NotNull(key);
            using SafeRegistryHandle handle = key.Handle;

            // Act & Assert
            Assert.Equal(
                RegistryUtilities.GetRegistryKeyLastWriteTime(CurrentVersionKeyPath),
                RegistryUtilities.GetRegistryKeyLastWriteTime(handle));
        }

        /// <summary>
        /// Verifies that a key path is resolved through every hive spelling the parser accepts.
        /// </summary>
        /// <param name="keyPath">The key path, written one of the ways a caller might.</param>
        [Theory]
        [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion")]
        [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion")]
        [InlineData(@"Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion")]
        public void GetRegistryKeyForPath_ResolvesEveryHiveSpelling(string keyPath)
        {
            // Act
            using RegistryKey key = RegistryUtilities.GetRegistryKeyForPath(keyPath);

            // Assert
            Assert.NotNull(key.GetValue("CurrentVersion"));
        }

        /// <summary>
        /// Verifies that each hive is reachable by both its long and short name, since the two forms come
        /// from different places and a caller may use either.
        /// </summary>
        /// <param name="longName">The hive's full name.</param>
        /// <param name="shortName">The hive's abbreviated name.</param>
        /// <param name="subKey">A subkey that exists in that hive.</param>
        [Theory]
        [InlineData("HKEY_LOCAL_MACHINE", "HKLM", @"SOFTWARE\Microsoft")]
        [InlineData("HKEY_CURRENT_USER", "HKCU", "Environment")]
        [InlineData("HKEY_CLASSES_ROOT", "HKCR", ".txt")]
        [InlineData("HKEY_USERS", "HKU", ".DEFAULT")]
        public void GetRegistryKeyForPath_AcceptsBothHiveNames(string longName, string shortName, string subKey)
        {
            // Act
            using RegistryKey fromLong = RegistryUtilities.GetRegistryKeyForPath($@"{longName}\{subKey}");
            using RegistryKey fromShort = RegistryUtilities.GetRegistryKeyForPath($@"{shortName}\{subKey}");

            // Assert
            Assert.Equal(fromLong.Name, fromShort.Name, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a path naming no hive is reported as malformed rather than being searched for.
        /// </summary>
        /// <param name="keyPath">The malformed path.</param>
        [Theory]
        [InlineData("NoBackslashAtAll")]
        [InlineData("HKEY_LOCAL_MACHINE")]
        [InlineData("")]
        public void GetRegistryKeyForPath_ReportsAPathWithNoHive(string keyPath)
        {
            _ = Assert.Throws<FormatException>(() => RegistryUtilities.GetRegistryKeyForPath(keyPath));
        }

        /// <summary>
        /// Verifies that a hive nobody has is reported as malformed, naming what was asked for.
        /// </summary>
        [Fact]
        public void GetRegistryKeyForPath_ReportsAnUnknownHive()
        {
            // Act
            FormatException exception = Assert.Throws<FormatException>(static () => RegistryUtilities.GetRegistryKeyForPath(@"HKEY_MADE_UP\SOFTWARE"));

            // Assert
            Assert.Contains("HKEY_MADE_UP", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a key that is not there is reported as absent rather than returned as null, so a
        /// caller need not check.
        /// </summary>
        [Fact]
        public void GetRegistryKeyForPath_ReportsAKeyThatIsNotThere()
        {
            _ = Assert.Throws<InvalidOperationException>(static () => RegistryUtilities.GetRegistryKeyForPath(@"HKLM\SOFTWARE\PSAppDeployToolkit\NoSuchKeyForTesting"));
        }

        /// <summary>
        /// Verifies that a blank path is rejected as an absent argument when reading a write time.
        /// </summary>
        /// <param name="keyPath">The blank path to reject.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void GetRegistryKeyLastWriteTime_RejectsABlankPath(string keyPath)
        {
            _ = Assert.Throws<ArgumentException>(() => RegistryUtilities.GetRegistryKeyLastWriteTime(keyPath));
        }

        /// <summary>
        /// Verifies that a path with a hive and nothing else is reported as malformed when reading a write
        /// time, since there is no subkey to open.
        /// </summary>
        [Fact]
        public void GetRegistryKeyLastWriteTime_ReportsAPathWithNoSubKey()
        {
            _ = Assert.Throws<FormatException>(static () => RegistryUtilities.GetRegistryKeyLastWriteTime("HKEY_LOCAL_MACHINE"));
        }

        /// <summary>
        /// Verifies that every subkey of a key is listed, and nothing else.
        /// </summary>
        [Fact]
        public void GetSubKeyNames_ListsEverySubKey()
        {
            // Arrange
            string path = CreateScratchKey("Alpha", "Beta", "Gamma");
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path);
                Assert.NotNull(key);

                // Act
                string[] names = [.. RegistryUtilities.GetSubKeyNames(key)];

                // Assert
                Array.Sort(names, StringComparer.Ordinal);
                Assert.Equal(["Alpha", "Beta", "Gamma"], names, StringComparer.Ordinal);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that a key without subkeys lists none, rather than reporting the end as a failure.
        /// </summary>
        [Fact]
        public void GetSubKeyNames_ListsNothingForAKeyWithoutSubKeys()
        {
            // Arrange
            string path = CreateScratchKey();
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path);
                Assert.NotNull(key);

                // Act & Assert
                Assert.Empty(RegistryUtilities.GetSubKeyNames(key));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that subkeys removed part way through do not stop the enumeration, which is what made
        /// .NET Framework's own listing throw when another test host removed a file type mid-read.
        /// </summary>
        /// <remarks>
        /// The registry may return subkeys in any order, so whichever name comes first is the one kept.
        /// </remarks>
        [Fact]
        public void EnumerateSubKeyNames_KeepsGoingWhenSubKeysAreRemovedPartWay()
        {
            // Arrange
            string[] created = ["k0", "k1", "k2", "k3"];
            string path = CreateScratchKey(created);
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path, writable: true);
                Assert.NotNull(key);
                List<string> names = [];

                // Act: every other subkey goes once the first name has been read
                foreach (string name in RegistryUtilities.EnumerateSubKeyNames(key))
                {
                    if (names.Count is 0)
                    {
                        foreach (string other in created)
                        {
                            if (!other.Equals(name, StringComparison.Ordinal))
                            {
                                key.DeleteSubKey(other);
                            }
                        }
                    }
                    names.Add(name);
                }

                // Assert
                Assert.Contains(Assert.Single(names), created, StringComparer.Ordinal);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that a key the caller may not enumerate is reported, rather than read as having no more
        /// subkeys.
        /// </summary>
        [Fact]
        public void GetSubKeyNames_ReportsAKeyThatCannotBeEnumerated()
        {
            // Arrange
            string path = CreateScratchKey("Alpha");
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.Default, RegistryRights.QueryValues);
                Assert.NotNull(key);

                // Act & Assert
                _ = Assert.Throws<UnauthorizedAccessException>(() => RegistryUtilities.GetSubKeyNames(key));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that every value is listed, with the default value under an empty name.
        /// </summary>
        [Fact]
        public void GetValueNames_ListsEveryValue()
        {
            // Arrange
            string path = CreateScratchKey();
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path, writable: true);
                Assert.NotNull(key);
                key.SetValue(string.Empty, "default");
                key.SetValue("Alpha", "a");
                key.SetValue("Beta", 2);

                // Act
                string[] names = [.. RegistryUtilities.GetValueNames(key)];

                // Assert: in any order
                Array.Sort(names, StringComparer.Ordinal);
                Assert.Equal(["", "Alpha", "Beta"], names);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that a key without values lists none.
        /// </summary>
        [Fact]
        public void GetValueNames_ListsNothingForAKeyWithoutValues()
        {
            // Arrange
            string path = CreateScratchKey("Child");
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path);
                Assert.NotNull(key);

                // Act & Assert
                Assert.Empty(RegistryUtilities.GetValueNames(key));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that values removed part way through do not stop the enumeration.
        /// </summary>
        /// <remarks>The registry may return values in any order, so whichever name comes first is the one kept.</remarks>
        [Fact]
        public void EnumerateValueNames_KeepsGoingWhenValuesAreRemovedPartWay()
        {
            // Arrange
            string[] created = ["v0", "v1", "v2", "v3"];
            string path = CreateScratchKey();
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path, writable: true);
                Assert.NotNull(key);
                foreach (string name in created)
                {
                    key.SetValue(name, name);
                }
                List<string> names = [];

                // Act: every other value goes once the first name has been read
                foreach (string name in RegistryUtilities.EnumerateValueNames(key))
                {
                    if (names.Count is 0)
                    {
                        foreach (string other in created)
                        {
                            if (!other.Equals(name, StringComparison.Ordinal))
                            {
                                key.DeleteValue(other);
                            }
                        }
                    }
                    names.Add(name);
                }

                // Assert
                Assert.Contains(Assert.Single(names), created, StringComparer.Ordinal);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that a key the caller may not read values from is reported, rather than read as having none.
        /// </summary>
        [Fact]
        public void GetValueNames_ReportsAKeyThatCannotBeRead()
        {
            // Arrange
            string path = CreateScratchKey();
            try
            {
                using (RegistryKey? writable = Registry.CurrentUser.OpenSubKey(path, writable: true))
                {
                    Assert.NotNull(writable);
                    writable.SetValue("Alpha", "a");
                }
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.Default, RegistryRights.EnumerateSubKeys);
                Assert.NotNull(key);

                // Act & Assert
                _ = Assert.Throws<UnauthorizedAccessException>(() => RegistryUtilities.GetValueNames(key));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Verifies that a null key is refused when the value enumeration is asked for, not later when it is read.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void EnumerateValueNames_RefusesANullKeyStraightAway()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => RegistryUtilities.EnumerateValueNames(null!));
        }

        /// <summary>
        /// Verifies that a disposed key is refused rather than read as having no values.
        /// </summary>
        [Fact]
        public void GetValueNames_RefusesADisposedKey()
        {
            // Arrange
            RegistryKey? key = Registry.LocalMachine.OpenSubKey(CurrentVersionSubKey);
            Assert.NotNull(key);
            key.Dispose();

            // Act & Assert
            _ = Assert.Throws<ObjectDisposedException>(() => RegistryUtilities.GetValueNames(key));
        }

        /// <summary>
        /// Verifies that a null key is refused when the enumeration is asked for, not later when it is read.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void EnumerateSubKeyNames_RefusesANullKeyStraightAway()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => RegistryUtilities.EnumerateSubKeyNames(null!));
        }

        /// <summary>
        /// Verifies that a disposed key is refused rather than read as having no subkeys.
        /// </summary>
        [Fact]
        public void GetSubKeyNames_RefusesADisposedKey()
        {
            // Arrange
            RegistryKey? key = Registry.LocalMachine.OpenSubKey(CurrentVersionSubKey);
            Assert.NotNull(key);
            key.Dispose();

            // Act & Assert
            _ = Assert.Throws<ObjectDisposedException>(() => RegistryUtilities.GetSubKeyNames(key));
        }

        /// <summary>
        /// Creates a scratch key with the given subkeys beneath the tests' shared parent key.
        /// </summary>
        /// <param name="subKeyNames">The names of the subkeys to create.</param>
        /// <returns>The path of the scratch key beneath the current user's hive.</returns>
        private static string CreateScratchKey(params string[] subKeyNames)
        {
            string path = $@"{ScratchParentSubKey}\{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(path);
            foreach (string subKeyName in subKeyNames)
            {
                key.CreateSubKey(subKeyName).Dispose();
            }
            return path;
        }

        /// <summary>
        /// The provider-qualified path of a key present on every Windows installation.
        /// </summary>
        private const string CurrentVersionKeyPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";

        /// <summary>
        /// The same key, as a subkey path beneath the local machine hive.
        /// </summary>
        private const string CurrentVersionSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

        /// <summary>
        /// The parent of the scratch keys, which the PowerShell tests' registry keys share.
        /// </summary>
        private const string ScratchParentSubKey = @"SOFTWARE\PSAppDeployToolkit.Tests";
    }
}
