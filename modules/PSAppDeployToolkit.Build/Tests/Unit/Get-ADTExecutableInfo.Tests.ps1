BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    $script:Notepad = "$env:SystemRoot\System32\notepad.exe"
}

Describe 'Get-ADTExecutableInfo' {
    Context 'Functionality' {
        BeforeAll {
            $script:Info = Get-ADTExecutableInfo -LiteralPath $script:Notepad -ErrorAction Stop
        }

        It 'Returns executable information' {
            $script:Info | Should -BeOfType ([PSADT.FileSystem.ExecutableInfo])
        }

        It 'Points back at the file it read' {
            $script:Info.FileInfo.FullName | Should -BeExactly $script:Notepad
        }

        It 'Takes a relative path from PowerShell''s location' {
            # The process's own directory is elsewhere.
            Copy-Item -LiteralPath $script:Notepad -Destination "$TestDrive\relative.exe"
            Push-Location -LiteralPath $TestDrive
            try
            {
                (Get-ADTExecutableInfo -InputObject 'relative.exe' -ErrorAction Stop).FileInfo.FullName | Should -Be "$TestDrive\relative.exe"
            }
            finally
            {
                Pop-Location
            }
        }

        It 'Reads a file .NET listed from the process''s own directory, not one of its name in PowerShell''s location' {
            # Windows PowerShell can't tell such an item from one made from text.
            $listed = (New-Item -Path "$TestDrive\ProcessListed" -ItemType Directory -Force).FullName
            $here = (New-Item -Path "$TestDrive\ProcessHere" -ItemType Directory -Force).FullName
            Copy-Item -LiteralPath $script:Notepad -Destination "$listed\same.exe"
            Copy-Item -LiteralPath $script:Notepad -Destination "$here\same.exe"
            $processDirectory = [System.Environment]::CurrentDirectory
            [System.Environment]::CurrentDirectory = $listed
            Push-Location -LiteralPath $here
            try
            {
                (Get-ADTExecutableInfo -InputObject ([System.IO.DirectoryInfo]::new('.').GetFiles('same.exe')[0]) -ErrorAction Stop).FileInfo.FullName | Should -Be "$listed\same.exe"
            }
            finally
            {
                Pop-Location
                [System.Environment]::CurrentDirectory = $processDirectory
            }
        }

        It 'Reports the machine architecture' {
            # The same header field Get-ADTPEFileArchitecture reads, so the two have to agree.
            $script:Info.Machine | Should -Be (Get-ADTPEFileArchitecture -LiteralPath $script:Notepad -ErrorAction Stop)
        }

        It 'Reports the subsystem' {
            # Notepad is a windowed application rather than a console one, which is what the toolkit uses to
            # decide whether a process needs a window hidden.
            $script:Info.Subsystem | Should -Be ([PSADT.Interop.IMAGE_SUBSYSTEM]::IMAGE_SUBSYSTEM_WINDOWS_GUI)
        }

        It 'Says whether the executable is managed' {
            # Notepad is native, so this is the negative case for the .NET detection.
            $script:Info.IsDotNetExecutable | Should -BeFalse
        }

        It 'Detects a managed executable' {
            # One of the toolkit's own client binaries, which is a managed assembly. pwsh.exe is not: it is
            # a native apphost that loads the runtime, so it reads as unmanaged here.
            $managed = Get-ADTExecutableInfo -LiteralPath "$PSScriptRoot\..\..\..\PSAppDeployToolkit\lib\net472\PSADT.ClientServer.Client.exe" -ErrorAction Stop
            $managed.IsDotNetExecutable | Should -BeTrue
        }

        It 'Reads more than one file at a time' {
            @(Get-ADTExecutableInfo -LiteralPath $script:Notepad, "$env:SystemRoot\System32\cmd.exe" -ErrorAction Stop).Count | Should -Be 2
        }

        It 'Lets the failure of a downstream command through as itself, without going on to the next file, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $script:Ran = 0
            $failure = { Get-ADTExecutableInfo -LiteralPath $script:Notepad, "$env:SystemRoot\System32\cmd.exe" -ErrorAction $Preference | ForEach-Object { $script:Ran++; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            $script:Ran | Should -Be 1
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTExecutableInfo') } -Times 0 -Exactly
        }

        It 'Accepts a wildcard through -Path' {
            @(Get-ADTExecutableInfo -Path "$env:SystemRoot\System32\notepad.*" -ErrorAction Stop).Count | Should -BeGreaterThan 0
        }

        It 'Accepts a file from the pipeline' {
            (Get-Item -LiteralPath $script:Notepad | Get-ADTExecutableInfo -ErrorAction Stop).FileInfo.Name | Should -BeExactly 'notepad.exe'
        }

        It 'Errors on a file that is not an executable' {
            # Long enough that only the header's signature can be refused.
            $plain = "$TestDrive\plain.txt"
            Set-Content -LiteralPath $plain -Value ('not an executable' * 8)
            { Get-ADTExecutableInfo -LiteralPath $plain -ErrorAction Stop } | Should -Throw -ErrorId 'BadImageFormatException,Get-ADTExecutableInfo'
        }

        It 'Reports a file that does not exist as its own error, as -ErrorAction asks' {
            # The lookup used to throw past the function's error handling, whatever -ErrorAction said.
            { Get-ADTExecutableInfo -LiteralPath "$TestDrive\missing.exe" -ErrorAction SilentlyContinue } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTExecutableInfo') } -Times 1 -Exactly
        }

        It 'Outputs nothing it read before a file that does not exist, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'SilentlyContinue' }
            @{ Preference = 'Continue' }
        ) {
            # The files read before the missing one used to come out as raw FileInfo objects.
            @(Get-ADTExecutableInfo -LiteralPath $script:Notepad, "$TestDrive\missing.exe" -ErrorAction $Preference 2>$null).Count | Should -Be 0
        }

        It 'Writes nothing for a -<Parameter> that matches no file' -ForEach @(
            @{ Parameter = 'Path'; Child = '*.none' }
            @{ Parameter = 'LiteralPath'; Child = '' }
        ) {
            # Its log line read a property of nothing. StrictMode refuses that.
            $folder = [System.IO.Directory]::CreateDirectory([System.IO.Path]::Combine($TestDrive, "NoMatch$Parameter")).FullName
            $arguments = @{ $Parameter = [System.IO.Path]::Combine($folder, $Child) }
            @(Get-ADTExecutableInfo @arguments -ErrorAction Stop).Count | Should -Be 0
        }
    }
}
