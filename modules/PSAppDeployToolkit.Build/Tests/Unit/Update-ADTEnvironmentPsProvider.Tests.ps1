BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Only a path that carries an entry twice shows the repeat dropped.
    $entries = foreach ($target in 'Machine', 'User')
    {
        ([System.String][PSADT.Utilities.EnvironmentUtilities]::GetEnvironmentVariable('PATH', $target)).Split([System.IO.Path]::PathSeparator, [System.StringSplitOptions]::RemoveEmptyEntries).Trim()
    }
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'PathRepeatsAnEntry', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:PathRepeatsAnEntry = @($entries).Count -ne @($entries | Sort-Object -Unique).Count
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Update-ADTEnvironmentPsProvider' {
    Context 'Functionality' {
        BeforeEach {
            $script:OriginalEnvironment = [System.Environment]::GetEnvironmentVariables()
        }

        AfterEach {
            # The function rewrites the whole process environment from the registry, so everything it
            # touched has to go back exactly as it was found or the rest of the run inherits the damage.
            foreach ($name in @([System.Environment]::GetEnvironmentVariables().Keys))
            {
                if (!$script:OriginalEnvironment.Contains($name))
                {
                    [System.Environment]::SetEnvironmentVariable($name, $null)
                }
            }
            foreach ($entry in $script:OriginalEnvironment.GetEnumerator())
            {
                [System.Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
            }
        }

        It 'Rebuilds a path that was overwritten' {
            # Installers routinely change the machine path, and a deployment carrying on in the same
            # session would otherwise never see the new entries.
            $env:PATH = 'C:\Nothing\Useful'
            Update-ADTEnvironmentPsProvider -ErrorAction Stop
            $env:PATH | Should -Not -BeExactly 'C:\Nothing\Useful'
        }

        It 'Rebuilds the path from both the machine and the user' {
            $env:PATH = 'C:\Nothing\Useful'
            Update-ADTEnvironmentPsProvider -ErrorAction Stop
            $entries = $env:PATH.Split([System.IO.Path]::PathSeparator)
            foreach ($target in 'Machine', 'User')
            {
                foreach ($entry in ([System.String][PSADT.Utilities.EnvironmentUtilities]::GetEnvironmentVariable('PATH', $target)).Split([System.IO.Path]::PathSeparator, [System.StringSplitOptions]::RemoveEmptyEntries))
                {
                    $entries | Should -Contain $entry.Trim() -Because "the $target path carries it"
                }
            }
        }

        It 'Does not repeat an entry the path carries twice' -Skip:(!$script:PathRepeatsAnEntry) {
            # Compared without regard to case, the way the function compares them.
            $env:PATH = 'C:\Nothing\Useful'
            Update-ADTEnvironmentPsProvider -ErrorAction Stop
            $entries = $env:PATH.Split([System.IO.Path]::PathSeparator, [System.StringSplitOptions]::RemoveEmptyEntries)
            @($entries).Count | Should -Be @($entries | Sort-Object -Unique).Count
        }

        It 'Keeps the module directories PowerShell added for itself' {
            $before = $env:PSModulePath.Split([System.IO.Path]::PathSeparator, [System.StringSplitOptions]::RemoveEmptyEntries)
            Update-ADTEnvironmentPsProvider -ErrorAction Stop
            foreach ($entry in $before)
            {
                $env:PSModulePath.Split([System.IO.Path]::PathSeparator) | Should -Contain $entry
            }
        }

        It 'Brings a machine variable back into the session' {
            $env:windir = 'nonsense'
            Update-ADTEnvironmentPsProvider -ErrorAction Stop
            $env:windir | Should -Not -BeExactly 'nonsense'
        }

        It 'Returns nothing' {
            @(Update-ADTEnvironmentPsProvider -ErrorAction Stop).Count | Should -Be 0
        }
    }
}
