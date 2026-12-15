using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using PSADT.Foundation;
using PSADT.Tests.TestHelpers;
using Windows.Win32;
using Xunit;

namespace PSADT.Tests.Foundation
{
    /// <summary>
    /// Tests how the client executables are located and which of them is chosen.
    /// </summary>
    /// <remarks>
    /// Launching a client is not exercised: it starts a process, and where a user is involved it registers
    /// a scheduled task to broker a token first. What is covered is everything decided before that - which
    /// paths are derived, which of the signed and compatible pairs is selected, and which arguments a launch
    /// refuses - and the success flag a client sets, which is set in a Windows PowerShell started for it,
    /// against a private hive of its own.
    /// <para>
    /// The type initialises without the client executables, but choosing between the pairs asks whether the
    /// default build is Authenticode trusted, and that question throws rather than answering false for a file
    /// that is not there. The tests reading the chosen paths, or the files themselves, are gated on them being present.
    /// </para>
    /// </remarks>
    public sealed class ClientServerUtilitiesTests
    {
        /// <summary>
        /// Verifies that every client executable is found beside the library rather than merely named, so
        /// a launch is not going to fail on a missing file.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public void Paths_PointAtExecutablesThatExist()
        {
            Assert.All(
                AllClientPaths(),
                static path => Assert.True(path.Exists, $"{path.FullName} does not exist."));
        }

        /// <summary>
        /// Verifies that every client executable is expected in the one directory, since they are shipped
        /// and located as a set.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public void Paths_ShareTheClientServerDirectory()
        {
            // Arrange
            DirectoryInfo directory = ClientServerUtilities.ClientServerDirectory;

            // Assert
            Assert.True(directory.Exists, $"{directory.FullName} does not exist.");
            Assert.All(
                AllClientPaths(),
                path => Assert.Equal(directory.FullName, path.DirectoryName, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that the automatically chosen client is one of the two it chooses between, rather than
        /// a third path derived some other way.
        /// </summary>
        /// <remarks>
        /// The default build is chosen only when it is Authenticode trusted and interface access is in
        /// use, because that build declares interface access in its manifest and Windows refuses to grant
        /// it to an executable that is not signed. Anything else falls back to the compatible build, which
        /// does not ask for it. A repository build is unsigned, so this normally settles on the compatible
        /// one - which is why the assertion is that it is one of the pair rather than a particular one.
        /// </remarks>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public void AutoPaths_AreOneOfTheTwoTheyChooseBetween()
        {
            // Compared by identity rather than by path, because the launching code compares them that way
            // too: it asks whether the file it was handed is the automatically chosen launcher, and two
            // separate objects naming the same file would not answer yes.
            Assert.True(
                ReferenceEquals(ClientServerUtilities.ClientAutoPath, ClientServerUtilities.ClientDefaultPath) || ReferenceEquals(ClientServerUtilities.ClientAutoPath, ClientServerUtilities.ClientCompatiblePath),
                "The automatically chosen client is neither of the two it chooses between.");
            Assert.True(
                ReferenceEquals(ClientServerUtilities.ClientLauncherAutoPath, ClientServerUtilities.ClientLauncherDefaultPath) || ReferenceEquals(ClientServerUtilities.ClientLauncherAutoPath, ClientServerUtilities.ClientLauncherCompatiblePath),
                "The automatically chosen launcher is neither of the two it chooses between.");
        }

        /// <summary>
        /// Verifies that an unsigned default build is never chosen, since Windows would refuse it the
        /// interface access that is the only reason to prefer it.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public void AutoPaths_FallBackToTheCompatibleBuildWhenTheDefaultIsUnsigned()
        {
            if (!ClientServerUtilities.ClientDefaultPath.IsAuthenticodeTrusted())
            {
                Assert.Same(ClientServerUtilities.ClientCompatiblePath, ClientServerUtilities.ClientAutoPath);
            }
            if (!ClientServerUtilities.ClientLauncherDefaultPath.IsAuthenticodeTrusted())
            {
                Assert.Same(ClientServerUtilities.ClientLauncherCompatiblePath, ClientServerUtilities.ClientLauncherAutoPath);
            }
        }

        /// <summary>
        /// Verifies that a share is recognised as a network location, which is the case the whole
        /// distinction exists for.
        /// </summary>
        /// <remarks>
        /// Asserted against a path rather than against this machine's build, so that it holds on every
        /// run instead of only on a run that happens to have been laid down on a share. Nothing needs to
        /// exist at the path: a share is recognised from its shape alone.
        /// </remarks>
        [Fact]
        public void GetPathIsNetworked_IsTrueForAShare()
        {
            Assert.True(ClientServerUtilities.GetPathIsNetworked(@"\\server\share\dir"), "A share was not recognised as a network path.");
        }

        /// <summary>
        /// Verifies that a mapped drive is recognised as a network location, which no reading of the path
        /// can reveal since a mapped drive is spelled exactly like a local one.
        /// </summary>
        /// <remarks>
        /// Runs only where the machine has a mapped drive, since the alternative is for the test to map
        /// one itself - a change to the machine that would outlive a run that died partway through.
        /// </remarks>
        [Fact]
        public void GetPathIsNetworked_IsTrueForAMappedDrive()
        {
            string mappedRoot = FindRootOfType(DriveType.Network);
            Assert.SkipUnless(mappedRoot.Length > 0, "Requires a mapped network drive on the machine.");
            Assert.True(ClientServerUtilities.GetPathIsNetworked(mappedRoot), "A mapped drive was not recognised as a network path.");
            Assert.True(ClientServerUtilities.GetPathIsNetworked($@"\\?\{mappedRoot}"), @"A mapped drive behind the \\?\ prefix was not recognised as a network path.");
            Assert.True(ClientServerUtilities.GetPathIsNetworked($@"\\.\{mappedRoot}"), @"A mapped drive behind the \\.\ prefix was not recognised as a network path.");
        }

        /// <summary>
        /// Verifies that a fixed local drive is not mistaken for a network one, since that decides
        /// whether a user's token can be brokered at all.
        /// </summary>
        [Fact]
        public void GetPathIsNetworked_IsFalseForAFixedDrive()
        {
            string fixedRoot = FindRootOfType(DriveType.Fixed);
            Assert.SkipUnless(fixedRoot.Length > 0, "Requires a fixed drive on the machine.");
            Assert.False(ClientServerUtilities.GetPathIsNetworked(fixedRoot), "A fixed local drive was mistaken for a network path.");
        }

        /// <summary>
        /// Verifies that a root naming a drive the machine does not have is reported as local, rather
        /// than faulting on a drive that cannot be asked about.
        /// </summary>
        [Fact]
        public void GetPathIsNetworked_IsFalseForARootThatNamesNoDrive()
        {
            string unusedRoot = FindUnusedDriveRoot();
            Assert.SkipUnless(unusedRoot.Length > 0, "Requires at least one unused drive letter.");
            Assert.False(ClientServerUtilities.GetPathIsNetworked(unusedRoot), "A root naming no drive was reported as a network path.");
        }

        /// <summary>
        /// Verifies that an extended-length local path is reported as local rather than thrown over.
        /// </summary>
        /// <remarks>
        /// An extended-length path is not a <see cref="Uri"/> and its root names no drive, so both
        /// questions refuse it as spelled. The answer is reached from a static constructor, so a path
        /// that throws here does not fail one call: it fails the type, and everything that reads it.
        /// </remarks>
        [Fact]
        public void GetPathIsNetworked_IsFalseForAnExtendedLengthLocalPath()
        {
            Assert.False(ClientServerUtilities.GetPathIsNetworked(@"\\?\C:\Windows"), "An extended-length local path was reported as a network path.");
        }

        /// <summary>
        /// Verifies that an extended-length share is recognised as a network location, rather than being
        /// reported as local because neither question could parse it.
        /// </summary>
        /// <remarks>
        /// The dangerous half of the pair above. Refusing to answer defaults to local, and answering
        /// local for a share is what re-opens the very hole this classification exists to close: it lets
        /// a token be brokered through a share the local system account may have no access to.
        /// </remarks>
        [Fact]
        public void GetPathIsNetworked_IsTrueForAnExtendedLengthShare()
        {
            Assert.True(ClientServerUtilities.GetPathIsNetworked(@"\\?\UNC\server\share\dir"), "An extended-length share was reported as a local path.");
        }

        /// <summary>
        /// Verifies that a share named through the device namespace is recognised as a network location.
        /// </summary>
        /// <remarks>Neither question can parse it as spelled, and refusing defaults to local.</remarks>
        [Fact]
        public void GetPathIsNetworked_IsTrueForADeviceShare()
        {
            Assert.True(ClientServerUtilities.GetPathIsNetworked(@"\\.\UNC\server\share\dir"), "A device namespace share was reported as a local path.");
        }

        /// <summary>
        /// Verifies that a local path named through the device namespace is reported as local.
        /// </summary>
        [Fact]
        public void GetPathIsNetworked_IsFalseForADeviceLocalPath()
        {
            Assert.False(ClientServerUtilities.GetPathIsNetworked(@"\\.\C:\Windows"), "A device namespace local path was reported as a network path.");
        }

        /// <summary>
        /// Verifies that a launch handing the client its arguments on standard input refuses blank arguments, before
        /// starting anything, rather than starting a client that would fail to read them.
        /// </summary>
        /// <param name="argumentsDictionary">The arguments to hand over.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void StartClientOperationAsync_RefusesBlankArgumentsForStandardInput(string argumentsDictionary)
        {
            _ = Assert.Throws<ArgumentException>(() => ClientServerUtilities.StartClientOperationAsync(["/GetLastInputTime"], argumentsDictionary, runAsActiveUser: null, elevatedTokenType: null));
        }

        /// <summary>
        /// Verifies that a launch handing the client its arguments on standard input refuses null for them, before starting anything.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void StartClientOperationAsync_RefusesNullArgumentsForStandardInput()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => ClientServerUtilities.StartClientOperationAsync(["/GetLastInputTime"], argumentsDictionary: null!, runAsActiveUser: null, elevatedTokenType: null));
        }

        /// <summary>
        /// Verifies that a launch handing the client its arguments on standard input refuses a null argument list, which it
        /// adds the switch telling the client to read them to, before starting anything.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void StartClientOperationAsync_RefusesANullArgumentListWhenHandingArgumentsOnStandardInput()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => ClientServerUtilities.StartClientOperationAsync(argumentList: null!, "arguments", runAsActiveUser: null, elevatedTokenType: null));
        }

        /// <summary>
        /// Verifies that the success flag goes in a data key created volatile, so that a flag nothing cleared is gone once
        /// the user logs off, beneath a parent created stable, so that the stable keys kept there can stay.
        /// </summary>
        /// <remarks>
        /// Only a client given a flag name on its command line sets a flag, and the name is read once, so this runs in
        /// Windows PowerShell started with one, which loads this host's build as the module does. Its current user's hive
        /// is mapped onto a new private one first, as a key name once held stable in the real hive can come back stable
        /// whatever is asked for. A volatile key is told apart by its refusing a stable child.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        /// <exception cref="InvalidOperationException">Thrown if Windows PowerShell could not be started.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        [Fact]
        public async Task SetOperationSuccessFlag_SetsItInAVolatileKeyBeneathAStableOneAsync()
        {
            // Arrange: a fresh flag name, and a script that maps the current user's hive onto a new one before setting it
            Assert.SkipUnless(RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal), "Requires the net472 test host, whose build Windows PowerShell can load.");
            using TempDirectory directory = new();
            string name = $"{ClientServerUtilities.OperationSuccessRegistryProperty}_{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            string script = directory.WriteFile("SetOperationSuccessFlag.ps1", $$"""
                param ([System.String]$OperationSuccessFlagName)
                $ErrorActionPreference = 'Stop'
                Add-Type -Namespace PSADTTests -Name HiveRedirect -MemberDefinition @'
                [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
                public static extern int RegLoadAppKeyW(string lpFile, out IntPtr phkResult, int samDesired, int dwOptions, int Reserved);
                [DllImport("advapi32.dll", ExactSpelling = true)]
                public static extern int RegOverridePredefKey(IntPtr hKey, IntPtr hNewHKey);
                '@
                $hive = [System.IntPtr]::Zero
                if (($result = [PSADTTests.HiveRedirect]::RegLoadAppKeyW({{Wow64PowerShell.ToLiteral(directory.GetPath("User.dat"))}}, [ref]$hive, 0xF003F, 0, 0)))
                {
                    throw "RegLoadAppKey failed with $result."
                }
                if (($result = [PSADTTests.HiveRedirect]::RegOverridePredefKey([System.IntPtr][System.Int32]-2147483647, $hive)))
                {
                    throw "RegOverridePredefKey failed with $result."
                }
                foreach ($assembly in 'System.Collections.Immutable.dll', 'PSADT.Interop.dll', 'PSADT.dll')
                {
                    $null = [System.Reflection.Assembly]::UnsafeLoadFrom([System.IO.Path]::Combine({{Wow64PowerShell.ToLiteral(AppContext.BaseDirectory)}}, $assembly))
                }
                $null = [PSADT.Foundation.ClientServerUtilities].GetMethod('SetOperationSuccessFlag', [System.Reflection.BindingFlags]'NonPublic, Static').Invoke($null, $null)
                $parent = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('SOFTWARE\PSAppDeployToolkit', $true)
                $data = $parent.OpenSubKey('ClientServerData', $true)
                $answers = foreach ($key in $data, $parent)
                {
                    try
                    {
                        $key.CreateSubKey('StableChild').Dispose()
                        'stable'
                    }
                    catch [System.IO.IOException]
                    {
                        "refused $($_.Exception.HResult -band 0xFFFF)"
                    }
                }
                "$($data.GetValue($OperationSuccessFlagName))`t$($answers -join "`t")"
                """);
            ProcessStartInfo startInfo = new(Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -OperationSuccessFlagName {name}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // Module paths inherited from PowerShell 7 can break Windows PowerShell, and nothing here needs a module.
            startInfo.EnvironmentVariables.Remove("PSModulePath");

            // Act
            using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start [{startInfo.FileName}].");
            try
            {
                HelperProcessJob.Add(process.SafeHandle);
                Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                Task<string> standardError = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
                Assert.True(await Task.Run(() => process.WaitForExit(60_000), TestContext.Current.CancellationToken).ConfigureAwait(true), "Windows PowerShell did not finish within a minute.");

                // Assert: the flag is set, in a key that refuses a stable child, beneath one that takes one
                string error = await standardError.ConfigureAwait(true);
                Assert.True(error.Length is 0, error);
                Assert.Equal("1\trefused 1021\tstable", (await standardOutput.ConfigureAwait(true)).Trim());
            }
            finally
            {
                // The result is ignored for a process that has finished.
                _ = PInvoke.TerminateProcess(process.SafeHandle, 1);
            }
        }

        /// <summary>
        /// Verifies that the answer held for this build is the one its own directory gives, tying the
        /// value every caller reads to the classification covered above.
        /// </summary>
        [Fact]
        public void ClientServerOnNetworkPath_AgreesWithTheDirectoryItWasDerivedFrom()
        {
            Assert.Equal(ClientServerUtilities.GetPathIsNetworked(ClientServerUtilities.ClientServerDirectory.FullName), ClientServerUtilities.ClientServerOnNetworkPath);
        }

        /// <summary>
        /// Finds the root of the first drive of the given type.
        /// </summary>
        /// <param name="driveType">The type of drive to look for.</param>
        /// <returns>The drive's root, or an empty string if the machine has no drive of that type.</returns>
        private static string FindRootOfType(DriveType driveType)
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType == driveType)
                {
                    return drive.Name;
                }
            }
            return string.Empty;
        }

        /// <summary>
        /// Finds the root of a drive letter the machine is not using.
        /// </summary>
        /// <returns>The unused root, or an empty string if every letter tried is in use.</returns>
        private static string FindUnusedDriveRoot()
        {
            for (char letter = 'Z'; letter >= 'D'; letter--)
            {
                string root = $"{letter}:\\";
                if (new DriveInfo(root).DriveType is DriveType.NoRootDirectory)
                {
                    return root;
                }
            }
            return string.Empty;
        }

        /// <summary>
        /// Verifies that the timeout a client operation is given is a usable one, since it bounds every
        /// call made into a user's session.
        /// </summary>
        [Fact]
        public void ClientOperationTimeout_IsAUsableDuration()
        {
            Assert.True(ClientServerUtilities.ClientOperationTimeout > TimeSpan.Zero, "The client operation timeout is not a positive duration.");
        }

        /// <summary>
        /// Every client executable, as a set.
        /// </summary>
        /// <returns>The four client executables.</returns>
        private static FileInfo[] AllClientPaths()
        {
            return
            [
                ClientServerUtilities.ClientDefaultPath,
                ClientServerUtilities.ClientCompatiblePath,
                ClientServerUtilities.ClientLauncherDefaultPath,
                ClientServerUtilities.ClientLauncherCompatiblePath,
            ];
        }

        /// <summary>
        /// The reason every test in this file is gated, spelled once.
        /// </summary>
        private const string SkipReason = "Requires the client/server executables alongside the test assembly.";
    }
}
