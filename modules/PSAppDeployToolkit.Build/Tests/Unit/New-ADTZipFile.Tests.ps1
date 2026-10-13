BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'New-ADTZipFile' {
    BeforeAll {
        function Get-ArchiveEntry
        {
            [CmdletBinding()]
            [OutputType([System.String])]
            param
            (
                [Parameter(Mandatory = $true)]
                [System.String]$Path
            )

            $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
            try
            {
                return $archive.Entries.FullName
            }
            finally
            {
                $archive.Dispose()
            }
        }
    }

    Context 'Creating an archive' {
        BeforeEach {
            $script:Source = "$TestDrive\Source"
            $script:Destination = "$TestDrive\archive.zip"
            Remove-Item -LiteralPath $script:Source, $script:Destination -Recurse -Force -ErrorAction Ignore
            $null = New-Item -Path $script:Source -ItemType Directory -Force
            Set-Content -LiteralPath "$script:Source\one.txt" -Value 'first'
            Set-Content -LiteralPath "$script:Source\two.txt" -Value 'second'
        }

        It 'Writes the archive it was asked for' {
            # Failing to give the archive its folder's permissions is only logged, as an error, whatever -ErrorAction says.
            New-ADTZipFile -LiteralPath $script:Source -DestinationPath $script:Destination -ErrorAction Stop
            Test-Path -LiteralPath $script:Destination -PathType Leaf | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Puts the source content inside it' {
            New-ADTZipFile -Path "$script:Source\*" -DestinationPath $script:Destination -ErrorAction Stop
            Get-ArchiveEntry -Path $script:Destination | Should -Contain 'one.txt'
            Get-ArchiveEntry -Path $script:Destination | Should -Contain 'two.txt'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Replaces an existing archive when forced' {
            New-ADTZipFile -Path "$script:Source\*" -DestinationPath $script:Destination -ErrorAction Stop
            Remove-Item -LiteralPath "$script:Source\two.txt" -Force
            New-ADTZipFile -Path "$script:Source\*" -DestinationPath $script:Destination -Force -ErrorAction Stop
            Get-ArchiveEntry -Path $script:Destination | Should -Not -Contain 'two.txt'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Refuses to overwrite an existing archive otherwise' {
            # Silently replacing an archive would lose whatever a previous step had put in it.
            New-ADTZipFile -Path "$script:Source\*" -DestinationPath $script:Destination -ErrorAction Stop
            { New-ADTZipFile -Path "$script:Source\*" -DestinationPath $script:Destination -ErrorAction Stop } | Should -Throw -ErrorId 'ArchiveFileExists,New-ADTZipFile'
        }

        It 'Adds to an existing archive when updating' {
            New-ADTZipFile -Path "$script:Source\one.txt" -DestinationPath $script:Destination -ErrorAction Stop
            New-ADTZipFile -Path "$script:Source\two.txt" -DestinationPath $script:Destination -Update -ErrorAction Stop
            @(Get-ArchiveEntry -Path $script:Destination).Count | Should -Be 2
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Honours the compression level it was given' {
            # The level is passed straight through to Compress-Archive, so an uncompressed archive of
            # highly compressible content has to come out substantially larger.
            $bulky = "$script:Source\bulky.txt"
            [System.IO.File]::WriteAllText($bulky, [System.String]::new('A', 200kb))
            New-ADTZipFile -Path $bulky -DestinationPath "$TestDrive\optimal.zip" -CompressionLevel Optimal -ErrorAction Stop
            New-ADTZipFile -Path $bulky -DestinationPath "$TestDrive\none.zip" -CompressionLevel NoCompression -ErrorAction Stop
            (Get-Item -LiteralPath "$TestDrive\none.zip").Length | Should -BeGreaterThan (Get-Item -LiteralPath "$TestDrive\optimal.zip").Length
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
    }

    Context 'Removing the source afterwards' {
        BeforeEach {
            $script:Source = "$TestDrive\Consumed"
            $script:Destination = "$TestDrive\consumed.zip"
            Remove-Item -LiteralPath $script:Source, $script:Destination -Recurse -Force -ErrorAction Ignore
            $null = New-Item -Path $script:Source -ItemType Directory -Force
            Set-Content -LiteralPath "$script:Source\one.txt" -Value 'first'
        }

        It 'Leaves the source alone by default' {
            New-ADTZipFile -LiteralPath $script:Source -DestinationPath $script:Destination -ErrorAction Stop
            Test-Path -LiteralPath $script:Source | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Deletes the source when asked to' {
            # Used when archiving a staging folder that has no reason to survive the archive.
            New-ADTZipFile -LiteralPath $script:Source -DestinationPath $script:Destination -RemoveSourceAfterArchiving -ErrorAction Stop
            Test-Path -LiteralPath $script:Source | Should -BeFalse
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Keeps the archive it just wrote' {
            New-ADTZipFile -LiteralPath $script:Source -DestinationPath $script:Destination -RemoveSourceAfterArchiving -ErrorAction Stop
            Test-Path -LiteralPath $script:Destination -PathType Leaf | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
    }

    Context 'WhatIf' {
        It 'Writes nothing' {
            $source = "$TestDrive\Untouched"
            $null = New-Item -Path $source -ItemType Directory -Force
            Set-Content -LiteralPath "$source\one.txt" -Value 'first'
            New-ADTZipFile -LiteralPath $source -DestinationPath "$TestDrive\untouched.zip" -WhatIf -ErrorAction Stop
            Test-Path -LiteralPath "$TestDrive\untouched.zip" | Should -BeFalse
        }

        It 'Leaves the source alone even when told to remove it' {
            $source = "$TestDrive\StillHere"
            $null = New-Item -Path $source -ItemType Directory -Force
            Set-Content -LiteralPath "$source\one.txt" -Value 'first'
            New-ADTZipFile -LiteralPath $source -DestinationPath "$TestDrive\stillhere.zip" -RemoveSourceAfterArchiving -WhatIf -ErrorAction Stop
            Test-Path -LiteralPath $source | Should -BeTrue
        }
    }

    Context 'Input Validation' {
        It 'Refuses the same source twice' {
            { New-ADTZipFile -LiteralPath "$TestDrive\a", "$TestDrive\a" -DestinationPath "$TestDrive\dupe.zip" -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,New-ADTZipFile'
        }

        It 'Refuses a blank destination' {
            { New-ADTZipFile -LiteralPath $TestDrive -DestinationPath '   ' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,New-ADTZipFile'
        }

        It 'Refuses a compression level it cannot pass on' {
            { New-ADTZipFile -LiteralPath $TestDrive -DestinationPath "$TestDrive\bad.zip" -CompressionLevel 'Maximum' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a wildcard source and a literal one together' {
            { New-ADTZipFile -Path "$TestDrive\a" -LiteralPath "$TestDrive\b" -DestinationPath "$TestDrive\both.zip" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
