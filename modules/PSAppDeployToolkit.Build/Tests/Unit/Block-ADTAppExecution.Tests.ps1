BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # Read before the tests are found, for the skip below.
    $script:IsElevated = Test-ADTCallerElevated
}
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Block-ADTAppExecution' {
    # Blocking registers a scheduled task and writes Image File Execution Options entries for the
    # machine, neither of which can be confined to a test, so every test stops before any of that.
    Context 'Input Validation' {
        It 'Requires processes to block' {
            Test-ADTMandatoryParameter -Command (Get-Command Block-ADTAppExecution) -Parameter Processes | Should -BeTrue
        }

        It 'Requires a session to block them for' {
            # The scheduled task it registers is named after the deployment, and unblocking finds it again
            # by that name, so there is nothing to key the block to without one.
            { Block-ADTAppExecution -Processes @{ Name = 'anything' } -ErrorAction Stop } | Should -Throw -ErrorId 'ADTModuleNotInitialized,Block-ADTAppExecution'
        }

        It 'Refuses a window position it does not know' {
            { Block-ADTAppExecution -Processes @{ Name = 'anything' } -WindowLocation 'Nowhere' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Block-ADTAppExecution'
        }
    }

    Context 'Cleaning up a previous block' {
        BeforeAll {
            # Only these tests open a session, which needs the module initialized.
            Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
            Initialize-ADTTestModule -Path $TestDrive
        }

        BeforeEach {
            $deploy = "$TestDrive\Deploy$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path "$deploy\Files" -ItemType Directory -Force
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'BlockCleanup' -DeployMode Silent -ScriptDirectory $deploy -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
            Mock -ModuleName PSAppDeployToolkit Get-ScheduledTask { [Microsoft.Management.Infrastructure.CimInstance]::new('MSFT_ScheduledTask') }
            Mock -ModuleName PSAppDeployToolkit Unblock-ADTAppExecution { }

            # A stand-in that stops the block once the cleanup is done.
            Mock -ModuleName PSAppDeployToolkit Test-ADTClientServerActive { throw 'Stopped after the cleanup.' }
        }

        AfterEach {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Cleans up a previous block only when it may, under -WhatIf:<WhatIf>' -ForEach @(
            @{ WhatIf = $false; Times = 1 }
            @{ WhatIf = $true; Times = 0 }
        ) -Skip:(!$script:IsElevated) {
            { Block-ADTAppExecution -Processes @{ Name = 'PSADTNoSuchProcess' } -WhatIf:$WhatIf -ErrorAction Stop } | Should -Throw -ExpectedMessage 'Stopped after the cleanup.'
            Should -Invoke -ModuleName PSAppDeployToolkit Unblock-ADTAppExecution -Times $Times -Exactly
        }
    }
}
