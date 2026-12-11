BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    function Open-Probe
    {
        param
        (
            [Parameter(Mandatory = $false)]
            [System.Collections.Hashtable]$Splat = @{}
        )

        $defaults = @{
            SessionState = $ExecutionContext.SessionState
            AppName = 'OpenProbe'
            DeployMode = 'Silent'
            PassThru = $true
            InformationAction = 'SilentlyContinue'
        }
        foreach ($pair in $Splat.GetEnumerator())
        {
            $defaults[$pair.Key] = $pair.Value
        }
        return Open-ADTSession @defaults -ErrorAction Stop
    }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'Open-ADTSession' {
    Context 'Functionality' {
        AfterEach {
            # Whatever a test opened, unwind it so the next one starts from nothing.
            Close-ADTTestSessions
        }

        It 'Returns the session with -PassThru' {
            Open-Probe | Should -BeOfType ([PSAppDeployToolkit.Foundation.DeploymentSession])
        }

        It 'Returns nothing without -PassThru' {
            @(Open-Probe -Splat @{ PassThru = $false }).Count | Should -Be 0
            Test-ADTSessionActive | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself, leaving the session open, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches, after the session opens.
            $failure = { Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'Downstream' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Test-ADTSessionActive | Should -BeTrue
        }

        It 'Builds the install name from the vendor, name and version' {
            # The install name is what the log file and the deferral registry key are named after, so its
            # composition is part of the contract rather than cosmetic.
            (Open-Probe -Splat @{ AppVendor = 'Vendor'; AppName = 'Product'; AppVersion = '2.5' }).InstallName | Should -BeExactly 'Vendor_Product_2.5'
        }

        It 'Writes its log where the config points' {
            $null = Open-Probe -Splat @{ AppName = 'LogProbe' }
            @(Get-ChildItem -LiteralPath (Get-ADTConfig -ErrorAction Stop).Toolkit.LogPath -Recurse -File -Filter '*LogProbe*').Count | Should -BeGreaterThan 0
        }

        It 'Records the deployment type it was told' {
            (Open-Probe -Splat @{ DeploymentType = 'Uninstall' }).DeploymentType | Should -Be ([PSAppDeployToolkit.Foundation.DeploymentType]::Uninstall)
        }

        It 'Defaults the deployment type to an install' {
            (Open-Probe).DeploymentType | Should -Be ([PSAppDeployToolkit.Foundation.DeploymentType]::Install)
        }

        It 'Runs in the deploy mode it was given' {
            # Not the probe's default of Silent. The mode is the one passed.
            (Open-Probe -Splat @{ DeployMode = 'NonInteractive' }).DeployMode | Should -Be ([PSAppDeployToolkit.Foundation.DeployMode]::NonInteractive)
        }

        It 'Logs that the processes it was given are not running, with -NoProcessDetection <Given>' -Skip:([System.Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) -ForEach @(
            @{ Given = 'left out'; Splat = @{} }
            @{ Given = 'given as $false'; Splat = @{ NoProcessDetection = $false } }
        ) {
            # Auto mode settles on Silent with nothing running. No dialog is shown.
            $name = "PSADTNotRunning$([System.Guid]::NewGuid().ToString('N'))"
            $session = Open-Probe -Splat (@{ AppName = 'ClosureProbe'; DeployMode = 'Auto'; AppProcessesToClose = $name } + $Splat)
            $log = [System.IO.File]::ReadAllText([System.IO.Path]::Combine($session.LogPath.FullName, $session.LogName))
            $log | Should -Match ([System.Text.RegularExpressions.Regex]::Escape("The processes ['$name'] were specified as requiring closure but none were running"))
            $log | Should -Not -Match 'No processes were specified as requiring closure'
            $session.DeployMode | Should -Be ([PSAppDeployToolkit.Foundation.DeployMode]::Silent)
        }

        It 'Stacks a nested session on top rather than replacing it' {
            $outer = Open-Probe -Splat @{ AppName = 'Outer' }
            $inner = Open-Probe -Splat @{ AppName = 'Inner' }
            InModuleScope PSAppDeployToolkit { (Get-ADTDeploymentSessions -ErrorAction Stop).Count } | Should -Be 2
            (Get-ADTSession -ErrorAction Stop).InstallName | Should -BeExactly $inner.InstallName
            $outer.InstallName | Should -Not -BeExactly $inner.InstallName
        }

        It 'Hands the session back in the execution phase' {
            # Initialization covers the banner it writes while opening; by the time the caller has it, the
            # deployment proper has started, and Close-ADTSession moves it on to Finalization.
            (Open-Probe).InstallPhase | Should -BeExactly 'Execution'
        }
    }

    Context 'Carrying extra values onto the session' {
        AfterEach {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Puts an argument it does not recognise onto the session' {
            # This is how a deployment script declares its own values once and reads them back off the
            # session everywhere else, rather than threading them through by hand.
            $session = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ExtraValues' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -SomethingOfMyOwn 'a value of my own' -ErrorAction Stop
            $session.SomethingOfMyOwn | Should -BeExactly 'a value of my own'
        }

        It 'Leaves the values it does recognise where they belong' {
            $session = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ExtraValues' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -SomethingOfMyOwn 'a value of my own' -ErrorAction Stop
            $session.AppName | Should -BeExactly 'ExtraValues'
        }

        It 'Opens against a process of the other architecture when allowed to' -Skip:(![System.Environment]::Is64BitOperatingSystem -or [System.Environment]::Is64BitProcess) {
            # Refused by default, because a 32-bit PowerShell on a 64-bit machine sees a different
            # registry and a different Program Files, which is rarely what a deployment wanted.
            { Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'WowAllowed' -DeployMode Silent -AllowWowProcess -InformationAction SilentlyContinue -ErrorAction Stop } | Should -Not -Throw
        }
    }

    Context 'Callbacks' {
        It 'Runs the callbacks registered for either side of a session opening' {
            # PreOpen runs before the session exists and PostOpen once it does, which is what lets an
            # extension prepare something the session needs and then attach to the session itself.
            $script:Order = [System.Collections.Generic.List[System.String]]::new()
            function Test-PreOpenCallback
            {
                $script:Order.Add("pre:$(InModuleScope PSAppDeployToolkit { (Get-ADTDeploymentSessions -ErrorAction Stop).Count })")
            }
            function Test-PostOpenCallback
            {
                $script:Order.Add("post:$(InModuleScope PSAppDeployToolkit { (Get-ADTDeploymentSessions -ErrorAction Stop).Count })")
            }
            Add-ADTModuleCallback -Hookpoint PreOpen -Callback (Get-Command Test-PreOpenCallback) -ErrorAction Stop
            Add-ADTModuleCallback -Hookpoint PostOpen -Callback (Get-Command Test-PostOpenCallback) -ErrorAction Stop
            try
            {
                $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'OpenCallbacks' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
                Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
                $script:Order | Should -Be @('pre:0', 'post:1')
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint PreOpen -ErrorAction Stop
                Clear-ADTModuleCallback -Hookpoint PostOpen -ErrorAction Stop
            }
        }

        It 'Opens no session at all when a PreOpen callback throws' {
            # PreOpen is where an extension says the deployment cannot go ahead, so the session must not be
            # left half open with nothing to close it.
            function Test-FailingPreOpenCallback
            {
                throw 'The callback failed deliberately.'
            }
            Add-ADTModuleCallback -Hookpoint PreOpen -Callback (Get-Command Test-FailingPreOpenCallback) -ErrorAction Stop
            try
            {
                { Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'FailedPreOpen' -DeployMode Silent -InformationAction SilentlyContinue -ErrorAction Stop } | Should -Throw -ExpectedMessage 'The callback failed deliberately.'
                Test-ADTSessionActive | Should -BeFalse
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint PreOpen -ErrorAction Stop
                Close-ADTTestSessions
            }
        }

        It 'Closes the session again and stops when a PostOpen callback throws' {
            # The session is already open and registered by this point, so the failure has to unwind it as
            # well as stop the caller, or the deployment carries on without the session it asked for.
            function Test-FailingPostOpenCallback
            {
                throw 'The callback failed deliberately.'
            }
            Add-ADTModuleCallback -Hookpoint PostOpen -Callback (Get-Command Test-FailingPostOpenCallback) -ErrorAction Stop
            try
            {
                { Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'FailedPostOpen' -DeployMode Silent -InformationAction SilentlyContinue } | Should -Throw -ExpectedMessage 'The callback failed deliberately.'
                Test-ADTSessionActive | Should -BeFalse
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint PostOpen -ErrorAction Stop
                Close-ADTTestSessions
            }
        }

        It 'Closes only the session it was opening when a PostOpen callback throws' {
            # A failing nested session must not leave the caller in the one beneath.
            $outer = Open-Probe -Splat @{ AppName = 'Outer' }
            function Test-FailingPostOpenCallback
            {
                throw 'The callback failed deliberately.'
            }
            Add-ADTModuleCallback -Hookpoint PostOpen -Callback (Get-Command Test-FailingPostOpenCallback) -ErrorAction Stop
            try
            {
                { Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'FailedNestedPostOpen' -DeployMode Silent -InformationAction SilentlyContinue } | Should -Throw -ExpectedMessage 'The callback failed deliberately.'
                InModuleScope PSAppDeployToolkit { (Get-ADTDeploymentSessions -ErrorAction Stop).Count } | Should -Be 1
                (Get-ADTSession -ErrorAction Stop).InstallName | Should -BeExactly $outer.InstallName
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint PostOpen -ErrorAction Stop
                Close-ADTTestSessions
            }
        }

        It 'Runs the callbacks registered for the start of a deployment' {
            # Extensions hook here to set themselves up once the session exists but before the deployment
            # gets going.
            $script:Started = 0
            function Test-OnStartCallback
            {
                $script:Started++
            }
            Add-ADTModuleCallback -Hookpoint OnStart -Callback (Get-Command Test-OnStartCallback) -ErrorAction Stop
            try
            {
                $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'StartCallback' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
                Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
                $script:Started | Should -Be 1
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint OnStart -ErrorAction Stop
            }
        }

        It 'Hands back only the session when the <Hookpoint> callbacks write something' -ForEach @(
            @{ Hookpoint = 'OnStart' }
            @{ Hookpoint = 'PreOpen' }
            @{ Hookpoint = 'PostOpen' }
        ) {
            # A deployment takes what this hands back as its session. A callback's output must not come with it.
            $script:CallbackRan = $false
            function Test-ChattyOpenCallback
            {
                $script:CallbackRan = $true
                'stray output'
            }
            Add-ADTModuleCallback -Hookpoint $Hookpoint -Callback (Get-Command Test-ChattyOpenCallback) -ErrorAction Stop
            try
            {
                $result = @(Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ChattyCallback' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop)
                $result.Count | Should -Be 1
                $result[0] | Should -BeOfType ([PSAppDeployToolkit.Foundation.DeploymentSession])
                $script:CallbackRan | Should -BeTrue
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint $Hookpoint -ErrorAction Stop
                Close-ADTTestSessions
            }
        }
    }
    Context 'Input Validation' {
        It 'Rejects a script directory that does not exist' {
            { Open-Probe -Splat @{ ScriptDirectory = "$TestDrive\NoSuchDirectory" } } | Should -Throw -ErrorId 'InvalidScriptDirectoryParameterValue,Open-ADTSession'
        }

        It 'Rejects an empty application name' {
            { Open-Probe -Splat @{ AppName = '' } } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Rejects a deploy mode it does not know' {
            { Open-Probe -Splat @{ DeployMode = 'NotAMode' } } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Rejects a blank script directory' {
            { Open-Probe -Splat @{ ScriptDirectory = '   ' } } | Should -Throw -ErrorId 'InvalidScriptDirectoryParameterValue,Open-ADTSession'
        }

        It 'Rejects a <Parameter> that is <Description>' -ForEach @(
            @{ Parameter = 'DirFiles'; Description = 'blank'; Value = '   ' }
            @{ Parameter = 'DirFiles'; Description = 'not there'; Value = 'NoSuchDirectory' }
            @{ Parameter = 'DirSupportFiles'; Description = 'blank'; Value = '   ' }
            @{ Parameter = 'DirSupportFiles'; Description = 'not there'; Value = 'NoSuchDirectory' }
        ) {
            # A deployment reads its content from these, so being pointed at nothing has to be reported
            # when the session opens rather than when something first tries to read from it.
            $value = if ($Value.Equals('NoSuchDirectory')) { "$TestDrive\NoSuchDirectory" } else { $Value }
            { Open-Probe -Splat @{ $Parameter = $value } } | Should -Throw -ErrorId "Invalid$($Parameter)ParameterValue,Open-ADTSession"
        }

        It 'Rejects a blank log name' {
            { Open-Probe -Splat @{ LogName = '   ' } } | Should -Throw -ErrorId 'InvalidLogNameParameterValue,Open-ADTSession'
        }

        It 'Rejects a log name the log viewer would not open' {
            # The name has to end in an extension the toolkit writes, so that what it produces is picked
            # up as a log rather than left as an unknown file.
            { Open-Probe -Splat @{ LogName = 'NoExtensionAtAll' } } | Should -Throw -ErrorId 'InvalidLogNameParameterValue,Open-ADTSession'
        }

        It 'Rejects a session class that is not one' {
            # The class is instantiated and handed back to the caller, so it has to be a deployment
            # session or nothing downstream will work.
            { Open-Probe -Splat @{ SessionClass = [System.String] } } | Should -Throw -ErrorId 'InvalidSessionClassParameterValue,Open-ADTSession'
        }

        It 'Rejects a null session class' {
            # Called directly rather than through the helper, so that the refusal is reported against the
            # function under test rather than against the helper doing the splatting.
            { Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'NullClass' -DeployMode Silent -SessionClass $null -InformationAction SilentlyContinue -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Open-ADTSession'
        }
    }

    Context 'Without being told whose scope it is opening in' {
        AfterEach {
            Close-ADTTestSessions
        }

        It 'Falls back to the calling scope' {
            # A deployment script calls this without naming a session state, and the environment variables
            # have to land somewhere for the rest of the script to read them.
            # Opened from a function. Its scope starts with no environment variables.
            function Test-OpenWithoutSessionState
            {
                $null = Open-ADTSession -AppName 'NoSessionState' -DeployMode Silent -InformationAction SilentlyContinue -ErrorAction Stop
                return Get-Variable -Name 'envComputerName' -ValueOnly -ErrorAction Ignore
            }
            Test-OpenWithoutSessionState | Should -BeExactly (Get-ADTEnvironmentTable -ErrorAction Stop).envComputerName
        }
    }

    Context 'Started by a process with no command line to read' {
        It 'Opens without looking for /32 on a command line that is <Description>' -ForEach @(
            @{ Description = 'not there'; Edit = '[Runtime.InteropServices.Marshal]::WriteInt16($parameters, 16 + 12 * [IntPtr]::Size, 0)'; Reported = 'The parent has no command line.' }
            @{ Description = 'in memory nothing has mapped'; Edit = '[Runtime.InteropServices.Marshal]::WriteIntPtr($parameters, 16 + 13 * [IntPtr]::Size, [IntPtr]16)'; Reported = "Reading the parent's command line raised Win32Exception." }
            @{ Description = 'above any memory user code may read'; Edit = '[Runtime.InteropServices.Marshal]::WriteIntPtr($parameters, 16 + 13 * [IntPtr]::Size, [IntPtr]::new([long]-1 -shl (8 * [IntPtr]::Size - 1)))'; Reported = "Reading the parent's command line raised BadImageFormatException." }
            @{ Description = 'out of alignment'; Edit = '[Runtime.InteropServices.Marshal]::WriteIntPtr($parameters, 16 + 13 * [IntPtr]::Size, [IntPtr]::Add([Runtime.InteropServices.Marshal]::ReadIntPtr($parameters, 16 + 13 * [IntPtr]::Size), 1))'; Reported = "Reading the parent's command line raised BadImageFormatException." }
        ) {
            # The session opens under a parent whose command line can't be read.
            $sessionScript = @'
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try
{
    Import-Module -Name '<Helper>'
    Import-ADTModuleUnderTest
    Initialize-ADTTestModule -Path '<Path>'
    $parent = [PSADT.ProcessManagement.ProcessUtilities]::GetParentProcess()
    try { if ($null -eq [PSADT.ProcessManagement.ProcessUtilities]::GetProcessCommandLine($parent.Id)) { 'The parent has no command line.' } } catch { "Reading the parent's command line raised $($_.Exception.InnerException.GetType().Name)." } finally { $parent.Dispose() }

    # Opened from a script block, as a call straight from the command line resets the module, and with it the paths redirected above.
    & {
        $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'NoParentCommandLine' -DeployMode Silent -PassThru -InformationAction SilentlyContinue

        # Said before closing, as closing the last session breaks out of the script.
        'The session opened.'
        Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue
    }
}
catch
{
    # Reported on standard output, where the assertion shows it.
    "Failed: $($_.Exception.Message)"
}
'@
            $parentScript = @'
# Wait until the test has put this process in its job, so that nothing this process starts is left out of it.
$null = [System.Threading.EventWaitHandle]::OpenExisting('<Ready>').WaitOne(60000)

$type = [AppDomain]::CurrentDomain.DefineDynamicAssembly([Reflection.AssemblyName]::new('PSADTCommandLine'), 'Run').DefineDynamicModule('PSADTCommandLine').DefineType('Native', 'Public, Abstract, Sealed')
$type.DefinePInvokeMethod('RtlGetCurrentPeb', 'ntdll.dll', 'Public, Static, PinvokeImpl', 'Standard', [IntPtr], [Type[]]@(), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig')
$type.DefinePInvokeMethod('CreateJobObjectW', 'kernel32.dll', 'Public, Static, PinvokeImpl', 'Standard', [IntPtr], [Type[]]@([IntPtr], [IntPtr]), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig')
$type.DefinePInvokeMethod('SetInformationJobObject', 'kernel32.dll', 'Public, Static, PinvokeImpl', 'Standard', [bool], [Type[]]@([IntPtr], [int], [byte[]], [int]), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig')
$type.DefinePInvokeMethod('AssignProcessToJobObject', 'kernel32.dll', 'Public, Static, PinvokeImpl', 'Standard', [bool], [Type[]]@([IntPtr], [IntPtr]), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig')
$native = $type.CreateType()

# Edit its own command line, at PEB.ProcessParameters and then RTL_USER_PROCESS_PARAMETERS.CommandLine.
$parameters = [Runtime.InteropServices.Marshal]::ReadIntPtr($native::RtlGetCurrentPeb(), 4 * [IntPtr]::Size)
<Edit>

# Join a job only this process holds, set to end what it holds once closed, so ending this process ends the child too.
$limits = [byte[]]::new($(if ([IntPtr]::Size -eq 8) { 144 } else { 112 }))
[BitConverter]::GetBytes(0x2000).CopyTo($limits, 16)
$job = $native::CreateJobObjectW([IntPtr]::Zero, [IntPtr]::Zero)
if (!$native::SetInformationJobObject($job, 9, $limits, $limits.Length) -or !$native::AssignProcessToJobObject($job, [IntPtr]::new(-1)))
{
    throw 'This process could not be put in a job of its own.'
}
& '<PowerShell>' -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand <Session>
exit $LASTEXITCODE
'@
            $encode = { [System.Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($args[0])) }
            $sessionScript = $sessionScript.Replace('<Helper>', [System.IO.Path]::GetFullPath("$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1").Replace("'", "''")).Replace('<Path>', $TestDrive.Replace("'", "''"))
            $readyName = "Local\ADTNoParentCommandLine$([System.Guid]::NewGuid().ToString('N'))"
            $powerShellName = if ($PSVersionTable.PSEdition.Equals('Core'))
            {
                'pwsh.exe'
            }
            else
            {
                'powershell.exe'
            }
            $parentScript = $parentScript.Replace('<PowerShell>', [System.IO.Path]::Combine($PSHOME, $powerShellName).Replace("'", "''")).Replace('<Session>', (& $encode $sessionScript)).Replace('<Ready>', $readyName).Replace('<Edit>', $Edit)

            # Module paths inherited from PowerShell 7 can break Windows PowerShell, and the parent needs no module.
            $startInfo = [System.Diagnostics.ProcessStartInfo]::new("$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe", "-NoLogo -NoProfile -NonInteractive -EncodedCommand $(& $encode $parentScript)")
            $startInfo.UseShellExecute = $false
            $startInfo.RedirectStandardOutput = $true
            $startInfo.RedirectStandardError = $true
            $startInfo.CreateNoWindow = $true
            $null = $startInfo.EnvironmentVariables.Remove('PSModulePath')
            $ready = [System.Threading.EventWaitHandle]::new($false, [System.Threading.EventResetMode]::ManualReset, $readyName)
            $process = $null
            try
            {
                # In the helper job before the parent goes on, with the child too.
                $process = [System.Diagnostics.Process]::Start($startInfo)
                Add-ADTTestHelperProcess -Process $process
                $null = $ready.Set()
                $output = $process.StandardOutput.ReadToEndAsync()
                $errors = $process.StandardError.ReadToEndAsync()
                $process.WaitForExit(120000) | Should -BeTrue -Because 'the session should open within two minutes'
                $process.WaitForExit()
                $lines = $output.Result -split '\r?\n'
                $lines | Should -Contain $Reported -Because $errors.Result
                $lines | Should -Contain 'The session opened.' -Because $errors.Result
            }
            finally
            {
                # Ending the parent ends the child too, through the job the parent put itself in.
                if ($process)
                {
                    if (!$process.HasExited)
                    {
                        $process.Kill()
                    }
                    $process.Dispose()
                }
                $ready.Dispose()
            }
        }
    }
}
