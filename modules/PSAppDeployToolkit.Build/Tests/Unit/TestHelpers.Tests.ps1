BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    $script:HelperNames = @((Get-Module -Name PSAppDeployToolkit.TestHelpers).ExportedFunctions.Keys)
    $script:BuildModuleNames = @(Get-ChildItem -LiteralPath "$PSScriptRoot\..\..\Private", "$PSScriptRoot\..\..\Public" -Filter *.ps1 | Select-Object -ExpandProperty BaseName)
}

Describe 'PSAppDeployToolkit.TestHelpers' {
    Context 'The names it exports' {
        It 'Shares none of them with the build module' {
            # The build module marks its own functions read-only as it loads and the unit tests run inside
            # its session state, so a helper sharing a name cannot be written: the import fails and takes
            # the discovery of every test file asking for the helpers with it.
            $shared = @($script:HelperNames | & { process { if ($script:BuildModuleNames -contains $_) { return $_ } } })
            $shared | Should -BeNullOrEmpty -Because "the build module defines them too and locks them: [$($shared -join ', ')]"
        }

        It 'Exports something, so the comparison above is not vacuous' {
            $script:HelperNames | Should -Not -BeNullOrEmpty
            $script:BuildModuleNames | Should -Not -BeNullOrEmpty
        }
    }

    Context 'Removing the test application entries' {
        BeforeAll {
            # Other runs' entries are written by hand, under the names their runs would give them.
            $script:UninstallRoot = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
        }

        It 'Removes an entry this run wrote' {
            $key = "$script:UninstallRoot\$(New-ADTTestApplicationName)"
            $null = New-Item -Path $key -Force
            Remove-ADTTestApplicationEntries
            Test-Path -LiteralPath $key | Should -BeFalse
        }

        It 'Removes an entry from a run whose process has gone' {
            # This process with a start time it never had stands for a reused identifier.
            $key = "$script:UninstallRoot\ADTTestApplication_$($PID)_1_$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path $key -Force
            Remove-ADTTestApplicationEntries
            Test-Path -LiteralPath $key | Should -BeFalse
        }

        It 'Leaves an entry from a run still going, until that run ends' {
            # A suspended process stands in for the other run.
            $writer = Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\PING.EXE" -ArgumentList '-n 1 127.0.0.1'
            try
            {
                $process = Get-Process -Id $writer.Id
                try
                {
                    $startTime = $process.StartTime.ToFileTimeUtc()
                }
                finally
                {
                    $process.Dispose()
                }
                $key = "$script:UninstallRoot\$('ADTTestApplication_{0}_{1:x}_{2}' -f $writer.Id, $startTime, [System.Guid]::NewGuid().ToString('N'))"
                $null = New-Item -Path $key -Force
                Remove-ADTTestApplicationEntries
                Test-Path -LiteralPath $key | Should -BeTrue
            }
            finally
            {
                $writer.Dispose()
            }
            Remove-ADTTestApplicationEntries
            Test-Path -LiteralPath $key | Should -BeFalse
        }
    }

    Context 'Closing the sessions a test left open' {
        BeforeAll {
            Import-ADTModuleUnderTest
        }

        It 'Gives up after ten closes that leave a session open' {
            # Stands in for a close that never takes its session off the stack.
            Mock -ModuleName PSAppDeployToolkit.TestHelpers Test-ADTSessionActive { $true }
            Mock -ModuleName PSAppDeployToolkit.TestHelpers Close-ADTSession { }
            { Close-ADTTestSessions } | Should -Throw -ExpectedMessage 'Sessions were still open after ten closes.'
            Should -Invoke -ModuleName PSAppDeployToolkit.TestHelpers Close-ADTSession -Times 10 -Exactly
        }
    }
}
