BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'New-ADTFolder' {
    BeforeAll {
        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should create a new folder if the LiteralPath provided does not exist' {
            New-ADTFolder -LiteralPath "$TestDrive\NewFolder" -ErrorAction Stop
            Test-Path -LiteralPath "$TestDrive\NewFolder" -PathType Container | Should -BeTrue
        }
        It 'Does not overwrite an existing folder' {
            New-Item -Path "$TestDrive\NewFolder\test.txt" -ItemType File -Force | Out-Null
            Set-Content -Path "$TestDrive\NewFolder\test.txt" -Value 'original content'

            New-ADTFolder -LiteralPath "$TestDrive\NewFolder" -ErrorAction Stop

            Test-Path -LiteralPath "$TestDrive\NewFolder" -PathType Container | Should -BeTrue

            "$TestDrive\NewFolder\test.txt" | Should -FileContentMatchExactly '^original content$'
        }
        It 'Should pass through the new folder' {
            # When the folder doesn't already exist
            $item = New-ADTFolder -LiteralPath "$TestDrive\NewNewFolder" -PassThru -ErrorAction Stop
            $item | Should -BeOfType ([System.IO.DirectoryInfo])
            $item.FullName | Should -Be "$TestDrive\NewNewFolder"
            $item.Exists | Should -BeTrue

            # When the folder already exists
            $item2 = New-ADTFolder -LiteralPath "$TestDrive\NewNewFolder" -PassThru -ErrorAction Stop
            $item2 | Should -BeOfType ([System.IO.DirectoryInfo])
            $item2.FullName | Should -Be "$TestDrive\NewNewFolder"
            $item2.Exists | Should -BeTrue
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped. Should can't tell a null from nothing.
            @(New-ADTFolder -LiteralPath "$TestDrive\QuietFolder" -ErrorAction Stop).Count | Should -Be 0
            Test-Path -LiteralPath "$TestDrive\QuietFolder" -PathType Container | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            # A new folder, made by the function itself.
            $failure = { New-ADTFolder -LiteralPath "$TestDrive\Downstream$Preference" -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'New-ADTFolder') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Should verify that LiteralPath is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTFolder'
            }
            { New-ADTFolder -LiteralPath $null -ErrorAction Stop } | Should @shouldParams
            { New-ADTFolder -LiteralPath '' -ErrorAction Stop } | Should @shouldParams
            { New-ADTFolder -LiteralPath " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that LiteralPath is a valid path' {
            $invalidFileName = [System.IO.Path]::GetInvalidFileNameChars() -join ''
            { New-ADTFolder -LiteralPath $invalidFileName -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.DriveNotFoundException]) -ErrorId 'DriveNotFound,New-ADTFolder'
            # The message and the ErrorId prefix both differ between Windows PowerShell and PowerShell 7,
            # so this matches only on the part they share.
            { New-ADTFolder -LiteralPath "$Env:SystemDrive\$invalidFileName" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.ArgumentException]) -ErrorId '*,New-ADTFolder'
        }
        It 'Reports a path it cannot test under the error action it is given' {
            # The test of the path used to fail before the function's own error handling.
            $invalidFileName = [System.IO.Path]::GetInvalidFileNameChars() -join ''
            { New-ADTFolder -LiteralPath "$Env:SystemDrive\$invalidFileName" -ErrorAction SilentlyContinue } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like 'Failed to create folder*' } -Times 1 -Exactly
        }
        It 'Should accept pipeline input for the LiteralPath parameter' {
            { [PSCustomObject]@{ LiteralPath = "$TestDrive\NewFolder" } | New-ADTFolder -ErrorAction Stop } | Should -Not -Throw
            { [PSCustomObject]@{ Path = "$TestDrive\NewFolder" } | New-ADTFolder -ErrorAction Stop } | Should -Not -Throw
            { [PSCustomObject]@{ PSPath = "$TestDrive\NewFolder" } | New-ADTFolder -ErrorAction Stop } | Should -Not -Throw
        }
    }
}
