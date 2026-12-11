using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using PSADT.ProcessManagement;
using PSADT.Security;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests the launch information's validation and the fields it derives.
    /// </summary>
    /// <remarks>
    /// Only the paths that need no user token are covered here. Anything reached by supplying a
    /// <c language="csharp">RunAsActiveUser</c> or asking for environment expansion in another user's context brokers a
    /// token, which belongs with the elevation-gated tests rather than with pure construction.
    /// <para>
    /// The shell execute combination checks are the substance. Shell execute cannot carry a token, so the
    /// constructor refuses six separate options alongside it, and each refusal has to name the option it
    /// is actually complaining about or it sends whoever hits it looking in the wrong place.
    /// </para>
    /// </remarks>
    public sealed class ProcessLaunchInfoTests
    {
        /// <summary>
        /// Verifies that a path the caller has already quoted is unquoted before use.
        /// </summary>
        /// <param name="filePath">The path as supplied.</param>
        /// <param name="expected">The path as stored.</param>
        [Theory]
        [InlineData(@"C:\Windows\notepad.exe", @"C:\Windows\notepad.exe")]
        [InlineData(@"""C:\Windows\notepad.exe""", @"C:\Windows\notepad.exe")]
        [InlineData(@"""C:\Program Files\App\app.exe""", @"C:\Program Files\App\app.exe")]
        public void Constructor_UnquotesTheFilePath(string filePath, string expected)
        {
            Assert.Equal(expected, new ProcessLaunchInfo(filePath).FilePath);
        }

        /// <summary>
        /// Verifies that a blank file path is rejected.
        /// </summary>
        /// <param name="filePath">The blank path to reject.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void Constructor_RejectsABlankFilePath(string filePath)
        {
            _ = Assert.Throws<ArgumentException>(() => new ProcessLaunchInfo(filePath));
        }

        /// <summary>
        /// Verifies that a file path that is blank inside its quotes is rejected as blank, through the shell or not.
        /// </summary>
        /// <param name="filePath">The quoted blank path to reject.</param>
        /// <param name="useShellExecute">Whether the shell would start it.</param>
        [Theory]
        [InlineData("\"\"", false)]
        [InlineData("\" \"", false)]
        [InlineData("\"\"", true)]
        [InlineData("\" \"", true)]
        public void Constructor_RejectsAFilePathBlankInsideItsQuotes(string filePath, bool useShellExecute)
        {
            Assert.Equal("filePath", Assert.Throws<ArgumentException>(() => new ProcessLaunchInfo(filePath, useShellExecute: useShellExecute)).ParamName);
        }

        /// <summary>
        /// Verifies that a path which is not fully qualified is rejected when the shell is not being
        /// used, because there is then nothing to resolve it against.
        /// </summary>
        /// <param name="filePath">The unrooted path to reject.</param>
        [Theory]
        [InlineData("notepad.exe")]
        [InlineData(@"Windows\notepad.exe")]
        [InlineData(@".\notepad.exe")]
        [InlineData(@"\notepad.exe")]
        public void Constructor_RequiresAFullyQualifiedPathWithoutShellExecute(string filePath)
        {
            _ = Assert.Throws<DriveNotFoundException>(() => new ProcessLaunchInfo(filePath));
        }

        /// <summary>
        /// Verifies that the same path is accepted when the shell is being used, since the shell resolves
        /// it against the search path.
        /// </summary>
        /// <param name="filePath">The unrooted path to accept.</param>
        [Theory]
        [InlineData("notepad.exe")]
        [InlineData("notepad")]
        [InlineData(@".\notepad.exe")]
        public void Constructor_AllowsAnUnrootedPathWithShellExecute(string filePath)
        {
            Assert.Equal(filePath, new ProcessLaunchInfo(filePath, useShellExecute: true).FilePath);
        }

        /// <summary>
        /// Verifies that shell execute refuses each option that would require a token, and that the
        /// message names the option being refused.
        /// </summary>
        /// <remarks>
        /// The message text is asserted because it is the only thing distinguishing six otherwise
        /// identical exceptions, and one of them previously named the wrong option.
        /// </remarks>
        /// <param name="elevatedTokenType">The token type asked for.</param>
        [Theory]
        [InlineData(ElevatedTokenType.None)]
        [InlineData(ElevatedTokenType.HighestAvailable)]
        [InlineData(ElevatedTokenType.HighestMandatory)]
        public void Constructor_RefusesShellExecuteWithAnElevatedTokenType(ElevatedTokenType elevatedTokenType)
        {
            // Act: the shell refuses None as well
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                () => new ProcessLaunchInfo(@"C:\app.exe", elevatedTokenType: elevatedTokenType, useShellExecute: true));

            // Assert
            Assert.Contains("UseShellExecute", exception.Message, StringComparison.Ordinal);
            Assert.Contains("ElevatedTokenType", exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("RunAsActiveUser", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a priority class Windows doesn't define is refused before anything else.
        /// </summary>
        /// <remarks>Its stray bits would go into the creation flags, where 2 asks to debug the child.</remarks>
        [Fact]
        public void Constructor_RefusesAnUndefinedPriorityClass()
        {
            // Act
            InvalidEnumArgumentException exception = Assert.Throws<InvalidEnumArgumentException>(
                static () => new ProcessLaunchInfo(@"C:\app.exe", priorityClass: (ProcessPriorityClass)0x22));

            // Assert
            Assert.Equal("priorityClass", exception.ParamName);
        }

        /// <summary>
        /// Verifies that shell execute refuses another user to run as, and names that option.
        /// </summary>
        /// <remarks>The refusal comes before any token is brokered, so the user needn't exist.</remarks>
        [Fact]
        public void Constructor_RefusesShellExecuteWithAnotherUser()
        {
            // Act
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                static () => new ProcessLaunchInfo(@"C:\app.exe", runAsActiveUser: new(new NTAccount(@"CONTOSO\jbloggs"), new SecurityIdentifier("S-1-5-21-1-2-3-1001"), sessionId: 1, isLocalAdmin: null), useShellExecute: true));

            // Assert
            Assert.Contains("UseShellExecute", exception.Message, StringComparison.Ordinal);
            Assert.Contains("RunAsActiveUser", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that shell execute refuses to run as the invoker, and names that option.
        /// </summary>
        [Fact]
        public void Constructor_RefusesShellExecuteWithRunAsInvoker()
        {
            // Act
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                static () => new ProcessLaunchInfo(@"C:\app.exe", runAsInvoker: true, useShellExecute: true));

            // Assert
            Assert.Contains("UseShellExecute", exception.Message, StringComparison.Ordinal);
            Assert.Contains("RunAsInvoker", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that shell execute refuses UI access, which only a token the launch creates itself can carry, and
        /// names that option.
        /// </summary>
        [Fact]
        public void Constructor_RefusesShellExecuteWithUIAccess()
        {
            // Act
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                static () => new ProcessLaunchInfo(@"C:\app.exe", uiAccess: true, useShellExecute: true));

            // Assert
            Assert.Contains("UseShellExecute", exception.Message, StringComparison.Ordinal);
            Assert.Contains("UIAccess", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that shell execute refuses standard input, since the shell offers no pipe to write it to, and names
        /// that option.
        /// </summary>
        [Fact]
        public void Constructor_RefusesShellExecuteWithStandardInput()
        {
            // Act
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                static () => new ProcessLaunchInfo(@"C:\app.exe", standardInput: ["line"], useShellExecute: true));

            // Assert
            Assert.Contains("UseShellExecute", exception.Message, StringComparison.Ordinal);
            Assert.Contains("StandardInput", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that shell execute refuses handles to inherit, which only a process the launch creates itself can
        /// be given, and names that option.
        /// </summary>
        [Fact]
        public void Constructor_RefusesShellExecuteWithHandlesToInherit()
        {
            // Act
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                static () => new ProcessLaunchInfo(@"C:\app.exe", handlesToInherit: [1], useShellExecute: true));

            // Assert
            Assert.Contains("UseShellExecute", exception.Message, StringComparison.Ordinal);
            Assert.Contains("HandlesToInherit", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that shell execute accepts bypassing image file execution options, which the launch carries
        /// into the process the shell creates.
        /// </summary>
        [Fact]
        public void Constructor_AllowsShellExecuteWithBypassIfeo()
        {
            // Act
            ProcessLaunchInfo launchInfo = new(@"C:\app.exe", bypassIfeo: true, useShellExecute: true);

            // Assert
            Assert.True(launchInfo.BypassIfeo);
            Assert.True(launchInfo.UseShellExecute);
        }

        /// <summary>
        /// Verifies that the same options are accepted when the shell is not being used, so the refusals
        /// above are about the combination rather than about the options themselves.
        /// </summary>
        [Fact]
        public void Constructor_AllowsTheRefusedOptionsWithoutShellExecute()
        {
            // Act
            ProcessLaunchInfo launchInfo = new(
                @"C:\app.exe",
                elevatedTokenType: ElevatedTokenType.HighestAvailable,
                runAsInvoker: true,
                uiAccess: true,
                bypassIfeo: true,
                standardInput: ["line"],
                handlesToInherit: [1]);

            // Assert
            Assert.Equal(ElevatedTokenType.HighestAvailable, launchInfo.ElevatedTokenType);
            Assert.True(launchInfo.RunAsInvoker);
            Assert.True(launchInfo.UIAccess);
            Assert.True(launchInfo.BypassIfeo);
            _ = Assert.Single(launchInfo.StandardInput);
            _ = Assert.Single(launchInfo.HandlesToInherit);
        }

        /// <summary>
        /// Verifies that a command line taken as given is the one the launch makes, exactly, and that the program it
        /// describes need not be rooted, as Windows finds it from the command line.
        /// </summary>
        [Fact]
        public void Constructor_KeepsACommandLineAsGiven()
        {
            // Act
            ProcessLaunchInfo launchInfo = new("ping", commandLine: "ping  -n 1 \"127.0.0.1\" ");

            // Assert
            Assert.Equal("ping", launchInfo.FilePath);
            Assert.Equal("ping  -n 1 \"127.0.0.1\" ", launchInfo.MakeCommandLine());
            Assert.Equal("ping  -n 1 \"127.0.0.1\" \0", launchInfo.MakeCommandLine(nullTerminated: true));
        }

        /// <summary>
        /// Verifies that a command line taken as given is refused when blank, or alongside arguments it would leave unused.
        /// </summary>
        [Fact]
        public void Constructor_RefusesABlankCommandLineOrOneAlongsideArguments()
        {
            _ = Assert.Throws<ArgumentException>(static () => new ProcessLaunchInfo("ping", commandLine: "  "));
            Assert.Equal("argumentList", Assert.Throws<ArgumentException>(static () => new ProcessLaunchInfo("ping", ["-n", "1"], commandLine: "ping -n 1")).ParamName);
        }

        /// <summary>
        /// Verifies that a command line taken as given refuses each option that builds or reroutes one, and that the message
        /// names the option being refused.
        /// </summary>
        /// <param name="option">The option to combine with the command line.</param>
        [Theory]
        [InlineData("UseShellExecute")]
        [InlineData("RunAsActiveUser")]
        [InlineData("ElevatedTokenType")]
        [InlineData("UIAccess")]
        [InlineData("ExpandEnvironmentVariables")]
        public void Constructor_RefusesACommandLineWithAnOptionThatBuildsOrReroutesOne(string option)
        {
            // Act
            NotSupportedException ex = Assert.Throws<NotSupportedException>(() => option switch
            {
                "UseShellExecute" => new ProcessLaunchInfo("ping", useShellExecute: true, commandLine: "ping"),
                "RunAsActiveUser" => new ProcessLaunchInfo("ping", runAsActiveUser: new(new NTAccount(@"CONTOSO\jbloggs"), new SecurityIdentifier("S-1-5-21-1-2-3-1001"), sessionId: 1, isLocalAdmin: null), commandLine: "ping"),
                "ElevatedTokenType" => new ProcessLaunchInfo("ping", elevatedTokenType: ElevatedTokenType.None, commandLine: "ping"),
                "UIAccess" => new ProcessLaunchInfo("ping", uiAccess: true, commandLine: "ping"),
                _ => new ProcessLaunchInfo("ping", expandEnvironmentVariables: true, commandLine: "ping"),
            });

            // Assert
            Assert.Contains(option, ex.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that no arguments produces no argument string, so the command line has no trailing
        /// space.
        /// </summary>
        [Fact]
        public void Constructor_LeavesArgumentsUnsetWhenThereAreNone()
        {
            Assert.Null(new ProcessLaunchInfo(@"C:\app.exe").Arguments);
            Assert.Null(new ProcessLaunchInfo(@"C:\app.exe", []).Arguments);
            Assert.Empty(new ProcessLaunchInfo(@"C:\app.exe").ArgumentList);
        }

        /// <summary>
        /// Verifies that a single argument is passed through unescaped while two or more are escaped.
        /// </summary>
        /// <remarks>
        /// Deliberate, and matching <c language="csharp">UserShellExecuteOptions</c>. Pinned here so the asymmetry stays a
        /// decision rather than drifting.
        /// </remarks>
        [Fact]
        public void Constructor_EscapesOnlyWhenThereIsMoreThanOneArgument()
        {
            // Assert: one argument, verbatim even though it contains a space
            Assert.Equal(@"C:\Program Files\log.txt", new ProcessLaunchInfo(@"C:\app.exe", [@"C:\Program Files\log.txt"]).Arguments);

            // Assert: two arguments, escaped so they parse back
            ProcessLaunchInfo two = new(@"C:\app.exe", ["/log", @"C:\Program Files\log.txt"]);
            Assert.NotNull(two.Arguments);
            Assert.Equal(["/log", @"C:\Program Files\log.txt"], CommandLineUtilities.CommandLineToArgumentList(two.Arguments));
        }

        /// <summary>
        /// Verifies that the command line quotes the path and appends the arguments.
        /// </summary>
        [Fact]
        public void MakeCommandLine_QuotesThePathAndAppendsTheArguments()
        {
            Assert.Equal(@"""C:\app.exe""", new ProcessLaunchInfo(@"C:\app.exe").MakeCommandLine());
            Assert.Equal(@"""C:\app.exe"" /quiet", new ProcessLaunchInfo(@"C:\app.exe", ["/quiet"]).MakeCommandLine());
            Assert.Equal(@"""C:\Program Files\app.exe"" /a /b", new ProcessLaunchInfo(@"C:\Program Files\app.exe", ["/a", "/b"]).MakeCommandLine());
        }

        /// <summary>
        /// Verifies that the null-terminated form appends exactly one terminator, which the process
        /// creation call requires and which must not be duplicated.
        /// </summary>
        [Fact]
        public void MakeCommandLine_AppendsASingleNullTerminatorWhenAsked()
        {
            // Arrange
            ProcessLaunchInfo launchInfo = new(@"C:\app.exe", ["/quiet"]);

            // Act
            string terminated = launchInfo.MakeCommandLine(nullTerminated: true);

            // Assert
            Assert.Equal(launchInfo.MakeCommandLine() + '\0', terminated);
            Assert.Equal('\0', terminated[^1]);
            Assert.Equal(1, terminated.Split('\0').Length - 1);
        }

        /// <summary>
        /// Verifies that a file which cannot be read as an image falls back to classifying by extension,
        /// which is how a batch script gets treated as a console application.
        /// </summary>
        /// <param name="filePath">The path whose extension decides the classification.</param>
        /// <param name="expectedCli">Whether it should be treated as a console application.</param>
        [Theory]
        [InlineData(@"C:\does\not\exist\script.cmd", true)]
        [InlineData(@"C:\does\not\exist\script.bat", true)]
        [InlineData(@"C:\does\not\exist\legacy.com", true)]
        [InlineData(@"C:\does\not\exist\app.exe", false)]
        [InlineData(@"C:\does\not\exist\noextension", false)]
        [InlineData(@"C:\does\not\exist\script.CMD", true)]
        [InlineData(@"C:\does\not\exist\script.Bat", true)]
        public void Constructor_ClassifiesByExtensionWhenTheImageCannotBeRead(string filePath, bool expectedCli)
        {
            Assert.Equal(expectedCli, new ProcessLaunchInfo(filePath).IsCliApplication());
        }

        /// <summary>
        /// Verifies that a real console executable is classified from its image header rather than its
        /// extension, which is the path the fallback above exists to cover for.
        /// </summary>
        [Fact]
        public void Constructor_ClassifiesARealConsoleImageFromItsHeader()
        {
            // Arrange: the test host is a console application, so its own image is a known-good fixture
            using Process current = Process.GetCurrentProcess();
            string? testHost = current.MainModule?.FileName;
            Assert.NotNull(testHost);
            Assert.True(File.Exists(testHost));

            // Act & Assert
            Assert.True(new ProcessLaunchInfo(testHost).IsCliApplication());
        }

        /// <summary>
        /// Verifies that a blank verb or working directory is rejected while an absent one is accepted.
        /// </summary>
        [Fact]
        public void Constructor_RejectsBlankOptionalStrings()
        {
            Assert.Null(new ProcessLaunchInfo(@"C:\app.exe").Verb);
            Assert.Null(new ProcessLaunchInfo(@"C:\app.exe").WorkingDirectory);
            _ = Assert.Throws<ArgumentException>(static () => new ProcessLaunchInfo(@"C:\app.exe", verb: "  "));
            _ = Assert.Throws<ArgumentException>(static () => new ProcessLaunchInfo(@"C:\app.exe", workingDirectory: "  "));
        }

        /// <summary>
        /// Verifies that asking for no window also forces the window style to hidden, since the two
        /// settings would otherwise contradict each other.
        /// </summary>
        [Fact]
        public void Constructor_HidesTheWindowWhenAskedToCreateNone()
        {
            // Act
            ProcessLaunchInfo launchInfo = new(@"C:\app.exe", createNoWindow: true);

            // Assert
            Assert.True(launchInfo.CreateNoWindow);
            Assert.Equal(ProcessWindowStyle.Hidden, launchInfo.WindowStyle);
        }

        /// <summary>
        /// Verifies that an explicit window style takes precedence over the one implied by asking for no
        /// window, since it is applied afterwards.
        /// </summary>
        [Fact]
        public void Constructor_LetsAnExplicitWindowStyleOverrideCreateNoWindow()
        {
            // Act
            ProcessLaunchInfo launchInfo = new(@"C:\app.exe", createNoWindow: true, windowStyle: ProcessWindowStyle.Minimized);

            // Assert
            Assert.True(launchInfo.CreateNoWindow);
            Assert.Equal(ProcessWindowStyle.Minimized, launchInfo.WindowStyle);
        }

        /// <summary>
        /// Verifies that the stream encoding defaults to the process default and is otherwise the one
        /// asked for, since it is stored by name rather than as the object.
        /// </summary>
        [Fact]
        public void Constructor_StoresTheStreamEncodingByName()
        {
            Assert.Equal(System.Text.Encoding.Default.WebName, new ProcessLaunchInfo(@"C:\app.exe").StreamEncoding.WebName);
            Assert.Equal("utf-8", new ProcessLaunchInfo(@"C:\app.exe", streamEncoding: System.Text.Encoding.UTF8).StreamEncoding.WebName);
        }

        /// <summary>
        /// Verifies that inherited handles survive the conversion to and from the serialisable form,
        /// which stores them widened so the value is the same on both architectures.
        /// </summary>
        [Fact]
        public void HandlesToInherit_RoundTripsThroughTheStoredForm()
        {
            // Arrange
            nint[] handles = [1, 2, 0x7FFF_FFFF, -1];

            // Act
            ProcessLaunchInfo launchInfo = new(@"C:\app.exe", handlesToInherit: handles);

            // Assert
            Assert.Equal(handles, launchInfo.HandlesToInherit);
        }

        /// <summary>
        /// Verifies that no inherited handles yields an empty collection rather than null, so callers can
        /// enumerate unconditionally.
        /// </summary>
        [Fact]
        public void HandlesToInherit_IsEmptyWhenNoneWereSupplied()
        {
            Assert.Empty(new ProcessLaunchInfo(@"C:\app.exe").HandlesToInherit);
        }

        /// <summary>
        /// Verifies that standard input is snapshotted and defaults to empty.
        /// </summary>
        [Fact]
        public void Constructor_SnapshotsStandardInput()
        {
            // Arrange
            string[] input = ["first", "second"];

            // Act
            ProcessLaunchInfo launchInfo = new(@"C:\app.exe", standardInput: input);
            input[0] = "changed";

            // Assert
            Assert.Equal(["first", "second"], launchInfo.StandardInput);
            Assert.Empty(new ProcessLaunchInfo(@"C:\app.exe").StandardInput);
        }

        /// <summary>
        /// Verifies that every option a launch carries is the option read back, since they are passed
        /// positionally through a constructor with more than twenty parameters.
        /// </summary>
        /// <remarks>
        /// Two transposed there would produce a launch that is entirely valid and does the wrong thing -
        /// running without elevation where elevation was asked for, or showing a window meant to be
        /// hidden. Each is set apart from the rest, so a transposition shows up as the wrong one being
        /// reported rather than as a plausible whole.
        /// </remarks>
        [Fact]
        public void ProcessLaunchInfo_KeepsEveryOptionSeparately()
        {
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", inheritEnvironmentVariables: true).InheritEnvironmentVariables);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", expandEnvironmentVariables: true).ExpandEnvironmentVariables);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", denyUserTermination: true).DenyUserTermination);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", runAsInvoker: true).RunAsInvoker);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", uiAccess: true).UIAccess);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", bypassIfeo: true).BypassIfeo);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", createNoWindow: true).CreateNoWindow);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", waitForChildProcesses: true).WaitForChildProcesses);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", killChildProcessesWithParent: true).KillChildProcessesWithParent);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", noTerminateOnTimeout: true).NoTerminateOnTimeout);
            Assert.True(new ProcessLaunchInfo(@"C:\app.exe", removeClrLoaderVariables: true).RemoveClrLoaderVariables);
        }

        /// <summary>
        /// Verifies that every option the public constructor takes is the option read back.
        /// </summary>
        /// <remarks>
        /// <c language="powershell">Start-ADTProcess</c> calls this constructor, which hands each option on by position. The test above
        /// binds the internal constructor by name, so it can't see a transposition here.
        /// </remarks>
        [Fact]
        public void ProcessLaunchInfo_KeepsEveryOptionSeparatelyThroughThePublicConstructor()
        {
            Assert.Equal(@"C:\Work", ThroughThePublicConstructor(workingDirectory: @"C:\Work").WorkingDirectory?.FullName);
            Assert.True(ThroughThePublicConstructor(inheritEnvironmentVariables: true).InheritEnvironmentVariables);
            Assert.True(ThroughThePublicConstructor(expandEnvironmentVariables: true).ExpandEnvironmentVariables);
            Assert.True(ThroughThePublicConstructor(denyUserTermination: true).DenyUserTermination);
            Assert.True(ThroughThePublicConstructor(useShellExecute: true).UseShellExecute);
            Assert.Equal("open", ThroughThePublicConstructor(verb: "open").Verb);
            Assert.True(ThroughThePublicConstructor(createNoWindow: true).CreateNoWindow);
            Assert.True(ThroughThePublicConstructor(waitForChildProcesses: true).WaitForChildProcesses);
            Assert.True(ThroughThePublicConstructor(killChildProcessesWithParent: true).KillChildProcessesWithParent);
            Assert.True(ThroughThePublicConstructor(noTerminateOnTimeout: true).NoTerminateOnTimeout);
        }

        /// <summary>
        /// Verifies that a launch asking for nothing in particular has none of those options set.
        /// </summary>
        [Fact]
        public void ProcessLaunchInfo_LeavesEveryOptionOffByDefault()
        {
            // Act
            ProcessLaunchInfo launchInfo = new(@"C:\app.exe");

            // Assert
            Assert.False(launchInfo.InheritEnvironmentVariables);
            Assert.False(launchInfo.ExpandEnvironmentVariables);
            Assert.False(launchInfo.DenyUserTermination);
            Assert.False(launchInfo.RunAsInvoker);
            Assert.False(launchInfo.UIAccess);
            Assert.False(launchInfo.BypassIfeo);
            Assert.False(launchInfo.CreateNoWindow);
            Assert.False(launchInfo.WaitForChildProcesses);
            Assert.False(launchInfo.KillChildProcessesWithParent);
            Assert.False(launchInfo.NoTerminateOnTimeout);
            Assert.False(launchInfo.RemoveClrLoaderVariables);
        }

        /// <summary>
        /// Verifies that a launch needs a job object exactly when it asks for its child processes to be waited for or
        /// killed, since accounting for them is what the job is for.
        /// </summary>
        /// <param name="waitForChildProcesses">Whether the launch asks for its child processes to be waited for.</param>
        /// <param name="killChildProcessesWithParent">Whether the launch asks for its child processes to be killed with it.</param>
        /// <param name="expected">Whether the launch should need a job object.</param>
        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, true, true)]
        public void RequiresJobObject_IsSetByEitherChildProcessOption(bool waitForChildProcesses, bool killChildProcessesWithParent, bool expected)
        {
            Assert.Equal(expected, new ProcessLaunchInfo(@"C:\app.exe", waitForChildProcesses: waitForChildProcesses, killChildProcessesWithParent: killChildProcessesWithParent).RequiresJobObject);
        }

        /// <summary>
        /// Verifies that the program named when creating the process is the file path, and none when a command line names it.
        /// </summary>
        [Fact]
        public void ApplicationName_IsTheFilePathUnlessACommandLineNamesTheProgram()
        {
            Assert.Equal(@"C:\app.exe", new ProcessLaunchInfo(@"C:\app.exe", ["/quiet"]).ApplicationName);
            Assert.Null(new ProcessLaunchInfo("ping", commandLine: "ping -n 1 127.0.0.1").ApplicationName);
        }

        /// <summary>
        /// Verifies that the kind of executable being launched is read from the file itself, since it
        /// decides whether a console is created and whether the streams can be captured at all.
        /// </summary>
        [Fact]
        public void ImageSubsystem_IsReadFromTheExecutable()
        {
            // Act
            ProcessLaunchInfo launchInfo = new(Path.Join(Environment.SystemDirectory, "cmd.exe"));

            // Assert: the interpreter is a console application, and the launch agrees
            Assert.Equal(Interop.IMAGE_SUBSYSTEM.IMAGE_SUBSYSTEM_WINDOWS_CUI, launchInfo.ImageSubsystem);
            Assert.True(launchInfo.IsCliApplication());
        }

        /// <summary>
        /// Verifies that a file whose header cannot be read is still given a subsystem, since a launch
        /// has to decide about a window one way or the other.
        /// </summary>
        /// <remarks>
        /// A batch file has no header to read, so the extension is what settles it - and it settles it as
        /// a console application, which is what one is.
        /// </remarks>
        [Fact]
        public void ImageSubsystem_FallsBackToTheExtension()
        {
            Assert.Equal(Interop.IMAGE_SUBSYSTEM.IMAGE_SUBSYSTEM_WINDOWS_CUI, new ProcessLaunchInfo(@"C:\does-not-exist\script.bat").ImageSubsystem);
        }

        /// <summary>
        /// Verifies that two launches asking for the same thing are equal, and that a difference in any
        /// of the lists makes them unequal.
        /// </summary>
        /// <remarks>
        /// The lists are the part worth asserting. A collection compares by reference, so a record
        /// holding one directly never equals another built the same way - and this record is built twice
        /// from the same request routinely, once on either side of the boundary a client is launched
        /// across. They are held in a list that compares by its contents instead.
        /// </remarks>
        [Fact]
        public void Equality_IsByValueIncludingTheLists()
        {
            // Arrange
            ProcessLaunchInfo left = new(@"C:\app.exe", ["/quiet", "/norestart"], standardInput: ["first", "second"]);
            ProcessLaunchInfo right = new(@"C:\app.exe", ["/quiet", "/norestart"], standardInput: ["first", "second"]);

            // Assert
            Assert.Equal(left, right);
            Assert.Equal(left.GetHashCode(), right.GetHashCode());

            // Assert: and a difference in either list is a difference
            Assert.NotEqual(left, new ProcessLaunchInfo(@"C:\app.exe", ["/quiet"], standardInput: ["first", "second"]));
            Assert.NotEqual(left, new ProcessLaunchInfo(@"C:\app.exe", ["/quiet", "/norestart"], standardInput: ["first"]));
            Assert.NotEqual(left, new ProcessLaunchInfo(@"C:\app.exe", ["/norestart", "/quiet"], standardInput: ["first", "second"]));
        }

        /// <summary>
        /// Builds a launch through the public constructor, passing every argument by position as PowerShell does.
        /// </summary>
        /// <param name="workingDirectory">The working directory to give.</param>
        /// <param name="inheritEnvironmentVariables">Whether to inherit environment variables.</param>
        /// <param name="expandEnvironmentVariables">Whether to expand environment variables.</param>
        /// <param name="denyUserTermination">Whether to deny the user termination.</param>
        /// <param name="useShellExecute">Whether to start through the shell.</param>
        /// <param name="verb">The verb to give.</param>
        /// <param name="createNoWindow">Whether to create no window.</param>
        /// <param name="waitForChildProcesses">Whether to wait for child processes.</param>
        /// <param name="killChildProcessesWithParent">Whether to kill child processes with the parent.</param>
        /// <param name="noTerminateOnTimeout">Whether to leave the process running on a timeout.</param>
        /// <returns>The launch.</returns>
        private static ProcessLaunchInfo ThroughThePublicConstructor(string? workingDirectory = null, bool inheritEnvironmentVariables = false, bool expandEnvironmentVariables = false, bool denyUserTermination = false, bool useShellExecute = false, string? verb = null, bool createNoWindow = false, bool waitForChildProcesses = false, bool killChildProcessesWithParent = false, bool noTerminateOnTimeout = false)
        {
            return new(@"C:\app.exe", argumentList: null, workingDirectory, runAsActiveUser: null, inheritEnvironmentVariables, expandEnvironmentVariables, denyUserTermination, elevatedTokenType: null, standardInput: null, useShellExecute, verb, createNoWindow, waitForChildProcesses, killChildProcessesWithParent, streamEncoding: null, windowStyle: null, priorityClass: null, cancellationToken: null, noTerminateOnTimeout);
        }
    }
}
