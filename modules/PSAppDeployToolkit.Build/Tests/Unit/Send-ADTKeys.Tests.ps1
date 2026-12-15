BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Send-ADTKeys' {
    # Only windows that cannot exist are addressed. Sending keystrokes to a real window would type into
    # whatever the machine running the tests happens to have open.
    Context 'When no window matches' {
        BeforeAll {
            $script:AbsentTitle = "ADTNoSuchWindow$([System.Guid]::NewGuid().ToString('N'))"

            # Stand in for the signed-in user the lookup needs.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }

            # Stand in for the client, keeping keystrokes away from every window.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { } -ParameterFilter { $SendKeys }

            # The stand-in answers the window lookup too, finding nothing.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
        }

        It 'Does not object' {
            { Send-ADTKeys -WindowTitle $script:AbsentTitle -Keys 'abc' -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter { $SendKeys } -Times 0 -Exactly
        }

        It 'Says it found no window' {
            Send-ADTKeys -WindowTitle $script:AbsentTitle -Keys 'abc' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -ceq 'No windows matching the specified input were discovered.' } -Times 1 -Exactly
        }

        It 'Returns nothing' {
            @(Send-ADTKeys -WindowTitle $script:AbsentTitle -Keys 'abc' -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Does not object to a window handle nothing owns' {
            # A handle that has gone stale between being looked up and being used is the ordinary case,
            # not an exceptional one.
            { Send-ADTKeys -WindowHandle ([System.IntPtr]::new(-1)) -Keys 'abc' -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter { $SendKeys } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        BeforeAll {
            # A binding that slipped through would otherwise reach the desktop.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
        }

        It 'Requires keys to send' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Send-ADTKeys) -Parameter WindowTitle | Should -BeFalse
        }

        It 'Requires a window to send them to' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Send-ADTKeys) -Parameter Keys | Should -BeFalse
        }

        It 'Refuses a title and a handle together' {
            { Send-ADTKeys -WindowTitle 'Anything' -WindowHandle ([System.IntPtr]::new(1)) -Keys 'abc' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a wait that is not a duration' {
            { Send-ADTKeys -WindowTitle 'Anything' -Keys 'abc' -WaitDuration 'a while' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
