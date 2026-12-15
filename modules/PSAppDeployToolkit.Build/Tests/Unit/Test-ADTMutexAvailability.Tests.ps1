
BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # A real installation needs elevation. The test that runs one is gated on it.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'IsElevated', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:IsElevated = Test-ADTCallerElevated
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Test-ADTMutexAvailability' {
    Context 'Functionality' {
        It 'Should return $true when the mutex is not locked' {
            # Held open but not owned, the name exists with nobody holding it.
            $mutexName = "Global\PSADT_Pester_$([System.Guid]::NewGuid().Guid)"
            $mutex = [System.Threading.Mutex]::new($false, $mutexName)
            try
            {
                Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
                Test-ADTMutexAvailability -MutexName $mutexName -ErrorAction Stop | Should -BeTrue
                Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '* is available for an exclusive lock.' } -Times 1 -Exactly
            }
            finally
            {
                $mutex.Dispose()
            }
        }
        It 'Should return $true when the mutex does not exist' {
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            Test-ADTMutexAvailability -MutexName "Global\PSADT_Pester_$([System.Guid]::NewGuid().Guid)" -ErrorAction Stop | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '* is available for an exclusive lock.' } -Times 1 -Exactly
        }
        It 'Should return $false when the mutex is locked' {
            # Named mutex ownership is thread-affine, so WaitOne() re-enters and returns $true on the thread
            # already holding it. Acquired on a background thread so the test thread sees it unavailable.
            $mutexName = "Global\PSADT_Pester_$([System.Guid]::NewGuid().Guid)"
            $mutexHoldTimeout = 30000
            $mutexAcquireTimeoutMs = 5000
            $mutexAcquired = [System.Threading.ManualResetEventSlim]::new($false)
            $cts = [System.Threading.CancellationTokenSource]::new()
            $ps = [System.Management.Automation.PowerShell]::Create()
            ($ps.Runspace = [System.Management.Automation.Runspaces.RunspaceFactory]::CreateRunspace()).Open()
            $ps.Runspace.SessionStateProxy.SetVariable('mutexName', $mutexName)
            $ps.Runspace.SessionStateProxy.SetVariable('mutexAcquired', $mutexAcquired)
            $ps.Runspace.SessionStateProxy.SetVariable('cts', $cts)
            $ps.Runspace.SessionStateProxy.SetVariable('mutexHoldTimeout', $mutexHoldTimeout)
            $asyncResult = $ps.AddScript({
                    try
                    {
                        $mutex = [System.Threading.Mutex]::new($false, $mutexName)
                        if ($mutex.WaitOne(1))
                        {
                            $mutexAcquired.Set()
                            [void]$cts.Token.WaitHandle.WaitOne($mutexHoldTimeout)
                            $mutex.ReleaseMutex()
                        }
                    }
                    finally
                    {
                        if ($null -ne $mutex)
                        {
                            $mutex.Dispose()
                        }
                    }
                }).BeginInvoke()
            if (-not $mutexAcquired.Wait($mutexAcquireTimeoutMs))
            {
                throw "Background PowerShell instance failed to acquire a lock on the mutex [$mutexName]."
            }
            try
            {
                Test-ADTMutexAvailability -MutexName $mutexName -ErrorAction Stop | Should -BeFalse
            }
            finally
            {
                $cts.Cancel()
                $null = $ps.EndInvoke($asyncResult)
                $ps.Runspace.Dispose()
                $ps.Dispose()
                $cts.Dispose()
                $mutexAcquired.Dispose()
            }
        }
        It 'Should return $false and name the MSI installation holding the installer mutex' {
            # Held on another thread, leaving the installer's mutex taken for this one.
            $mutexAcquired = [System.Threading.ManualResetEventSlim]::new($false)
            $cts = [System.Threading.CancellationTokenSource]::new()
            $ps = [System.Management.Automation.PowerShell]::Create()
            ($ps.Runspace = [System.Management.Automation.Runspaces.RunspaceFactory]::CreateRunspace()).Open()
            $ps.Runspace.SessionStateProxy.SetVariable('mutexAcquired', $mutexAcquired)
            $ps.Runspace.SessionStateProxy.SetVariable('cts', $cts)
            $asyncResult = $ps.AddScript({
                    try
                    {
                        $mutex = [System.Threading.Mutex]::new($false, 'Global\_MSIExecute')
                        if ($mutex.WaitOne(1000))
                        {
                            $mutexAcquired.Set()
                            [void]$cts.Token.WaitHandle.WaitOne(30000)
                            $mutex.ReleaseMutex()
                        }
                    }
                    finally
                    {
                        if ($null -ne $mutex)
                        {
                            $mutex.Dispose()
                        }
                    }
                }).BeginInvoke()
            try
            {
                if (-not $mutexAcquired.Wait(5000))
                {
                    Set-ItResult -Skipped -Because 'the installer mutex could not be taken to test against'
                }

                # A real msiexec that never runs, installing by its command line.
                $installing = Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList '/i Pester.msi'
                try
                {
                    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

                    Test-ADTMutexAvailability -MutexName 'Global\_MSIExecute' -ErrorAction Stop | Should -BeFalse
                    Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { ($Message -join ' ').Contains("[`"$env:SystemRoot\System32\msiexec.exe`" /i Pester.msi]") }
                }
                finally
                {
                    $installing.Dispose()
                }
            }
            finally
            {
                $cts.Cancel()
                $null = $ps.EndInvoke($asyncResult)
                $ps.Runspace.Dispose()
                $ps.Dispose()
                $cts.Dispose()
                $mutexAcquired.Dispose()
            }
        }
        It 'Should return $false and name the MSI installation holding the installer mutex during a real installation' -Skip:(!$script:IsElevated) {
            # Probe the mutex directly, skipping while another installation holds it.
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            $existing = $null
            $taken = $false
            if ([System.Threading.Mutex]::TryOpenExisting('Global\_MSIExecute', [ref]$existing))
            {
                try
                {
                    $taken = !$existing.WaitOne(0)
                    if (!$taken)
                    {
                        $existing.ReleaseMutex()
                    }
                }
                catch [System.Threading.AbandonedMutexException]
                {
                    $existing.ReleaseMutex()
                }
                finally
                {
                    $existing.Dispose()
                }
            }
            if ($taken)
            {
                Set-ItResult -Skipped -Because 'another installation is already in progress'
            }

            # Events in the global namespace reach the service's custom action.
            $readyName = "Global\PSADTPester$([System.Guid]::NewGuid().ToString('N'))"
            $releaseName = "Global\PSADTPester$([System.Guid]::NewGuid().ToString('N'))"
            $ready = [System.Threading.EventWaitHandle]::new($false, [System.Threading.EventResetMode]::ManualReset, $readyName)
            $release = [System.Threading.EventWaitHandle]::new($false, [System.Threading.EventResetMode]::ManualReset, $releaseName)
            try
            {
                # A unique copy of the test package whose custom action runs as SYSTEM.
                # It signals once mid-install, then fails once released.
                $package = "$TestDrive\HoldsTheInstallerMutex.msi"
                Copy-Item -LiteralPath "$PSScriptRoot\..\Assets\PSAppDeployToolkit Test MSI.msi" -Destination $package -Force
                $installer = New-Object -ComObject WindowsInstaller.Installer
                $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($package, 1))
                try
                {
                    foreach ($propertyName in 'ProductCode', 'UpgradeCode')
                    {
                        Set-ADTMsiProperty -Database $database -PropertyName $propertyName -PropertyValue "{$([System.Guid]::NewGuid().ToString().ToUpperInvariant())}" -ErrorAction Stop
                    }
                    $command = "`$ready = [System.Threading.EventWaitHandle]::OpenExisting('$readyName'); `$release = [System.Threading.EventWaitHandle]::OpenExisting('$releaseName'); `$null = `$ready.Set(); `$null = `$release.WaitOne(120000); exit 1"
                    $target = '"{0}\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -EncodedCommand {1}' -f $env:SystemRoot, [System.Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($command))
                    foreach ($query in ('INSERT INTO `CustomAction` (`Action`, `Type`, `Source`, `Target`) VALUES (''PSADTHoldInstallerMutex'', 3106, ''TARGETDIR'', ''{0}'')' -f $target), 'INSERT INTO `InstallExecuteSequence` (`Action`, `Sequence`) VALUES (''PSADTHoldInstallerMutex'', 1510)')
                    {
                        $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
                        try
                        {
                            $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
                        }
                        finally
                        {
                            $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
                            $null = [System.Runtime.InteropServices.Marshal]::ReleaseComObject($view)
                        }
                    }
                    $null = $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null)
                }
                finally
                {
                    $null = [System.Runtime.InteropServices.Marshal]::ReleaseComObject($database)
                    $null = [System.Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
                }

                # Installed quietly in the helper job, waited on until the custom action runs.
                $installing = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList '/i', "`"$package`"", '/qn' -PassThru
                Add-ADTTestHelperProcess -Process $installing
                try
                {
                    if (!$ready.WaitOne(90000))
                    {
                        throw 'The installation never reached the custom action that holds the installer mutex.'
                    }

                    Test-ADTMutexAvailability -MutexName 'Global\_MSIExecute' -MutexWaitTime ([System.TimeSpan]::FromSeconds(1)) -ErrorAction Stop | Should -BeFalse
                    Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { ($Message -join ' ').Contains($package) }
                }
                finally
                {
                    # The released custom action fails, and the installation rolls back.
                    $null = $release.Set()
                    if (!$installing.WaitForExit(120000))
                    {
                        $installing.Kill()
                    }
                    $installing.Dispose()
                }
            }
            finally
            {
                $ready.Dispose()
                $release.Dispose()
            }
        }
    }

    Context 'Input validation' {
        It 'Should validate that MutexName is between 1 and 260 characters long' {
            { Test-ADTMutexAvailability -MutexName 'A' -ErrorAction Stop } | Should -Not -Throw
            { Test-ADTMutexAvailability -MutexName '' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Test-ADTMutexAvailability'

            { Test-ADTMutexAvailability -MutexName ('A' * 260) -ErrorAction Stop } | Should -Not -Throw
            { Test-ADTMutexAvailability -MutexName ('A' * 261) -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Test-ADTMutexAvailability'
        }
        It 'Refuses a negative wait time of <Case>' -ForEach @(
            @{ Case = 'a number, read as seconds'; Wait = -1 }
            @{ Case = 'two milliseconds'; Wait = [System.TimeSpan]::FromMilliseconds(-2) }
        ) {
            # A held mutex used to be reported free.
            { Test-ADTMutexAvailability -MutexName 'test' -MutexWaitTime $Wait -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidMutexWaitTimeParameterValue,Test-ADTMutexAvailability'
        }

        It 'Refuses a wait time longer than Int32.MaxValue milliseconds' {
            # A held mutex used to be reported free.
            $wait = [System.TimeSpan]::FromMilliseconds([System.Int32]::MaxValue) + [System.TimeSpan]::FromMilliseconds(1)
            { Test-ADTMutexAvailability -MutexName 'test' -MutexWaitTime $wait -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidMutexWaitTimeParameterValue,Test-ADTMutexAvailability'
        }

        It 'Accepts -1 milliseconds as an indefinite wait' {
            # The wait ends at once on a mutex nobody holds.
            Test-ADTMutexAvailability -MutexName "ADTNoSuchMutex$([System.Guid]::NewGuid().ToString('N'))" -MutexWaitTime ([System.Threading.Timeout]::InfiniteTimeSpan) -ErrorAction Stop | Should -BeTrue
        }

        It 'Should validate that MutexWaitTime is not null' {
            { Test-ADTMutexAvailability -MutexName 'test' -MutexWaitTime $null -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentTransformationError,Test-ADTMutexAvailability'
        }
    }
}
