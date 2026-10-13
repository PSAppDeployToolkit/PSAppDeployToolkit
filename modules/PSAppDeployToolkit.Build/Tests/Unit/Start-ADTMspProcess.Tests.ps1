BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Start-ADTMspProcess' {
    # Contract only. Applying a patch changes installed software on the machine running the tests.
    Context 'Input Validation' {
        It 'Refuses a patch that is not there' {
            { Start-ADTMspProcess -FilePath "$TestDrive\NeverExisted.msp" -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMspProcess'
        }

        It 'Requires a patch to apply' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Start-ADTMspProcess) | Should -BeFalse
        }

        It 'Refuses a blank path' {
            { Start-ADTMspProcess -FilePath '   ' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
