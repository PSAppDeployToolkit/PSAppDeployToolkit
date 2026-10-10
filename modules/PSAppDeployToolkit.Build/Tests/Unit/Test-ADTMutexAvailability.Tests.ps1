
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Test-ADTMutexAvailability' {
    Context 'Functionality' {
        It 'Should return $true when the mutex is not locked' {
            $mutexName = $null
            $maxAttempts = 100
            $attempt = 0
            $mutex = $null
            $isMutexLocked = $false
            while ($attempt -lt $maxAttempts)
            {
                $attempt++
                $mutexName = "Global\PSADT_Pester_$([System.Guid]::NewGuid().Guid)"
                try
                {
                    $mutex = [System.Threading.Mutex]::new($false, $mutexName)
                    if ($isMutexLocked = $mutex.WaitOne(1))
                    {
                        break
                    }
                }
                finally
                {
                    if ($null -ne $mutex)
                    {
                        if ($isMutexLocked)
                        {
                            $mutex.ReleaseMutex()
                        }
                        $mutex.Dispose()
                        $mutex = $null
                    }
                }
            }
            if (-not $isMutexLocked)
            {
                throw "Failed to acquire an unlocked mutex after $maxAttempts attempts."
            }

            Test-ADTMutexAvailability -MutexName $mutexName | Should -BeTrue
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
                Test-ADTMutexAvailability -MutexName $mutexName | Should -BeFalse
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
            # Held on another thread, as above, so that this one finds the installer's mutex taken.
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

                # The installer service's msiexec and one installing a package, reduced to the members the function
                # uses, each noting whether it was disposed.
                $service = [pscustomobject]@{ FileName = [System.IO.FileInfo]"$env:SystemRoot\System32\msiexec.exe"; ArgumentList = [System.String[]]('/V'); Disposed = $false }
                $installing = [pscustomobject]@{ FileName = [System.IO.FileInfo]"$env:SystemRoot\System32\msiexec.exe"; ArgumentList = [System.String[]]('/i', 'Pester.msi'); Disposed = $false }
                $service, $installing | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $this.Disposed = $true }
                Mock -ModuleName PSAppDeployToolkit Get-ADTRunningProcesses { $service; $installing }.GetNewClosure()
                Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

                Test-ADTMutexAvailability -MutexName 'Global\_MSIExecute' -ErrorAction Stop | Should -BeFalse
                Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { ($Message -join ' ').Contains("[$env:SystemRoot\System32\msiexec.exe /i Pester.msi]") }

                # Each holds a handle to its process, the one not named included.
                $service.Disposed | Should -BeTrue
                $installing.Disposed | Should -BeTrue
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
        It 'Should return $true when the mutex does not exist' {
            $mutexName = $null
            $maxAttempts = 100
            $attempt = 0
            $foundNonExistentMutex = $false
            $mutex = $null
            while ($attempt -lt $maxAttempts)
            {
                $attempt++
                try
                {
                    $mutexName = "Global\PSADT_Pester_$([System.Guid]::NewGuid().Guid)"
                    $mutex = [System.Threading.Mutex]::OpenExisting($mutexName)
                }
                catch [System.Threading.WaitHandleCannotBeOpenedException]
                {
                    # The named mutex does not exist.
                    $foundNonExistentMutex = $true
                    break
                }
                catch
                {
                    # Intentionally ignore all other exceptions and
                    # continue searching for a non-existent mutex name.
                    continue
                }
                finally
                {
                    if ($null -ne $mutex)
                    {
                        $mutex.Dispose()
                        $mutex = $null
                    }
                }
            }
            if (-not $foundNonExistentMutex)
            {
                throw "Failed to find a non-existent mutex name after $maxAttempts attempts."
            }

            Test-ADTMutexAvailability -MutexName $mutexName | Should -BeTrue
        }
    }

    Context 'Input validation' {
        It 'Should validate that MutexName is between 1 and 260 characters long' {
            { Test-ADTMutexAvailability -MutexName 'A' } | Should -Not -Throw
            { Test-ADTMutexAvailability -MutexName '' } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Test-ADTMutexAvailability'

            { Test-ADTMutexAvailability -MutexName ('A' * 260) } | Should -Not -Throw
            { Test-ADTMutexAvailability -MutexName ('A' * 261) } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Test-ADTMutexAvailability'
        }
        It 'Should validate that MutexWaitTime is not null' {
            { Test-ADTMutexAvailability -MutexName 'test' -MutexWaitTime $null } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentTransformationError,Test-ADTMutexAvailability'
        }
    }
}
