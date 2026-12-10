BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Test-ADTRegistryValue' {
    BeforeAll {
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'TestRegistry', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
        $TestRegistry = (New-Item -Path 'TestRegistry:\TestLocation' -ItemType Directory).PSPath
        New-ItemProperty -LiteralPath $TestRegistry -Name 'Test' -Value 0 -PropertyType DWord | Out-Null

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should return $true' {
            Test-ADTRegistryValue -Key $TestRegistry -Name 'Test' -ErrorAction Stop | Should -BeTrue
        }
        It 'Should return $false' {
            Test-ADTRegistryValue -Key $TestRegistry -Name 'DoesNotExist' -ErrorAction Stop | Should -BeFalse
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Test-ADTRegistryValue -Key $TestRegistry -Name 'Test' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTRegistryValue') } -Times 0 -Exactly
        }

        It 'Answers <Expected> just the once when the value <Case>' -ForEach @(
            @{ Case = 'exists'; ValueName = 'Test'; Expected = $true }
            @{ Case = 'does not exist'; ValueName = 'DoesNotExist'; Expected = $false }
        ) {
            $result = @(Test-ADTRegistryValue -Key $TestRegistry -Name $ValueName -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -Be $Expected
        }

        It 'Closes the key it reads when the value <Case>' -ForEach @(
            @{ Case = 'exists'; ValueName = 'Probe'; Expected = $true }
            @{ Case = 'does not exist'; ValueName = 'DoesNotExist'; Expected = $false }
        ) {
            # A stand-in records its own release in place of a registry key.
            $opened = [System.Collections.Generic.List[System.Object]]::new()
            Mock -ModuleName PSAppDeployToolkit Get-Item {
                $key = [pscustomobject]@{ Property = @('Probe'); Disposed = $false }
                $key | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $this.Disposed = $true }
                $opened.Add($key)
                $key
            }.GetNewClosure()
            Test-ADTRegistryValue -Key $TestRegistry -Name $ValueName -ErrorAction Stop | Should -Be $Expected
            $opened.Count | Should -Be 1
            $opened[0].Disposed | Should -BeTrue
        }
    }

    Context 'Values it has to find or not find' {
        It 'Should find the default value' {
            # Stored under the empty name rather than under '(Default)', so the two have to be mapped.
            $key = (New-Item -Path "TestRegistry:\Default$([System.Guid]::NewGuid().ToString('N'))" -ItemType Directory).PSPath
            $null = New-ItemProperty -LiteralPath $key -Name '(Default)' -Value 'content' -PropertyType String
            Test-ADTRegistryValue -Key $key -Name '(Default)' -ErrorAction Stop | Should -BeTrue
        }

        It 'Should return $false for a key that does not exist' {
            # A missing key is an answer rather than an error, since callers ask this before creating one.
            # Named below a key that does exist, because the path has to name a hive the function can
            # resolve before it can report the key beneath it as absent.
            $key = (New-Item -Path "TestRegistry:\Absent$([System.Guid]::NewGuid().ToString('N'))" -ItemType Directory).PSPath
            Test-ADTRegistryValue -Key "$key\NeverExisted" -Name 'Anything' -ErrorAction Stop | Should -BeFalse
        }

        It 'Should look under the user a SID names' {
            # The SID rewrites HKEY_CURRENT_USER to that user's hive under HKEY_USERS.
            # A value in the caller's hive is found through its SID and not through LocalService's.
            $key = New-Item -Path "TestRegistry:\SidLookup$([System.Guid]::NewGuid().ToString('N'))" -ItemType Directory
            $null = New-ItemProperty -LiteralPath $key.PSPath -Name 'Present' -Value 'yes'
            Test-ADTRegistryValue -Key $key.Name -Name 'Present' -SID (Get-ADTCallerSid).Value -ErrorAction Stop | Should -BeTrue
            Test-ADTRegistryValue -Key $key.Name -Name 'Present' -SID 'S-1-5-19' -ErrorAction Stop | Should -BeFalse
        }
    }

    Context 'Input Validation' {
        It 'Should verify that Key is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Test-ADTRegistryValue'
            }
            { Test-ADTRegistryValue -Key $null -Name 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Test-ADTRegistryValue -Key '' -Name 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Test-ADTRegistryValue -Key " `f`n`r`t`v" -Name 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that Name is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Test-ADTRegistryValue'
            }
            { Test-ADTRegistryValue -Key 'Anything' -Name $null -ErrorAction Stop } | Should @shouldParams
            { Test-ADTRegistryValue -Key 'Anything' -Name '' -ErrorAction Stop } | Should @shouldParams
            { Test-ADTRegistryValue -Key 'Anything' -Name " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that SID is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
            }
            { Test-ADTRegistryValue -Key 'Anything' -Name 'Test' -SID $null -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentValidationError,Test-ADTRegistryValue'
            { Test-ADTRegistryValue -Key 'Anything' -Name 'Test' -SID '' -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Test-ADTRegistryValue'
            { Test-ADTRegistryValue -Key 'Anything' -Name 'Test' -SID " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Test-ADTRegistryValue'
        }
    }
}
