BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'New-ADTLogFileName' {
    Context 'With no session open' {
        It 'Tells the caller to open one first' {
            # The name is built from the session's own details, so there is nothing to build one from.
            { New-ADTLogFileName -Discriminator 'Anything' -ErrorAction Stop } | Should -Throw -ErrorId 'ADTSessionBufferEmpty,New-ADTLogFileName'
        }
    }

    Context 'With a session open' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppVendor 'Vend' -AppName 'Prod' -AppVersion '1.2' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
            $adtEnv = Get-ADTEnvironmentTable -ErrorAction Stop
            $userSuffix = if (!$adtEnv.IsAdmin)
            {
                "_$($adtEnv.EnvUserName)"
            }
            $script:ExpectedName = "Vend_Prod_1.2_Disc_Install$userSuffix.log"
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Returns a string' {
            New-ADTLogFileName -Discriminator 'Disc' -ErrorAction Stop | Should -BeOfType ([System.String])
        }

        It 'Builds the name from the install name, the discriminator and the deployment type' {
            # This is how a function that writes its own log alongside the session's names the file, so the
            # composition is the contract.
            New-ADTLogFileName -Discriminator 'Disc' -FileNameOnly -ErrorAction Stop | Should -BeExactly $script:ExpectedName
        }

        It 'Returns a full path unless only the name is asked for' {
            $full = New-ADTLogFileName -Discriminator 'Disc' -ErrorAction Stop
            $full | Should -BeExactly ([System.IO.Path]::Combine((Get-ADTConfig -ErrorAction Stop).Toolkit.LogPath, $script:ExpectedName))
            [System.IO.Path]::IsPathRooted($full) | Should -BeTrue
        }

        It 'Puts the log beside the session log' {
            [System.IO.Path]::GetDirectoryName((New-ADTLogFileName -Discriminator 'Disc' -ErrorAction Stop)) | Should -BeExactly (Get-ADTConfig -ErrorAction Stop).Toolkit.LogPath
        }

        It 'Gives different discriminators different names' {
            New-ADTLogFileName -Discriminator 'One' -FileNameOnly -ErrorAction Stop | Should -Not -BeExactly (New-ADTLogFileName -Discriminator 'Two' -FileNameOnly -ErrorAction Stop)
        }

        It 'Rejects an empty discriminator' {
            { New-ADTLogFileName -Discriminator '' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
