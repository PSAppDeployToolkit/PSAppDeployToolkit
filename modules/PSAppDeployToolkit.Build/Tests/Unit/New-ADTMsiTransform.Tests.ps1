BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # The package built for the tests. Each test edits a copy.
    $script:Source = "$PSScriptRoot\..\Assets\PSAppDeployToolkit Test MSI.msi"
}
Describe 'New-ADTMsiTransform' {
    BeforeEach {
        $script:Package = "$TestDrive\Package$([System.Guid]::NewGuid().ToString('N')).msi"
        Copy-Item -LiteralPath $script:Source -Destination $script:Package -Force
    }

    Context 'Functionality' {
        It 'Writes a transform beside the package' {
            # The default name is the package's own with the extension swapped, so that a package and its
            # transform travel together.
            New-ADTMsiTransform -MsiPath $script:Package -TransformProperties @{ ADTTESTONLY = 'yes' } -ErrorAction Stop
            Test-Path -LiteralPath ($script:Package -replace '\.msi$', '.mst') -PathType Leaf | Should -BeTrue
        }

        It 'Writes a transform where it was told to' {
            $transform = "$TestDrive\Named$([System.Guid]::NewGuid().ToString('N')).mst"
            New-ADTMsiTransform -MsiPath $script:Package -NewTransformPath $transform -TransformProperties @{ ADTTESTONLY = 'yes' } -ErrorAction Stop
            Test-Path -LiteralPath $transform -PathType Leaf | Should -BeTrue
        }

        It 'Writes a transform with something in it' {
            $transform = "$TestDrive\Sized$([System.Guid]::NewGuid().ToString('N')).mst"
            New-ADTMsiTransform -MsiPath $script:Package -NewTransformPath $transform -TransformProperties @{ ADTTESTONLY = 'yes'; REBOOT = 'ReallySuppress' } -ErrorAction Stop
            (Get-Item -LiteralPath $transform).Length | Should -BeGreaterThan 0
        }

        It 'Produces a transform the installer will accept' {
            # A transform that cannot be applied is worse than none at all, since the failure only shows up
            # at install time on the endpoint.
            $transform = "$TestDrive\Applied$([System.Guid]::NewGuid().ToString('N')).mst"
            New-ADTMsiTransform -MsiPath $script:Package -NewTransformPath $transform -TransformProperties @{ ADTTRANSFORMED = 'yes' } -ErrorAction Stop
            (Get-ADTMsiTableProperty -LiteralPath $script:Package -TransformPath $transform -ErrorAction Stop).ADTTRANSFORMED | Should -BeExactly 'yes'
        }

        It 'Builds on a transform it was given' {
            $first = "$TestDrive\First$([System.Guid]::NewGuid().ToString('N')).mst"
            New-ADTMsiTransform -MsiPath $script:Package -NewTransformPath $first -TransformProperties @{ ADTFIRST = 'one' } -ErrorAction Stop
            $second = "$TestDrive\Second$([System.Guid]::NewGuid().ToString('N')).mst"
            New-ADTMsiTransform -MsiPath $script:Package -ApplyTransformPath $first -NewTransformPath $second -TransformProperties @{ ADTSECOND = 'two' } -ErrorAction Stop
            $applied = Get-ADTMsiTableProperty -LiteralPath $script:Package -TransformPath $second -ErrorAction Stop
            $applied.ADTFIRST | Should -BeExactly 'one'
            $applied.ADTSECOND | Should -BeExactly 'two'
        }

        It 'Takes relative paths from PowerShell''s location' {
            # They used to be taken from the process's current directory, which Set-Location doesn't move.
            $name = [System.IO.Path]::GetFileName($script:Package)
            $first = "First$([System.Guid]::NewGuid().ToString('N')).mst"
            $second = "Second$([System.Guid]::NewGuid().ToString('N')).mst"
            Push-Location -LiteralPath $TestDrive
            try
            {
                New-ADTMsiTransform -MsiPath $name -NewTransformPath $first -TransformProperties @{ ADTFIRST = 'one' } -ErrorAction Stop
                New-ADTMsiTransform -MsiPath ".\$name" -ApplyTransformPath $first -NewTransformPath $second -TransformProperties @{ ADTSECOND = 'two' } -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            (Get-ADTMsiTableProperty -LiteralPath $script:Package -TransformPath "$TestDrive\$second" -ErrorAction Stop).ADTFIRST | Should -BeExactly 'one'
        }

        It 'Leaves the package it read alone' {
            # The transform is a separate file precisely so that the vendor's package is not modified.
            $before = (Get-Item -LiteralPath $script:Package).LastWriteTimeUtc
            New-ADTMsiTransform -MsiPath $script:Package -NewTransformPath "$TestDrive\Untouched$([System.Guid]::NewGuid().ToString('N')).mst" -TransformProperties @{ ADTTESTONLY = 'yes' } -ErrorAction Stop
            (Get-Item -LiteralPath $script:Package).LastWriteTimeUtc | Should -Be $before
        }
    }

    Context 'Input Validation' {
        It 'Reports a transform that would change nothing' {
            # Windows Installer refuses to generate an empty transform, which is what asking for a value
            # the package already carries amounts to.
            { New-ADTMsiTransform -MsiPath $script:Package -NewTransformPath "$TestDrive\Empty$([System.Guid]::NewGuid().ToString('N')).mst" -TransformProperties @{ ALLUSERS = (Get-ADTMsiTableProperty -LiteralPath $script:Package -ErrorAction Stop).ALLUSERS } -ErrorAction Stop } | Should -Throw -ErrorId 'Win32Exception,New-ADTMsiTransform' -ExpectedMessage '*(ERROR_NO_DATA)*'
        }

        It 'Refuses a package that is not there' {
            { New-ADTMsiTransform -MsiPath "$TestDrive\NeverExisted.msi" -TransformProperties @{ ADTTESTONLY = 'yes' } -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidMsiPathParameterValue,New-ADTMsiTransform'
        }

        It 'Refuses a transform to build on that is not there' {
            { New-ADTMsiTransform -MsiPath $script:Package -ApplyTransformPath "$TestDrive\NeverExisted.mst" -TransformProperties @{ ADTTESTONLY = 'yes' } -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidApplyTransformPathParameterValue,New-ADTMsiTransform'
        }

        It 'Refuses an empty set of properties' {
            # A transform that changes nothing is a caller mistake rather than something to write out.
            { New-ADTMsiTransform -MsiPath $script:Package -NewTransformPath "$TestDrive\Empty.mst" -TransformProperties @{} -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,New-ADTMsiTransform'
        }

        It 'Requires properties to transform' {
            Test-ADTParameterSetSatisfied -Command (Get-Command New-ADTMsiTransform) -Parameter MsiPath, NewTransformPath | Should -BeFalse
        }
    }
}
