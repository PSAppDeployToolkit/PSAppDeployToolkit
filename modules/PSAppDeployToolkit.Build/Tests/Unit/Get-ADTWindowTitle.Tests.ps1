BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Every assertion below enumerates the windows of the logged-on session, and the context stands one of its
    # own up to assert against. A run with nobody logged on, or one from session zero, has neither available.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'CallerOwnsItsSession', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:CallerOwnsItsSession = (Get-ADTLoggedOnUser -ErrorAction Stop | & { process { if ($_.IsCurrentSession) { return $_ } } } | Select-Object -First 1 -ExpandProperty SID) -eq (Get-ADTCallerSid)
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTWindowTitle' {
    Context 'Functionality' -Skip:(!$script:CallerOwnsItsSession) {
        BeforeAll {
            # Stand up a window this test owns. Sampling whichever window happened to sort first meant asserting
            # against a title that any application is free to change while the run is still in progress.
            $script:SampleTitle = "ADTWindowTitleTest_$([System.Guid]::NewGuid().ToString('N'))"

            # The child sets this event once its form is on screen.
            $readyName = "Local\PSADT.Tests.$([System.Guid]::NewGuid().ToString('N'))"
            $script:SampleReady = [System.Threading.EventWaitHandle]::new($false, [System.Threading.EventResetMode]::ManualReset, $readyName)
            $script:SampleProcess = Start-Process -FilePath (Get-ADTPowerShellProcessPath) -PassThru -ArgumentList @(
                '-NoProfile'
                '-NonInteractive'
                '-Command'
                "Add-Type -AssemblyName System.Windows.Forms; `$ready = [System.Threading.EventWaitHandle]::OpenExisting('$readyName'); `$form = [System.Windows.Forms.Form]::new(); `$form.Text = '$script:SampleTitle'; `$form.add_Shown({ [System.Void]`$ready.Set() }); [System.Void]`$form.ShowDialog()"
            )

            # The form never closes by itself, so it is ended once this PowerShell process has gone, should AfterAll never run.
            Add-ADTTestHelperProcess -Process $script:SampleProcess

            # Bounded, so a child that never shows its form fails the context.
            if (!$script:SampleReady.WaitOne([System.TimeSpan]::FromSeconds(30)))
            {
                throw "The test window [$script:SampleTitle] did not appear within 30 seconds."
            }
            $script:Sample = @(Get-ADTWindowTitle -WindowTitle $script:SampleTitle -ErrorAction Stop) | Select-Object -First 1
            $script:Windows = @(Get-ADTWindowTitle -ErrorAction Stop)
        }

        AfterAll {
            if ($script:SampleProcess -and !$script:SampleProcess.HasExited)
            {
                $script:SampleProcess.Kill()
                $null = $script:SampleProcess.WaitForExit(5000)
            }
            $script:SampleReady.Dispose()
        }

        It 'Returns the windows open in the user session' {
            $script:Windows.Count | Should -BeGreaterThan 0
            $script:Windows[0] | Should -BeOfType ([PSADT.WindowManagement.WindowInfo])
        }

        It 'Reports the owning process for each window' {
            foreach ($window in $script:Windows)
            {
                $window.ParentProcessId | Should -BeGreaterThan 0
                $window.ParentProcess | Should -Not -BeNullOrEmpty
                $window.WindowHandle | Should -Not -Be ([System.IntPtr]::Zero)
            }
        }

        It 'Matches the title as a regular expression, not a wildcard' {
            # Documented as regex matching, and worth pinning: the same intent written as a wildcard is an
            # invalid pattern rather than a broader match.
            $needle = [System.Text.RegularExpressions.Regex]::Escape($script:Sample.WindowTitle)
            @(Get-ADTWindowTitle -WindowTitle $needle -ErrorAction Stop).WindowTitle | Should -Contain $script:Sample.WindowTitle
            @(Get-ADTWindowTitle -WindowTitle ".*$needle.*" -ErrorAction Stop).WindowTitle | Should -Contain $script:Sample.WindowTitle
        }

        It 'Anchors like a regular expression' {
            $needle = [System.Text.RegularExpressions.Regex]::Escape($script:Sample.WindowTitle)
            @(Get-ADTWindowTitle -WindowTitle "^$needle$" -ErrorAction Stop).WindowTitle | Should -Contain $script:Sample.WindowTitle
        }

        It 'Filters by <Parameter>' -ForEach @(
            @{ Parameter = 'ParentProcess' }
            @{ Parameter = 'ParentProcessId' }
            @{ Parameter = 'WindowHandle' }
        ) {
            $splat = @{ $Parameter = $script:Sample.$Parameter }
            $found = @(Get-ADTWindowTitle @splat -ErrorAction Stop)
            $found.Count | Should -BeGreaterThan 0
            $found.WindowHandle | Should -Contain $script:Sample.WindowHandle
        }

        It 'Returns nothing when the title matches no window' {
            @(Get-ADTWindowTitle -WindowTitle 'ADTNoSuchWindowTitleExists12345' -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Returns nothing for a process id that owns no window' {
            @(Get-ADTWindowTitle -ParentProcessId 4 -ErrorAction Stop).Count | Should -Be 0
        }
    }

    Context 'Handing back what it finds' {
        BeforeAll {
            # The user and the client are stood in for, so that no window has to be put on screen to be found.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [pscustomobject]@{ WindowTitle = 'Pester' } } -ParameterFilter { $PesterBoundParameters.ContainsKey('GetProcessWindowInfo') }
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTWindowTitle -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTWindowTitle') } -Times 0 -Exactly
        }
    }
}
