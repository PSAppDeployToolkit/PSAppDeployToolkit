BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Get-ADTRegistryKey' {
    BeforeAll {
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'TestRegistry', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
        $TestRegistry = (New-Item -Path 'TestRegistry:\TestLocation' -ItemType Directory).PSPath
        New-Item -Path "$TestRegistry\Empty" -ItemType Container
        New-ItemProperty -LiteralPath $TestRegistry -Name 'EnvironmentVariable' -Value '%WinDir%\System32\cmd.exe' -PropertyType ExpandString | Out-Null

        function Compare-ADTRegistry
        {
            [CmdletBinding()]
            [OutputType([System.Boolean])]
            param
            (
                [Parameter(Mandatory = $true, ValueFromPipeline = $true, Position = 0)]
                [ValidateNotNullOrEmpty()]
                $Left,

                [Parameter(Mandatory = $true, Position = 1)]
                [ValidateNotNullOrEmpty()]
                $Right
            )

            process
            {
                foreach ($property in $Left.PSObject.Properties)
                {
                    if ($property.MemberType -ne [System.Management.Automation.PSMemberTypes]::NoteProperty)
                    {
                        continue
                    }

                    if (-not $Right.PSObject.Properties.Name.Contains($property.Name))
                    {
                        return $false
                    }

                    if ($property.Value -ne $Right.($property.Name))
                    {
                        return $false
                    }
                }

                foreach ($property in $Right.PSObject.Properties)
                {
                    if ($property.MemberType -ne [System.Management.Automation.PSMemberTypes]::NoteProperty)
                    {
                        continue
                    }

                    if (-not $Left.PSObject.Properties.Name.Contains($property.Name))
                    {
                        return $false
                    }

                    if ($property.Value -ne $Left.($property.Name))
                    {
                        return $false
                    }
                }

                return $true
            }
        }

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should return the same output as Get-ItemProperty' {
            $left = Get-ADTRegistryKey -LiteralPath $TestRegistry -ErrorAction Stop
            $right = Get-ItemProperty -LiteralPath $TestRegistry
            Compare-ADTRegistry -Left $left -Right $right | Should -BeTrue
        }
        It 'Should return an empty registry key if it exists' {
            Get-ADTRegistryKey -LiteralPath "$TestRegistry\Empty" -ErrorAction Stop | Should -BeNull
            Get-ADTRegistryKey -LiteralPath "$TestRegistry\Empty" -ReturnEmptyKeyIfExists -ErrorAction Stop | Should -Not -BeNull
        }
        It 'Should not expand environment variables' {
            Get-ADTRegistryKey -LiteralPath $TestRegistry -Name 'EnvironmentVariable' -ErrorAction Stop | Should -Be "$env:WinDir\System32\cmd.exe"
            Get-ADTRegistryKey -LiteralPath $TestRegistry -Name 'EnvironmentVariable' -DoNotExpandEnvironmentNames -ErrorAction Stop | Should -Be '%WinDir%\System32\cmd.exe'
        }
        It 'Should return $null when the property does not exist' {
            Get-ADTRegistryKey -LiteralPath $TestRegistry -Name 'DoesNotExist' -ErrorAction Stop | Should -BeNull
        }

        It 'Hands back each key once when its first read fails part way' {
            # The read is retried once for a race with a writer, and a first read that fails after some keys gives none.
            $wild = (New-Item -Path "$TestRegistry\Wild" -ItemType Directory -Force).PSPath
            foreach ($name in 'A', 'B')
            {
                $null = New-Item -Path "$wild\$name" -ItemType Directory -Force
                $null = New-ItemProperty -LiteralPath "$wild\$name" -Name 'Value' -Value $name
            }
            $calls = @{ Count = 0 }
            Mock -ModuleName PSAppDeployToolkit Get-Item {
                $calls.Count++
                if ($calls.Count -eq 1)
                {
                    Microsoft.PowerShell.Management\Get-Item -LiteralPath "$wild\A"
                    throw 'No more data is available.'
                }
                Microsoft.PowerShell.Management\Get-Item -Path "$wild\*"
            }.GetNewClosure()
            $keys = @(Get-ADTRegistryKey -Path "$wild\*" -ErrorAction Stop)
            $keys.Count | Should -Be 2
            ($keys.Value | Sort-Object) -join ',' | Should -BeExactly 'A,B'
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTRegistryKey -LiteralPath $TestRegistry -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTRegistryKey') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Should verify that Path is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTRegistryKey'
            }
            { Get-ADTRegistryKey -Path $null -ErrorAction Stop } | Should @shouldParams
            { Get-ADTRegistryKey -Path '' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTRegistryKey -Path " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that LiteralPath is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTRegistryKey'
            }
            { Get-ADTRegistryKey -LiteralPath $null -ErrorAction Stop } | Should @shouldParams
            { Get-ADTRegistryKey -LiteralPath '' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTRegistryKey -LiteralPath " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that Name is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTRegistryKey'
            }
            { Get-ADTRegistryKey -Path $TestRegistry -Name $null -ErrorAction Stop } | Should @shouldParams
            { Get-ADTRegistryKey -Path $TestRegistry -Name '' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTRegistryKey -Path $TestRegistry -Name " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that SID is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
            }
            { Get-ADTRegistryKey -LiteralPath $TestRegistry -SID $null -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentValidationError,Get-ADTRegistryKey'
            { Get-ADTRegistryKey -LiteralPath $TestRegistry -SID '' -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Get-ADTRegistryKey'
            { Get-ADTRegistryKey -LiteralPath $TestRegistry -SID " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Get-ADTRegistryKey'
        }
    }
}
