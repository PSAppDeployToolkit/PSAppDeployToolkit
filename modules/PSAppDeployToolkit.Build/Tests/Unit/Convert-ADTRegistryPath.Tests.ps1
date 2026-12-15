BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Convert-ADTRegistryPath' {
    BeforeAll {
        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

        # A SID belonging to nobody: converting a key for the account already behind HKEY_CURRENT_USER is
        # a no-op, so the caller's own SID would skip the rewrite. 'S-1-5-18' stopped standing in for
        # another user the moment the suite was run as LocalSystem.
        $script:OtherUserSid = 'S-1-5-21-1111111111-2222222222-3333333333-1001'
    }

    Context 'Functionality' {
        It 'Should return Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE' {
            Convert-ADTRegistryPath -Key 'HKLM\SOFTWARE' -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE'
            Convert-ADTRegistryPath -Key 'HKLM:\SOFTWARE' -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE'
            Convert-ADTRegistryPath -Key 'HKEY_LOCAL_MACHINE\SOFTWARE' -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE'
        }
        It 'Should rewrite a user key to the HKEY_USERS hive of the SID it was given' {
            $expected = "Microsoft.PowerShell.Core\Registry::HKEY_USERS\$script:OtherUserSid\SOFTWARE"
            Convert-ADTRegistryPath -Key 'HKCU\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop | Should -Be $expected
            Convert-ADTRegistryPath -Key 'HKCU:\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop | Should -Be $expected
            Convert-ADTRegistryPath -Key 'HKEY_CURRENT_USER\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop | Should -Be $expected
        }

        It 'Should leave a user key alone for the SID already behind it' {
            # HKEY_CURRENT_USER is that account's hive already, so there is nothing to rewrite. This is the
            # case the tests above used to hit by accident whenever the suite ran as the named account.
            $caller = (Get-ADTCallerSid).Value
            Convert-ADTRegistryPath -Key 'HKCU\SOFTWARE' -SID $caller -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\SOFTWARE'
        }
        It 'Should return Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node' -Skip:(![System.Environment]::Is64BitProcess) {
            Convert-ADTRegistryPath -Key 'HKLM\SOFTWARE' -Wow6432Node -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node'
            Convert-ADTRegistryPath -Key 'HKLM:\SOFTWARE' -Wow6432Node -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node'
            Convert-ADTRegistryPath -Key 'HKEY_LOCAL_MACHINE\SOFTWARE' -Wow6432Node -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node'
        }

        It 'Should honour -Wow6432Node for a key that names its provider' -Skip:(![System.Environment]::Is64BitProcess) {
            # The provider used to be stripped only after the view was applied.
            Convert-ADTRegistryPath -Key 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Foo' -Wow6432Node -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Foo'
            Convert-ADTRegistryPath -Key 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Foo' -Wow6432Node -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Foo'
        }

        It 'Should keep a key whose name holds a double colon' {
            # Everything up to the last double colon used to be taken for the provider.
            Convert-ADTRegistryPath -Key 'HKCU:\Software\X\Vendor::App' -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\Software\X\Vendor::App'
            Convert-ADTRegistryPath -Key 'Registry::HKEY_CURRENT_USER\Software\X\Vendor::App' -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\Software\X\Vendor::App'
        }

        It 'Should expand a short hive name behind a provider' {
            Convert-ADTRegistryPath -Key 'Registry::HKLM\SOFTWARE\Foo' -ErrorAction Stop | Should -Be 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Foo'
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Convert-ADTRegistryPath -Key 'HKLM\SOFTWARE' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Convert-ADTRegistryPath') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Should verify that Key is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Convert-ADTRegistryPath'
            }
            { Convert-ADTRegistryPath -Key $null -ErrorAction Stop } | Should @shouldParams
            { Convert-ADTRegistryPath -Key '' -ErrorAction Stop } | Should @shouldParams
            { Convert-ADTRegistryPath -Key " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that SID is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
            }
            { Convert-ADTRegistryPath -Key 'Anything' -SID $null -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentValidationError,Convert-ADTRegistryPath'
            { Convert-ADTRegistryPath -Key 'Anything' -SID '' -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Convert-ADTRegistryPath'
            { Convert-ADTRegistryPath -Key 'Anything' -SID " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Convert-ADTRegistryPath'
        }
        It 'Should verify that the registry hive is HKEY_CURRENT_USER when the -SID parameter is provided' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.InvalidOperationException]
                ErrorId = 'SidSpecifiedForNonUserRegistryHive,Convert-ADTRegistryPath'
            }
            { Convert-ADTRegistryPath -Key 'HKLM\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop } | Should @shouldParams
            { Convert-ADTRegistryPath -Key 'HKLM:\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop } | Should @shouldParams
            { Convert-ADTRegistryPath -Key 'HKEY_LOCAL_MACHINE\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop } | Should @shouldParams
            { Convert-ADTRegistryPath -Key 'HKEY_LOCAL_MACHINE:\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop } | Should @shouldParams
            { Convert-ADTRegistryPath -Key 'HKEY_CURRENT_USER:\SOFTWARE' -SID $script:OtherUserSid -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that the registry hive provided is a valid registry hive' {
            { Convert-ADTRegistryPath -Key 'HKCC:\TestLocation' -ErrorAction Stop } | Should -Not -Throw
            { Convert-ADTRegistryPath -Key 'HKCU:\TestLocation' -ErrorAction Stop } | Should -Not -Throw
            { Convert-ADTRegistryPath -Key 'HKCR:\TestLocation' -ErrorAction Stop } | Should -Not -Throw
            { Convert-ADTRegistryPath -Key 'HKLM:\TestLocation' -ErrorAction Stop } | Should -Not -Throw
            { Convert-ADTRegistryPath -Key 'HKPD:\TestLocation' -ErrorAction Stop } | Should -Not -Throw
            { Convert-ADTRegistryPath -Key 'HKU:\TestLocation' -ErrorAction Stop } | Should -Not -Throw
            { Convert-ADTRegistryPath -Key 'TestRegistry:\TestLocation' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.ArgumentException]) -ErrorId 'RegistryKeyValueInvalid,Convert-ADTRegistryPath'
        }
    }
}
