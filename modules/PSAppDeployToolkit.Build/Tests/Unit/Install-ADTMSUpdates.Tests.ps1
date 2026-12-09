BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Install-ADTMSUpdates' {
    # Installing an update is a change to the machine that outlives the test run, so only the paths that
    # are rejected before anything is installed are covered.
    Context 'Input Validation' {
        It 'Refuses a directory holding no updates' {
            # Pointing it at the wrong folder is a silent no-op otherwise, and a deployment would report
            # success having installed nothing.
            $empty = "$TestDrive\NoUpdates"
            $null = New-Item -Path $empty -ItemType Directory -Force
            { Install-ADTMSUpdates -LiteralPath $empty -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidLiteralPathParameterValue,Install-ADTMSUpdates'
        }

        It 'Refuses a file that is not an update' {
            $notAnUpdate = "$TestDrive\NotAnUpdate.txt"
            Set-Content -LiteralPath $notAnUpdate -Value 'not an update'
            { Install-ADTMSUpdates -LiteralPath $notAnUpdate -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidLiteralPathParameterValue,Install-ADTMSUpdates'
        }

        It 'Refuses a path that is not there' {
            { Install-ADTMSUpdates -LiteralPath "$TestDrive\NeverExisted" -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidLiteralPathParameterValue,Install-ADTMSUpdates'
        }

        It 'Requires a path' {
            Test-ADTMandatoryParameter -Command (Get-Command Install-ADTMSUpdates) -Parameter LiteralPath | Should -BeTrue
        }

        It 'Answers to its former parameter name' {
            # -Directory is what deployments written against 3.x call it, and the alias is what keeps
            # those scripts working.
            { Install-ADTMSUpdates -Directory "$TestDrive\NeverExisted" -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidLiteralPathParameterValue,Install-ADTMSUpdates'
        }
    }

    Context 'Installation' {
        # Driven through a mocked Start-ADTProcess, as a real installation would change the machine.
        BeforeAll {
            $script:update = "$TestDrive\Updates With Spaces\windows-kb0000001-x64.msu"
            $null = New-Item -Path (Split-Path -Path $script:update -Parent) -ItemType Directory -Force
            Set-Content -LiteralPath $script:update -Value 'not a real update'
        }

        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
        }

        It 'Hands each update to the native standalone installer, quoted' {
            # The update itself is no program, so CreateProcess can't start it.
            Install-ADTMSUpdates -LiteralPath $script:update -ErrorAction Stop
            $wusa = [System.IO.Path]::Combine([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Windows), ('System32', 'sysnative')[[System.Environment]::Is64BitOperatingSystem -and ![System.Environment]::Is64BitProcess], 'wusa.exe')
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $FilePath -eq $wusa -and "$ArgumentList" -eq "`"$script:update`" /quiet /norestart" }
        }

        It 'Takes a relative folder from PowerShell''s location' {
            # The folder used to be looked for in the process's directory, then handed over as one update.
            Push-Location -LiteralPath $TestDrive
            try
            {
                Install-ADTMSUpdates -LiteralPath '.\Updates With Spaces' -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { "$ArgumentList" -eq "`"$script:update`" /quiet /norestart" }
        }

        It 'Counts an update already installed or not applicable as success' {
            Install-ADTMSUpdates -LiteralPath $script:update -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $SuccessExitCodes -contains 0 -and $SuccessExitCodes -contains 0x240006 -and $SuccessExitCodes -contains -2145124329 }
        }
    }
}
