BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # The host running this test is guaranteed to be there, which a shell or explorer is not. Read once
    # rather than in each test, since every read is a Process object that has to be closed again.
    $script:SelfName = [System.IO.Path]::GetFileNameWithoutExtension((Get-ADTCallerProcessPath))

    function New-Definition
    {
        param
        (
            [Parameter(Mandatory = $true)]
            [System.String]$Name
        )

        return [PSADT.ProcessManagement.ProcessDefinition]::new($Name)
    }
}

Describe 'Get-ADTRunningProcesses' {
    Context 'Functionality' {
        BeforeEach {
            $script:Running = $null
        }

        AfterEach {
            # Each process found holds an open handle to it, which disposing of it closes.
            if ($script:Running)
            {
                $script:Running.Dispose()
            }
        }

        It 'Hands back each process it found on its own' {
            # Unrolled, so that a filter downstream weighs each process rather than passing or dropping them all together.
            $suspended = Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\PING.EXE"
            try
            {
                $script:Running = @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name $script:SelfName), (New-Definition -Name 'PING') -ErrorAction Stop)
                $kept = @($script:Running | Where-Object { $_.Process.Id -eq $suspended.Id })
                $kept.Count | Should -Be 1
                $kept[0].GetType() | Should -Be ([PSADT.ProcessManagement.RunningProcessInfo])

                # Every one was handed down, so none was disposed of.
                $suspended.CountOtherHandles() | Should -BeGreaterThan 0
            }
            finally
            {
                $suspended.Dispose()
            }
        }

        It 'Disposes of the processes a downstream command stops it before handing down' {
            # Select-Object stops the pipeline once it has the one it asked for, so the rest are never handed down.
            $suspended = @(1..3 | ForEach-Object { Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\PING.EXE" })
            try
            {
                $script:Running = @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name 'PING') -ErrorAction Stop | Select-Object -First 1)
                $script:Running.Count | Should -Be 1
                foreach ($process in $suspended)
                {
                    if ($process.Id -eq $script:Running[0].Process.Id)
                    {
                        $process.CountOtherHandles() | Should -BeGreaterThan 0
                    }
                    else
                    {
                        $process.CountOtherHandles() | Should -Be 0
                    }
                }
            }
            finally
            {
                foreach ($process in $suspended)
                {
                    $process.Dispose()
                }
            }
        }

        It 'Disposes of the processes it has yet to hand down when a downstream command fails' {
            # The one the failing command was given is that command's to dispose of, so it is left open.
            $suspended = @(1..3 | ForEach-Object { Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\PING.EXE" })
            try
            {
                { Get-ADTRunningProcesses -ProcessObject (New-Definition -Name 'PING') -ErrorAction Stop | ForEach-Object { $script:Running = $_; throw 'A downstream failure.' } } | Should -Throw -ExpectedMessage 'A downstream failure.'
                foreach ($process in $suspended)
                {
                    if ($process.Id -eq $script:Running.Process.Id)
                    {
                        $process.CountOtherHandles() | Should -BeGreaterThan 0
                    }
                    else
                    {
                        $process.CountOtherHandles() | Should -Be 0
                    }
                }
            }
            finally
            {
                foreach ($process in $suspended)
                {
                    $process.Dispose()
                }
            }
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Not wrapped in a MethodInvocationException, so that a caller catching it by type or ID still matches it.
            $failure = { Get-ADTRunningProcesses -ProcessObject (New-Definition -Name $script:SelfName) -ErrorAction Stop | ForEach-Object { $script:Running = $_; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }

        It 'Disposes of every process it found when it fails before handing any down' {
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { throw 'A logging failure.' } -ParameterFilter { $Message -like 'The following processes are running*' }
            $suspended = @(1..3 | ForEach-Object { Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\PING.EXE" })
            try
            {
                { Get-ADTRunningProcesses -ProcessObject (New-Definition -Name 'PING') -ErrorAction Stop } | Should -Throw -ExpectedMessage 'A logging failure.'
                foreach ($process in $suspended)
                {
                    $process.CountOtherHandles() | Should -Be 0
                }
            }
            finally
            {
                foreach ($process in $suspended)
                {
                    $process.Dispose()
                }
            }
        }

        It 'Finds a process that is running' {
            $script:Running = @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name $script:SelfName) -ErrorAction Stop)
            $script:Running.Count | Should -BeGreaterThan 0
            $script:Running[0] | Should -BeOfType ([PSADT.ProcessManagement.RunningProcessInfo])
        }

        It 'Reports the process it found' {
            $script:Running = @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name $script:SelfName) -ErrorAction Stop)
            $script:Running.Process.Id | Should -Contain $PID
        }

        It 'Fills in a description for what it found' {
            # The description is what a close-applications prompt shows the user, so an empty one would
            # leave them looking at a blank row.
            $script:Running = @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name $script:SelfName) -ErrorAction Stop)
            $script:Running[0].Description | Should -Not -BeNullOrEmpty
        }

        It 'Returns nothing when no such process is running' {
            @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name 'ADTNoSuchProcessIsRunning12345') -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Takes more than one definition at a time' {
            $script:Running = @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name $script:SelfName), (New-Definition -Name 'ADTNoSuchProcessIsRunning12345') -ErrorAction Stop)
            $script:Running.Count | Should -BeGreaterThan 0
        }

        It 'Takes the definition through its -ProcessObject alias' {
            # The parameter is named ProcessDefinition; the toolkit's own callers use the alias.
            $script:Running = @(Get-ADTRunningProcesses -ProcessObject (New-Definition -Name $script:SelfName) -ErrorAction Stop)
            $script:Running.Count | Should -BeGreaterThan 0
        }
    }
}
