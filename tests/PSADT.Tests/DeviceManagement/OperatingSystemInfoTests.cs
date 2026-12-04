using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PSADT.DeviceManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32.System.SystemInformation;
using Xunit;

namespace PSADT.Tests.DeviceManagement
{
    /// <summary>
    /// Tests what the machine reports about the operating system it is running.
    /// </summary>
    /// <remarks>
    /// The registry is the oracle here, not <see cref="Environment.OSVersion"/>. That property is backed
    /// by <c language="csharp">GetVersionEx</c>, which the application compatibility shims rewrite for a process whose
    /// manifest does not declare support for the running release: under .NET Framework it reports major
    /// version 6 on a Windows 10 or 11 machine. Reading the version through the runtime library instead is
    /// exactly why this type exists, so testing it against the shimmed value would assert the opposite of
    /// what the type is for.
    /// </remarks>
    [Collection(NativeExportHookCollection.Name)]
    public sealed class OperatingSystemInfoTests
    {
        /// <summary>
        /// Verifies that the reported version matches the one the machine records for itself.
        /// </summary>
        [Fact]
        public void Version_MatchesWhatTheMachineRecords()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
            Assert.NotNull(key);

            // Act
            Version reported = OperatingSystemInfo.Current.Version;

            // Assert
            Assert.Equal(key.GetValue("CurrentMajorVersionNumber"), reported.Major);
            Assert.Equal(key.GetValue("CurrentMinorVersionNumber"), reported.Minor);
            Assert.Equal(key.GetValue("CurrentBuildNumber") as string, reported.Build.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Verifies that the revision is the update build revision recorded in the registry, which the
        /// framework's own version does not carry.
        /// </summary>
        [Fact]
        public void Version_RevisionIsTheUpdateBuildRevision()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
            Assert.NotNull(key);

            // Act & Assert
            Assert.Equal(key.GetValue("UBR") is int ubr ? ubr : 0, OperatingSystemInfo.Current.Version.Revision);
        }

        /// <summary>
        /// Verifies that the machine is reported as exactly one of the product types, since they are
        /// mutually exclusive and a caller branches on them.
        /// </summary>
        [Fact]
        public void Current_ReportsExactlyOneProductType()
        {
            // Act
            OperatingSystemInfo current = OperatingSystemInfo.Current;
            bool[] kinds = [current.IsWorkstation, current.IsServer, current.IsDomainController];

            // Assert
            _ = Assert.Single(kinds, static kind => kind);
        }

        /// <summary>
        /// Verifies that the architecture and bitness agree with the framework's own view.
        /// </summary>
        [Fact]
        public void Current_ArchitectureMatchesTheFramework()
        {
            Assert.Equal(RuntimeInformation.OSArchitecture, OperatingSystemInfo.Current.Architecture);
            Assert.Equal(Environment.Is64BitOperatingSystem, OperatingSystemInfo.Current.Is64BitOperatingSystem);
        }

        /// <summary>
        /// Verifies that the reported name follows the rename rule, which restates a Windows 11 build as
        /// eleven even though the registry still calls it ten.
        /// </summary>
        /// <remarks>
        /// Enterprise multi-session is renamed too, even though Windows reports it as a server.
        /// </remarks>
        [Fact]
        public void Name_AppliesTheWindowsElevenRename()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
            Assert.NotNull(key);
            string registryName = $"Microsoft {key.GetValue("ProductName")}";

            // Act
            OperatingSystemInfo current = OperatingSystemInfo.Current;

            // Assert: a client edition on a build of 22000 or later is restated, anything else is left alone
            if ((current.IsWorkstation || current.IsWorkstationEnterpriseMultiSessionOS) && current.Version.Build >= 22_000 && registryName.Contains("10", StringComparison.Ordinal))
            {
                Assert.Contains("11", current.Name, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(registryName, current.Name);
            }
        }

        /// <summary>
        /// Verifies that the edition and display version are reported, since both appear in deployment
        /// logs and an empty one reads as a failed query.
        /// </summary>
        [Fact]
        public void Current_ReportsAnEditionAndName()
        {
            // Act
            OperatingSystemInfo current = OperatingSystemInfo.Current;

            // Assert
            Assert.False(string.IsNullOrWhiteSpace(current.Name));
            Assert.False(string.IsNullOrWhiteSpace(current.Edition));
        }

        /// <summary>
        /// Verifies that the same instance is handed out each time, since it is a snapshot taken once and
        /// callers compare against it.
        /// </summary>
        [Fact]
        public void Current_IsASingleSharedSnapshot()
        {
            Assert.Same(OperatingSystemInfo.Current, OperatingSystemInfo.Current);
        }

        /// <summary>
        /// Verifies that the release the machine is on is reported and matches what it records, since
        /// that is what distinguishes one Windows 11 build from another to a person reading a log.
        /// </summary>
        /// <remarks>
        /// The registry is the oracle again, and the value is optional there: a release predating the
        /// name being recorded has none. So a machine that records one has to agree, and one that does
        /// not has to report nothing rather than an empty string.
        /// </remarks>
        [Fact]
        public void DisplayVersion_MatchesWhatTheMachineRecords()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
            Assert.NotNull(key);

            // Act & Assert
            Assert.Equal(key.GetValue("DisplayVersion") as string, OperatingSystemInfo.Current.DisplayVersion);
        }

        /// <summary>
        /// Verifies that the product type reported is the one the mutually exclusive kinds are derived
        /// from, so the two ways of asking cannot drift apart.
        /// </summary>
        [Fact]
        public void ProductType_AgreesWithTheDerivedKinds()
        {
            // Act
            OperatingSystemInfo current = OperatingSystemInfo.Current;

            // Assert
            Assert.Equal(current.ProductType is Interop.PRODUCT_TYPE.VER_NT_WORKSTATION, current.IsWorkstation);
            Assert.Equal(current.ProductType is Interop.PRODUCT_TYPE.VER_NT_SERVER, current.IsServer);
            Assert.Equal(current.ProductType is Interop.PRODUCT_TYPE.VER_NT_DOMAIN_CONTROLLER, current.IsDomainController);
        }

        /// <summary>
        /// Verifies that the multi-session flag follows the edition Windows reports, since Enterprise
        /// multi-session has a SKU of its own.
        /// </summary>
        [Fact]
        public void IsWorkstationEnterpriseMultiSessionOS_FollowsTheEdition()
        {
            // Act
            OperatingSystemInfo current = OperatingSystemInfo.Current;

            // Assert
            Assert.Equal(nameof(OS_PRODUCT_TYPE.PRODUCT_SERVERRDSH).Equals(current.Edition, StringComparison.Ordinal), current.IsWorkstationEnterpriseMultiSessionOS);
        }

        /// <summary>
        /// Verifies that a machine reporting itself as hosting sessions for other people is a machine
        /// that could be one, and that the multi-session edition reports the server product type.
        /// </summary>
        /// <remarks>
        /// Nothing asserts which of these the machine actually is, since a run may land on a desktop, a
        /// server or a session host and all three are valid. What is asserted is that the two cannot
        /// contradict the product type beside them - a domain controller reporting itself as the
        /// multi-session workstation edition would be nonsense a caller might act on. Windows reports
        /// Enterprise multi-session as a server product type, so that is what it has to be here.
        /// </remarks>
        [Fact]
        public void SessionHostFlags_CannotContradictTheProductType()
        {
            // Act
            OperatingSystemInfo current = OperatingSystemInfo.Current;

            // Assert
            if (current.IsWorkstationEnterpriseMultiSessionOS)
            {
                Assert.True(current.IsServer);
                Assert.True(current.IsTerminalServer);
            }
            if (current.IsTerminalServer)
            {
                Assert.False(current.IsDomainController);
            }
        }

        /// <summary>
        /// Verifies what is made of the build, product type and edition Windows reports, including the
        /// session host editions this machine is not.
        /// </summary>
        /// <remarks>
        /// <c language="csharp">RtlGetVersion</c> and <c language="csharp">GetProductInfo</c> are hooked to report each
        /// case, and the local machine hive is redirected to a scratch key holding its product name. The private
        /// constructor is then run again under both.
        /// </remarks>
        /// <param name="build">The build to report.</param>
        /// <param name="productType">The product type to report.</param>
        /// <param name="edition">The edition to report.</param>
        /// <param name="productName">The product name the registry holds.</param>
        /// <param name="multiSession">Whether the edition is Enterprise multi-session.</param>
        /// <param name="name">The name expected back.</param>
        [Theory(Skip = "The export hooks are encoded for x64.", SkipUnless = nameof(TestEnvironment.IsX64Process), SkipType = typeof(TestEnvironment))]
        [InlineData(26_100u, Interop.PRODUCT_TYPE.VER_NT_SERVER, (uint)OS_PRODUCT_TYPE.PRODUCT_SERVERRDSH, "Windows 10 Enterprise multi-session", true, "Microsoft Windows 11 Enterprise multi-session")]
        [InlineData(19_045u, Interop.PRODUCT_TYPE.VER_NT_SERVER, (uint)OS_PRODUCT_TYPE.PRODUCT_SERVERRDSH, "Windows 10 Enterprise multi-session", true, "Microsoft Windows 10 Enterprise multi-session")]
        [InlineData(26_100u, Interop.PRODUCT_TYPE.VER_NT_SERVER, (uint)OS_PRODUCT_TYPE.PRODUCT_DATACENTER_SERVER, "Windows Server 2025 Datacenter", false, "Microsoft Windows Server 2025 Datacenter")]
        [InlineData(26_100u, Interop.PRODUCT_TYPE.VER_NT_WORKSTATION, (uint)OS_PRODUCT_TYPE.PRODUCT_ENTERPRISE, "Windows 10 Enterprise", false, "Microsoft Windows 11 Enterprise")]
        public void Constructor_ReportsWhatWindowsReports(uint build, Interop.PRODUCT_TYPE productType, uint edition, string productName, bool multiSession, string name)
        {
            // Arrange: take the shared snapshot first so the hooks cannot feed it
            RuntimeHelpers.RunClassConstructor(typeof(OperatingSystemInfo).TypeHandle);
            _ = Interop.NativeMethods.RtlGetVersion(out OSVERSIONINFOEXW version);
            version.dwBuildNumber = build;
            version.wProductType = (byte)productType;
            RtlGetVersionStandIn getVersion = lpVersionInformation =>
            {
                Marshal.StructureToPtr(version, lpVersionInformation, fDeleteOld: false);
                return 0;
            };
            GetProductInfoStandIn getProductInfo = (_, _, _, _, out pdwReturnedProductType) =>
            {
                pdwReturnedProductType = edition;
                return 1;
            };

            // Act
            OperatingSystemInfo? info = NativeExportHook.Run(
                () => RedirectedLocalMachine.Run(
                    root =>
                    {
                        using RegistryKey currentVersion = root.CreateSubKey(CurrentVersionKey);
                        currentVersion.SetValue("ProductName", productName);
                    },
                    static () => (OperatingSystemInfo?)Activator.CreateInstance(typeof(OperatingSystemInfo), nonPublic: true)),
                ("ntdll.dll", "RtlGetVersion", getVersion),
                ("kernel32.dll", "GetProductInfo", getProductInfo));

            // Assert
            Assert.NotNull(info);
            Assert.Equal(multiSession, info.IsWorkstationEnterpriseMultiSessionOS);
            Assert.Equal(name, info.Name);
            Assert.Equal(productType, info.ProductType);
            Assert.Equal(((OS_PRODUCT_TYPE)edition).ToString(), info.Edition);
        }

        /// <summary>
        /// Where Windows records what it is.
        /// </summary>
        private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

        /// <summary>
        /// Stands in for <c language="csharp">RtlGetVersion</c>.
        /// </summary>
        /// <param name="lpVersionInformation">The structure to fill.</param>
        /// <returns>The status to report.</returns>
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int RtlGetVersionStandIn(nint lpVersionInformation);

        /// <summary>
        /// Stands in for <c language="csharp">GetProductInfo</c>.
        /// </summary>
        /// <param name="dwOSMajorVersion">The major version asked about.</param>
        /// <param name="dwOSMinorVersion">The minor version asked about.</param>
        /// <param name="dwSpMajorVersion">The service pack major version asked about.</param>
        /// <param name="dwSpMinorVersion">The service pack minor version asked about.</param>
        /// <param name="pdwReturnedProductType">Receives the edition to report.</param>
        /// <returns>Nonzero for success.</returns>
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int GetProductInfoStandIn(uint dwOSMajorVersion, uint dwOSMinorVersion, uint dwSpMajorVersion, uint dwSpMinorVersion, out uint pdwReturnedProductType);
    }
}
