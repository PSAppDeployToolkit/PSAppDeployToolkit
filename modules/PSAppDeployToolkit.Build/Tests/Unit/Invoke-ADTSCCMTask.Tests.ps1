BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Invoke-ADTSCCMTask' {
    Context 'Functionality' {
        It 'Triggers nothing with -WhatIf' {
            # Stands in for the client, in case -WhatIf stops holding the call back.
            Mock -ModuleName PSAppDeployToolkit Invoke-CimMethod { }
            Invoke-ADTSCCMTask -ScheduleId HardwareInventory -WhatIf -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit -CommandName Invoke-CimMethod -Times 0 -Exactly
        }

        It 'Asks the client for every task by its schedule GUID' {
            # The GUID's last group is the task's value in hexadecimal.
            Mock -ModuleName PSAppDeployToolkit Invoke-CimMethod { [pscustomobject]@{ ReturnValue = 0 } }
            $scheduleIds = [System.Enum]::GetValues([PSADT.ConfigMgr.TriggerScheduleId])
            foreach ($scheduleId in $scheduleIds)
            {
                Invoke-ADTSCCMTask -ScheduleId $scheduleId -ErrorAction Stop
                $expected = '{00000000-0000-0000-0000-' + ([System.Int32]$scheduleId).ToString('x12') + '}'
                Should -Invoke -ModuleName PSAppDeployToolkit -CommandName Invoke-CimMethod -Times 1 -Exactly -ParameterFilter { $PesterBoundParameters['Arguments']['sScheduleID'] -eq $expected } -Because "$scheduleId should be asked for as $expected"
            }
            Should -Invoke -ModuleName PSAppDeployToolkit -CommandName Invoke-CimMethod -Times $scheduleIds.Count -Exactly
        }

        It 'Reports a client that is not there' -Skip:(!!(Get-CimInstance -Namespace 'ROOT\CCM' -ClassName SMS_Client -ErrorAction Ignore)) {
            # Skipped where a Configuration Manager client is installed, since triggering a real task is a
            # change to the machine rather than something to assert against.
            { Invoke-ADTSCCMTask -ScheduleId HardwareInventory -ErrorAction Stop } | Should -Throw -ErrorId 'HRESULT 0x8004100e,Invoke-ADTSCCMTask'
        }
    }

    Context 'Input Validation' {
        It 'Requires a task to trigger' {
            Test-ADTMandatoryParameter -Command (Get-Command Invoke-ADTSCCMTask) -Parameter ScheduleId | Should -BeTrue
        }

        It 'Refuses a task it does not know' {
            { Invoke-ADTSCCMTask -ScheduleId 'NotATask' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Invoke-ADTSCCMTask'
        }
    }
}
