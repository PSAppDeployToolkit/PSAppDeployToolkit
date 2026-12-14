BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # Only a caller running as SYSTEM sorts the processes it finds by whose they are.
    $script:RunningAsSystem = (Get-ADTCallerSid).IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid)
}
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # Records any stand-in stopped after it was disposed of.
    $script:Found = $null
    Mock -ModuleName PSAppDeployToolkit Stop-Process {
        foreach ($runningApp in $script:Found)
        {
            if ($runningApp.Disposed -and ($InputObject -contains $runningApp.Process))
            {
                $runningApp.DisposedBeforeStop = $true
            }
        }
    }

    # A never-started stand-in for a running app that notes its disposal.
    function New-RunningApp
    {
        param
        (
            [Parameter(Mandatory = $true)]
            [System.String]$Description,

            [Parameter(Mandatory = $false)]
            [System.Security.Principal.SecurityIdentifier]$SID
        )

        $runningApp = [pscustomobject]@{ Description = $Description; Process = [System.Diagnostics.Process]::new(); SID = $SID; Disposed = $false; DisposedBeforeStop = $false }
        $runningApp | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $this.Disposed = $true }
        return $runningApp
    }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Show-ADTInstallationWelcome' {
    # Stand-ins keep dialogs off screen and the machine's apps open.
    Context 'In a silent deployment' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'WelcomeSilent' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop

            # Stand in for the client, keeping any dialog from reaching the user.
            $script:ShowsSomething = { $ShowModalDialog -or $ShowProgressDialog -or $ShowBalloonTip -or $InitCloseAppsDialog -or $PromptToCloseApps -or $MinimizeAllWindows }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { } -ParameterFilter $script:ShowsSomething
            $script:Absent = @{ Name = "adtnosuchprocess$([System.Guid]::NewGuid().ToString('N'))" }
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Closes nothing and shows nothing' {
            { Show-ADTInstallationWelcome -CloseProcesses $script:Absent -Silent -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Returns nothing' {
            # Callers branch on a deferral result, so anything returned from the silent path would have a
            # deployment take a branch nobody chose.
            @(Show-ADTInstallationWelcome -CloseProcesses $script:Absent -Silent -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Can be called more than once' {
            { 1..2 | ForEach-Object { Show-ADTInstallationWelcome -CloseProcesses $script:Absent -Silent -ErrorAction Stop } } | Should -Not -Throw
        }

        It 'Accepts several processes to look for' {
            { Show-ADTInstallationWelcome -CloseProcesses $script:Absent, @{ Name = 'adtnosuchprocesseither'; Description = 'Not Running' } -Silent -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Closes each process it stops, once it has stopped it' {
            $script:Found = (New-RunningApp -Description 'Pester 1'), (New-RunningApp -Description 'Pester 2')
            Mock -ModuleName PSAppDeployToolkit Get-ADTRunningProcesses { $script:Found }

            Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Silent -ErrorAction Stop

            Should -Invoke -ModuleName PSAppDeployToolkit Stop-Process -Times 1 -Exactly
            $script:Found | Where-Object { !$_.Disposed -or $_.DisposedBeforeStop } | ForEach-Object -MemberName Description | Should -BeNullOrEmpty
        }
    }

    Context 'In an interactive deployment' {
        BeforeAll {
            # The prompt's user, an administrator who may close every process found.
            $script:User = [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $true)
        }

        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { $script:User }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { $true }
            Mock -ModuleName PSAppDeployToolkit Test-ADTClientServerActive { $false }

            # Each check for running processes is answered by the next of these in turn.
            $script:Checks = [System.Collections.Generic.Queue[System.Object]]::new()
            Mock -ModuleName PSAppDeployToolkit Get-ADTRunningProcesses { if ($script:Checks.Count) { $script:Checks.Dequeue() } }
        }

        It 'Closes every set of processes it found by the time it returns' {
            # What each check finds, ending with one app the user couldn't close.
            $script:Found = 1..5 | & { process { New-RunningApp -Description "Pester $_" } }
            $script:Checks.Enqueue($script:Found[0..1])
            $script:Checks.Enqueue($script:Found[2..3])
            $script:Checks.Enqueue(@())
            $script:Checks.Enqueue($script:Found[4])
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Close } -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }

            Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Title 'Pester' -Subtitle 'Pester' -ErrorAction Stop

            $script:Checks.Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Stop-Process -Times 3 -Exactly
            $script:Found | Where-Object { !$_.Disposed -or $_.DisposedBeforeStop } | ForEach-Object -MemberName Description | Should -BeNullOrEmpty
        }

        It 'Closes the processes it holds when the prompt times out' {
            $script:Found = New-RunningApp -Description 'Pester'
            $script:Checks.Enqueue($script:Found)
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Timeout } -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }

            Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Title 'Pester' -Subtitle 'Pester' -PassThru -ErrorAction Stop | Should -Be ([PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Timeout)
            $script:Found.Disposed | Should -BeTrue
        }

        It 'Hands back nothing from the disk space prompt it shows, <Asked>' -ForEach @(
            @{ Asked = 'without -PassThru'; PassThru = $false }
            @{ Asked = 'with -PassThru'; PassThru = $true }
        ) {
            # The stopping prompt is answered with its timeout result.
            Mock -ModuleName PSAppDeployToolkit Get-ADTFreeDiskSpace { 0 }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.CustomDialogResult]::DefaultResult } -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }

            # Called inside a loop. The function breaks out of the enclosing loop when done.
            $output = foreach ($attempt in 1)
            {
                Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Title 'Pester' -Subtitle 'Pester' -CheckDiskSpace -RequiredDiskSpace 1 -PassThru:$PassThru -ErrorAction Stop
            }

            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter { $Options -is [PSADT.UserInterface.DialogOptions.CustomDialogOptions] } -Times 1 -Exactly
            @($output).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself, for the answer <Answer> under -ErrorAction <Preference>' -ForEach @(
            @{ Answer = 'Close'; Preference = 'Stop' }
            @{ Answer = 'Close'; Preference = 'Continue' }
            @{ Answer = 'Timeout'; Preference = 'Stop' }
            @{ Answer = 'Timeout'; Preference = 'Continue' }
            @{ Answer = 'Defer'; Preference = 'Stop' }
            @{ Answer = 'Defer'; Preference = 'Continue' }
        ) {
            # Each answer leaves the function outside its catches.
            $script:Found = New-RunningApp -Description 'Pester'
            $script:Checks.Enqueue($script:Found)
            $answer = [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::$Answer
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { $answer }.GetNewClosure() -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }
            $splat = @{ CloseProcesses = @{ Name = 'anything' }; Title = 'Pester'; Subtitle = 'Pester'; PassThru = $true; ErrorAction = $Preference }
            if ($Answer -eq 'Defer')
            {
                $splat.AllowDefer = $true
            }
            $failure = { Show-ADTInstallationWelcome @splat | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Show-ADTInstallationWelcome') } -Times 0 -Exactly
        }

        It 'Closes the processes it leaves out as belonging to someone else' -Skip:(!$script:RunningAsSystem) {
            # Running as SYSTEM for a user who is not an administrator, only the user's own processes are kept.
            $user = [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false)
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { $user }.GetNewClosure()
            $script:Found = (New-RunningApp -Description 'Pester Mine' -SID $user.SID), (New-RunningApp -Description 'Pester Theirs' -SID ([System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1002'))
            $script:Checks.Enqueue($script:Found)
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Timeout } -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }

            Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Title 'Pester' -Subtitle 'Pester' -PassThru -ErrorAction Stop | Should -Be ([PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Timeout)
            $script:Found | Where-Object { !$_.Disposed } | ForEach-Object -MemberName Description | Should -BeNullOrEmpty
        }
    }

    Context 'In an interactive deployment session' {
        BeforeAll {
            # The session, user and dialog are stood in for and show nothing.
            $script:User = [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $true)
            $script:Session = [pscustomobject]@{ DeployAppScriptSessionState = $null; DeploymentType = [PSAppDeployToolkit.Foundation.DeploymentType]::Install; InstallTitle = 'Pester' }
            $script:Session | Add-Member -MemberType ScriptMethod -Name IsNonInteractive -Value { $false }
            $script:Session | Add-Member -MemberType ScriptMethod -Name IsSilent -Value { $false }
        }

        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Test-ADTSessionActive { $true }
            Mock -ModuleName PSAppDeployToolkit Get-ADTSession { $script:Session }
            Mock -ModuleName PSAppDeployToolkit Get-ADTDeferHistory { }
            Mock -ModuleName PSAppDeployToolkit Set-ADTDeferHistory { }
            Mock -ModuleName PSAppDeployToolkit Close-ADTSession { }
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { $script:User }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { $true }
            Mock -ModuleName PSAppDeployToolkit Test-ADTClientServerActive { $false }
            $script:Checks = [System.Collections.Generic.Queue[System.Object]]::new()
            Mock -ModuleName PSAppDeployToolkit Get-ADTRunningProcesses { if ($script:Checks.Count) { $script:Checks.Dequeue() } }
        }

        It 'Hands back <Answer> just the once with -PassThru, recording it but leaving the session to the caller' -ForEach @(
            @{ Answer = 'Timeout' }
            @{ Answer = 'Defer' }
        ) {
            # The deferral used to go unrecorded under -PassThru. -DeferTimes never ran out.
            $script:Found = New-RunningApp -Description 'Pester'
            $script:Checks.Enqueue($script:Found)
            $answer = [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::$Answer
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { $answer }.GetNewClosure() -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }
            $result = @(Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Subtitle 'Pester' -AllowDefer -DeferTimes 2 -PassThru -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -Be $answer
            Should -Invoke -ModuleName PSAppDeployToolkit Set-ADTDeferHistory -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Close-ADTSession -Times 0 -Exactly
        }

        It 'Records the run interval from the <Answer> itself, not from when the prompt opened' -ForEach @(
            @{ Answer = 'Timeout' }
            @{ Answer = 'Defer' }
        ) {
            # The prompt stays up a moment before it's answered.
            $script:Found = New-RunningApp -Description 'Pester'
            $script:Checks.Enqueue($script:Found)
            $script:AnsweredAt = $null
            $script:Answer = [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::$Answer
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { Start-Sleep -Milliseconds 50; $script:AnsweredAt = [System.DateTime]::Now; $script:Answer } -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }
            $null = Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Subtitle 'Pester' -AllowDefer -DeferTimes 2 -DeferRunInterval ([System.TimeSpan]::FromHours(1)) -PassThru -ErrorAction Stop
            $script:AnsweredAt | Should -Not -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Set-ADTDeferHistory -Times 1 -Exactly -ParameterFilter { $DeferRunIntervalLastTime -ge $script:AnsweredAt }
        }

        It 'Exits gracefully while the deferral run interval has not passed since the last deferral' {
            # The last deferral is compared as an instant, not as a local time.
            # Local arithmetic on this UTC time goes wrong only east of UTC.
            $lastTime = [System.DateTime]::UtcNow.AddMinutes(-50)
            $deferExitCode = (Get-ADTConfig -ErrorAction Stop).UI.DeferExitCode
            Mock -ModuleName PSAppDeployToolkit Get-ADTDeferHistory { [PSAppDeployToolkit.Foundation.DeferHistory]::new($null, $null, $lastTime, $null) }.GetNewClosure()

            # Closing the session breaks out of the nearest loop.
            do
            {
                Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Subtitle 'Pester' -AllowDefer -DeferTimes 2 -DeferRunInterval ([System.TimeSpan]::FromHours(1)) -ErrorAction Stop
            }
            while ($false)
            Should -Invoke -ModuleName PSAppDeployToolkit Close-ADTSession -Times 1 -Exactly -ParameterFilter { $ExitCode -eq $deferExitCode }
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -Times 0 -Exactly -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }
        }

        It 'Logs that it skips the disk space check when the deployment has no files to size it from' {
            # A catch-all used to skip it without a word, along with any other failure on the way.
            Mock -ModuleName PSAppDeployToolkit Get-ADTSessionCacheScriptDirectory { throw [System.IO.DirectoryNotFoundException]::new('No Files folder.') }
            Show-ADTInstallationWelcome -Silent -CheckDiskSpace -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { $Message -like 'Skipping the disk space check*' }
        }

        It 'Runs the OnDefer callbacks before handing back a deferral with -PassThru' {
            $script:Found = New-RunningApp -Description 'Pester'
            $script:Checks.Enqueue($script:Found)
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Defer } -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }
            $script:CallbackRan = $false
            function Test-DeferCallback
            {
                $script:CallbackRan = $true
            }
            Add-ADTModuleCallback -Hookpoint OnDefer -Callback (Get-Command Test-DeferCallback) -ErrorAction Stop
            try
            {
                Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Subtitle 'Pester' -AllowDefer -DeferTimes 2 -PassThru -ErrorAction Stop | Should -Be ([PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Defer)
                $script:CallbackRan | Should -BeTrue
                Should -Invoke -ModuleName PSAppDeployToolkit Close-ADTSession -Times 0 -Exactly
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint OnDefer -ErrorAction Stop
            }
        }

        It 'Hands back nothing an OnDefer callback writes' {
            # A deferral without -PassThru runs the OnDefer callbacks before closing the session, and hands nothing back.
            $script:Found = New-RunningApp -Description 'Pester'
            $script:Checks.Enqueue($script:Found)
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.CloseAppsDialogResult]::Defer } -ParameterFilter { $PesterBoundParameters.ContainsKey('ShowModalDialog') }
            $script:CallbackRan = $false
            function Test-ChattyDeferCallback
            {
                $script:CallbackRan = $true
                'stray output'
            }
            Add-ADTModuleCallback -Hookpoint OnDefer -Callback (Get-Command Test-ChattyDeferCallback) -ErrorAction Stop
            try
            {
                @(Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Subtitle 'Pester' -AllowDefer -DeferTimes 2 -ErrorAction Stop).Count | Should -Be 0
                $script:CallbackRan | Should -BeTrue
                Should -Invoke -ModuleName PSAppDeployToolkit Close-ADTSession -Times 1 -Exactly
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint OnDefer -ErrorAction Stop
            }
        }
    }

    Context 'Input Validation' {
        It 'Requires a title and subtitle outside a session, and nothing else' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationWelcome) | Should -BeFalse
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationWelcome) -Parameter Title, Subtitle | Should -BeTrue
        }

        It 'Refuses deferral in a silent run' {
            # There is nobody to defer, so asking for both is a contradiction rather than a preference.
            { Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Title 'Pester' -Subtitle 'Pester' -Silent -AllowDefer -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Show-ADTInstallationWelcome'
        }

        It 'Refuses a countdown longer than a day' {
            { Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Title 'Pester' -Subtitle 'Pester' -CloseProcessesCountdown ([System.TimeSpan]::FromDays(2)) -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidCloseProcessesCountdownParameterValue,Show-ADTInstallationWelcome'
        }

        It 'Refuses a forced countdown longer than a day' {
            { Show-ADTInstallationWelcome -CloseProcesses @{ Name = 'anything' } -Title 'Pester' -Subtitle 'Pester' -ForceCloseProcessesCountdown ([System.TimeSpan]::FromDays(2)) -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidForceCloseProcessesCountdownParameterValue,Show-ADTInstallationWelcome'
        }
    }
}
